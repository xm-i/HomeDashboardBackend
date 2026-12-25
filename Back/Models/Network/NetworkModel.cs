using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Back.Models.Network.ResponseDto;

using Database.Tables;

using DataBase;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Back.Models.Network; 
public class NetworkModel(ILogger<NetworkModel> logger, HomeServerDbContext db, IHttpClientFactory clientFactory, IConfiguration configuration) {
	private readonly ILogger<NetworkModel> _logger = logger;
	private readonly HomeServerDbContext _db = db;
	private readonly IHttpClientFactory _clientFactory = clientFactory;
	/// <summary>
	/// 起動状態の確認時に、DHCP払い出しリストの応答を待つ時間
	/// </summary>
	private static readonly TimeSpan _dhcpLeasesTimeout = TimeSpan.FromSeconds(5);
	/// <summary>
	/// 起動状態の確認時に、pingの応答を待つ時間
	/// </summary>
	private static readonly TimeSpan _pingTimeout = TimeSpan.FromSeconds(1);
	private readonly string _dhcpLeasesUrl = configuration.GetSection("DhcpLeasesUrl").Get<string>()!;

	public bool SendMagicPacket(string target) {
		this._logger.LogInformation("Wake on LAN {target}", target);
		var process = Process.Start("wakeonlan", target);
		process.WaitForExit();
		return process.ExitCode == 0;
	}

	public async Task RegisterWakeOnLanTarget(WakeOnLanTarget target) {
		await this._db.WakeOnLanTargets.AddAsync(target);
		await this._db.SaveChangesAsync();
	}

	public async Task DeleteWakeOnLanTarget(WakeOnLanTarget target) {
		await using var tran = await this._db.Database.BeginTransactionAsync();
		var record = await this._db.WakeOnLanTargets.SingleAsync(x => x.MacAddress == target.MacAddress);
		this._db.WakeOnLanTargets.Remove(record);
		await this._db.SaveChangesAsync();
		await tran.CommitAsync();
	}

	public async Task<WakeOnLanTarget[]> GetWakeOnLanTargetList() {
		return await this._db.WakeOnLanTargets.ToArrayAsync();
	}

	/// <summary>
	/// Wake on LANの対象機器の起動状態を取得する。
	/// </summary>
	/// <remarks>
	/// DHCPの払い出しリストからIPアドレスを引き、pingに応答すれば起動中とみなす。
	/// 払い出しがない機器は、電源が切れて期限が切れたものとして応答なしにする。
	/// </remarks>
	/// <returns>対象機器ごとの起動状態</returns>
	public async Task<WakeOnLanTargetStatus[]> GetWakeOnLanTargetStatusesAsync() {
		var macAddresses = await this._db.WakeOnLanTargets.Select(x => x.MacAddress).ToArrayAsync();
		if (macAddresses.Length == 0) {
			return [];
		}

		using var cancellation = new CancellationTokenSource(_dhcpLeasesTimeout);
		var ipAddresses = (await this.FetchLeasesAsync(cancellation.Token))
			.Where(x => !string.IsNullOrEmpty(x.Mac) && !string.IsNullOrEmpty(x.Ip))
			.GroupBy(x => NormalizeMac(x.Mac!))
			.ToDictionary(x => x.Key, x => x.Last().Ip!);

		return await Task.WhenAll(macAddresses
			.OfType<string>()
			.Select(async x => new WakeOnLanTargetStatus(
				x,
				ipAddresses.TryGetValue(NormalizeMac(x), out var ipAddress) && await this.PingAsync(ipAddress))));
	}

	/// <summary>
	/// pingに応答するかを確認する。取りこぼしに備えて、応答がなければもう一度送る。
	/// </summary>
	/// <param name="ipAddress">宛先</param>
	/// <returns>true:応答あり/false:応答なし</returns>
	private async Task<bool> PingAsync(string ipAddress) {
		using var ping = new Ping();
		for (var i = 0; i < 2; i++) {
			try {
				var reply = await ping.SendPingAsync(ipAddress, (int)_pingTimeout.TotalMilliseconds);
				if (reply.Status == IPStatus.Success) {
					return true;
				}
			} catch (PingException ex) {
				this._logger.LogWarning(ex, "pingの送信に失敗しました {ipAddress}", ipAddress);
			}
		}
		return false;
	}

	private async Task<DhcpLeaseApiItem[]> FetchLeasesAsync(CancellationToken cancellationToken = default) {
		var client = this._clientFactory.CreateClient();
		return await client.GetFromJsonAsync<DhcpLeaseApiItem[]>(this._dhcpLeasesUrl, cancellationToken) ?? [];
	}

	public async Task<DhcpLease[]> GetDhcpLeasesAsync() {
		var apiLeases = await this.FetchLeasesAsync();

		var result = apiLeases
			.Select(x => new DhcpLease(
				x.Expiry ?? string.Empty,
				x.Mac ?? string.Empty,
				x.Ip ?? string.Empty,
				x.Host ?? string.Empty,
				x.ClientId ?? string.Empty))
			.ToArray();

		if (result.Length == 0) {
			return result;
		}

		int[] prefixLengths = [9, 7, 6];
		var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var row in result) {
			var cleanMac = NormalizeMac(row.MacAddress);
			foreach (var len in prefixLengths) {
				if (cleanMac.Length >= len) {
					prefixes.Add(cleanMac[..len]);
				}
			}
		}

		if (prefixes.Count > 0) {
			var vendors = await this._db.MacAddressVendors
				.AsNoTracking()
				.Where(x => prefixes.Contains(x.Assignment))
				.ToDictionaryAsync(x => x.Assignment, StringComparer.OrdinalIgnoreCase);

			foreach (var row in result) {
				var cleanMac = NormalizeMac(row.MacAddress);
				foreach (var len in prefixLengths) {
					if (cleanMac.Length >= len && vendors.TryGetValue(cleanMac[..len], out var vendor)) {
						row.Vendor = vendor;
						break;
					}
				}
			}
		}

		return result;
	}

	private static string NormalizeMac(string macAddress) {
		return macAddress.Replace(":", string.Empty).Replace("-", string.Empty).ToUpperInvariant();
	}

	private sealed record DhcpLeaseApiItem(
		[property: JsonPropertyName("expiry")] string? Expiry,
		[property: JsonPropertyName("mac")] string? Mac,
		[property: JsonPropertyName("ip")] string? Ip,
		[property: JsonPropertyName("host")] string? Host,
		[property: JsonPropertyName("client_id")] string? ClientId);

}
