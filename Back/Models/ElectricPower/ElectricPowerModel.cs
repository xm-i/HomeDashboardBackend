using System;
using System.Linq;
using System.Threading.Tasks;

using Back.Models.ElectricPower.ResponseDto;

using DataBase;

using Microsoft.EntityFrameworkCore;

namespace Back.Models.ElectricPower;
public class ElectricPowerModel(HomeServerDbContext db) {
	/// <summary>
	/// 画面とやり取りする日時のタイムゾーン（DBにはUTCで保存している）
	/// </summary>
	private const string TimeZoneId = "Asia/Tokyo";

	/// <summary>
	/// 計測値を次の計測まで続いたとみなす上限（秒）。これより長い間隔は欠測として使用量に含めない。
	/// </summary>
	private const int MaxSampleIntervalSeconds = 300;

	private static readonly TimeZoneInfo _timeZone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

	private readonly HomeServerDbContext _db = db;

	/// <summary>
	/// 電力消費量取得
	/// </summary>
	/// <param name="from">開始日時</param>
	/// <param name="to">終了日時</param>
	/// <param name="period">集計間隔（秒）。指定すると間隔ごとの平均値を返す</param>
	/// <returns>電力消費量リスト</returns>
	public async Task<ElectricPowerConsumptionResponseDto[]> GetElectricPowerConsumptionListAsync(string from, string to, int? period) {
		var fromUtc = ToUtc(DateTime.Parse(from));
		var toUtc = ToUtc(DateTime.Parse(to));
		// 1日ごとなどの長い間隔でも、日本時間の0時を区切りにするためのずれ（秒）
		var offset = (int)_timeZone.BaseUtcOffset.TotalSeconds;

		var records = period is { } seconds
			? await this._db.Database
				.SqlQuery<ElectricPowerRecord>($"""
					SELECT
						to_timestamp(floor((extract(epoch FROM "TimeStamp") + {offset}) / {seconds}) * {seconds} - {offset}) AS "TimeStamp",
						round(avg("ElectricPowerValue"))::double precision AS "ElectricPower"
					FROM "ElectricPowers"
					WHERE "TimeStamp" >= {fromUtc} AND "TimeStamp" <= {toUtc}
					GROUP BY 1
					ORDER BY 1
					""")
				.ToArrayAsync()
			: await this._db.ElectricPowers
				.Where(x => x.TimeStamp >= fromUtc && x.TimeStamp <= toUtc)
				.OrderBy(x => x.TimeStamp)
				.Select(x => new ElectricPowerRecord(x.TimeStamp, x.ElectricPowerValue))
				.ToArrayAsync();

		return records.Select(x =>
			new ElectricPowerConsumptionResponseDto {
				TimeStamp = TimeZoneInfo.ConvertTimeFromUtc(x.TimeStamp, _timeZone).ToString("yyyy-MM-dd HH:mm:ss"),
				ElectricPower = x.ElectricPower
			})
			.ToArray();
	}

	/// <summary>
	/// 1日ごとの電力使用量取得
	/// </summary>
	/// <param name="from">開始日</param>
	/// <param name="to">終了日（この日を含む）</param>
	/// <returns>1日ごとの電力使用量リスト</returns>
	public async Task<DailyElectricEnergyResponseDto[]> GetDailyElectricEnergyListAsync(DateOnly from, DateOnly to) {
		var fromUtc = ToUtc(from.ToDateTime(TimeOnly.MinValue));
		var toUtc = ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue));

		// 計測値（W）× 次の計測までの秒数を合計し、3,600,000 で割って kWh にする
		return await this._db.Database
			.SqlQuery<DailyElectricEnergyResponseDto>($"""
				SELECT
					("TimeStamp" AT TIME ZONE {TimeZoneId})::date AS "Date",
					(sum("ElectricPowerValue" * least(extract(epoch FROM "NextTimeStamp" - "TimeStamp"), {MaxSampleIntervalSeconds})) / 3600000)::double precision AS "Energy"
				FROM (
					SELECT
						"TimeStamp",
						"ElectricPowerValue",
						lead("TimeStamp") OVER (ORDER BY "TimeStamp") AS "NextTimeStamp"
					FROM "ElectricPowers"
					WHERE "TimeStamp" >= {fromUtc} AND "TimeStamp" < {toUtc}
				) AS "Samples"
				WHERE "NextTimeStamp" IS NOT NULL
				GROUP BY 1
				ORDER BY 1
				""")
			.ToArrayAsync();
	}

	/// <summary>
	/// 画面から受け取った日時（日本時間）をUTCに変換する
	/// </summary>
	/// <param name="dateTime">日本時間の日時</param>
	/// <returns>UTCの日時</returns>
	private static DateTime ToUtc(DateTime dateTime) {
		return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified), _timeZone);
	}

	private sealed record ElectricPowerRecord(DateTime TimeStamp, double ElectricPower);
}
