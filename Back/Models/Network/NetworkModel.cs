using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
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
		var leasesString = await client.GetStringAsync(this._dhcpLeasesUrl);

		var result = leasesString
			.Split("\n")
			.Where(x => !string.IsNullOrWhiteSpace(x))
			.Select(x => x.Split(" "))
			.Select(x =>
				new DhcpLease(
					DateTimeOffset.FromUnixTimeSeconds(long.Parse(x[0])).LocalDateTime.ToString(),
					x[1],
					x[2],
					x[3],
					x[4]))
			.ToArray();

		foreach (var row in result) {
			row.Vendor = await this._db
				.MacAddressVendors
				.FirstOrDefaultAsync(x => row.MacAddress.Replace(":", "").StartsWith(x.Assignment, StringComparison.OrdinalIgnoreCase));
		}

		return result;
	}

}
