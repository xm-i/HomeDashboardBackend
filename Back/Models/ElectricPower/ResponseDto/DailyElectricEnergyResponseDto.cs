using System;

namespace Back.Models.ElectricPower.ResponseDto;
public class DailyElectricEnergyResponseDto {
	/// <summary>
	/// 日付
	/// </summary>
	public DateOnly Date {
		get;
		set;
	}

	/// <summary>
	/// 使用量（kWh）
	/// </summary>
	public double Energy {
		get;
		set;
	}
}
