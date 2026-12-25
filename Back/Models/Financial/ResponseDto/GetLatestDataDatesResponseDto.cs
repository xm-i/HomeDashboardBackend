using System;

namespace Back.Models.Financial.ResponseDto;
/// <summary>
/// 財務データの最終日レスポンスDTO
/// </summary>
public class GetLatestDataDatesResponseDto {
	/// <summary>
	/// 家計簿の資産の最終日
	/// </summary>
	public DateOnly? AssetDate {
		get;
		set;
	}

	/// <summary>
	/// 株価の最終日 (保有中の商品のうち、最も遅れているもの)
	/// </summary>
	public DateOnly? InvestmentRateDate {
		get;
		set;
	}

	/// <summary>
	/// 為替レートの最終日 (保有中の商品の通貨のうち、最も遅れているもの)
	/// </summary>
	public DateOnly? CurrencyRateDate {
		get;
		set;
	}
}
