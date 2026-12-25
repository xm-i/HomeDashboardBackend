using System;
using System.Net.Mime;
using System.Threading.Tasks;

using Back.Models.ElectricPower;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Back.Controllers; 
[ApiController]
[Produces(MediaTypeNames.Application.Json)]
[Route("api/electric-power-api/[action]")]
public class ElectricPowerApiController(ElectricPowerModel electricPowerModel) : ControllerBase {

	private readonly ElectricPowerModel _electricPowerModel = electricPowerModel;

	/// <summary>
	/// 期間指定電力消費量取得
	/// </summary>
	/// <param name="from">開始日時</param>
	/// <param name="to">終了日時</param>
	/// <param name="period">集計間隔（秒）。指定すると間隔ごとの平均値を返す</param>
	/// <returns>電力消費量リスト</returns>
	[HttpGet]
	[ActionName("get-electric-power-consumption-list")]
	public async Task<JsonResult> GetElectricPowerConsumptionListAsync(string? from, string? to, int? period) {
		if (from is null) {
			return new JsonResult(new BadRequestObjectResult($"{nameof(from)} is null"));
		}

		if (to is null) {
			return new JsonResult(new BadRequestObjectResult($"{nameof(to)} is null"));
		}

		if (period is <= 0) {
			return new JsonResult($"{nameof(period)} must be positive") { StatusCode = StatusCodes.Status400BadRequest };
		}
		return new JsonResult(await this._electricPowerModel.GetElectricPowerConsumptionListAsync(from, to, period));
	}

	/// <summary>
	/// 1日ごとの電力使用量取得
	/// </summary>
	/// <param name="from">開始日</param>
	/// <param name="to">終了日（この日を含む）</param>
	/// <returns>1日ごとの電力使用量（kWh）リスト</returns>
	[HttpGet]
	[ActionName("get-daily-electric-energy-list")]
	public async Task<JsonResult> GetDailyElectricEnergyListAsync(string from, string to) {
		var fromDate = DateOnly.Parse(from);
		var toDate = DateOnly.Parse(to);
		return new JsonResult(await this._electricPowerModel.GetDailyElectricEnergyListAsync(fromDate, toDate));
	}
}
