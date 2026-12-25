namespace Back.Models.Financial.RequestDto;
/// <summary>
/// 投資商品取得量削除リクエストDTO
/// </summary>
public class DeleteInvestmentProductAmountRequestDto {
	/// <summary>
	/// 投資商品ID
	/// </summary>
	public int InvestmentProductId {
		get;
		set;
	}

	/// <summary>
	/// 投資商品取得量ID
	/// </summary>
	public int InvestmentProductAmountId {
		get;
		set;
	}
}
