using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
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

	public async Task<DhcpLease[]> GetDhcpLeasesAsync() {
		var client = this._clientFactory.CreateClient();
		var apiLeases = await client.GetFromJsonAsync<DhcpLeaseApiItem[]>(this._dhcpLeasesUrl) ?? [];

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
