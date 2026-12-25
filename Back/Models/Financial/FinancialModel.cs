
using System;
using System.Linq;
using System.Threading.Tasks;

using Back.Models.Financial.RequestDto;
using Back.Models.Financial.ResponseDto;

using Database.Tables;

using DataBase;

using Microsoft.EntityFrameworkCore;

using Reactive.Bindings;

namespace Back.Models.Financial; 
/// <summary>
/// 財務データベースの操作
/// </summary>
public class FinancialModel {
	/// <summary>
	/// データベース
	/// </summary>
	private readonly HomeServerDbContext _db;
	
	/// <summary>
	/// コンストラクタ
	/// </summary>
	/// <param name="db">データベース</param>
	public FinancialModel(HomeServerDbContext db) {
		this._db = db;
		db.Database.EnsureCreated();
	}

	/// <summary>
	/// 資産推移取得
	/// </summary>
	/// <param name="from">取得対象開始日</param>
	/// <param name="to">取得対象終了日</param>
	/// <returns>資産推移データ</returns>
	public async Task<MfAsset[]> GetAssetsAsync(DateOnly from, DateOnly to) {
		var assets = await this._db.MfAssets.Where(x => from <= x.Date && to >= x.Date).ToArrayAsync();

		// 証券の評価額は株価のある最終日までしかない。土日など、それより後の日は最終日の評価額を引き継ぐ。
		var lastRateDate = await this._db.DailyAssetProgresses.Where(x => x.Date <= to).MaxAsync(x => (DateOnly?)x.Date);
		if (lastRateDate is not { } lastDate) {
			return [.. assets.OrderBy(x => x.Date).ThenBy(x => x.Category).ThenBy(x => x.Institution)];
		}

		var ia = await this.GetInvestmentAssetsAsync(lastDate < from ? lastDate : from, to);
		var investmentAmounts = ia
			.InvestmentAssetProducts
			.SelectMany(x =>
				x.DailyRates.Select(dr => new { DailyRate = dr, x.CurrencyUnitId })
			).Select(x => {
				return new {
					Amount = (int)(x.DailyRate.Rate * x.DailyRate.Amount * x.DailyRate.CurrencyRate),
					x.DailyRate.Date,
				};
			})
			.GroupBy(x => x.Date)
			.ToDictionary(x => x.Key, x => x.Sum(x => x.Amount));
		var investmentAssets = investmentAmounts
			.Keys
			.Where(x => x >= from)
			.Union(assets.Select(x => x.Date).Where(x => x > lastDate))
			.Select(x => new MfAsset() {
				Date = x,
				Amount = investmentAmounts[x > lastDate ? lastDate : x],
				Category = "証券",
				Institution = "証券"
			})
			.ToArray();

		// 逆に家計簿の取得が止まっていると、証券だけの日ができる。その日は家計簿の最終日の資産を引き継ぐ。
		var lastAssetDate = await this._db.MfAssets.Where(x => x.Date <= to).MaxAsync(x => (DateOnly?)x.Date);
		var lastAssets = await this._db.MfAssets.Where(x => x.Date == lastAssetDate).ToArrayAsync();
		var carriedAssets = investmentAssets
			.Where(x => x.Date > lastAssetDate)
			.SelectMany(x => lastAssets.Select(a => new MfAsset() {
				Date = x.Date,
				Amount = a.Amount,
				Category = a.Category,
				Institution = a.Institution
			}));

		return [.. assets.Concat(investmentAssets).Concat(carriedAssets).OrderBy(x => x.Date).ThenBy(x => x.Category).ThenBy(x => x.Institution)];
	}


	/// <summary>
	/// 最新資産取得
	/// </summary>
	/// <param name="from">取得対象開始日</param>
	/// <param name="to">取得対象終了日</param>
	/// <returns>資産推移データ</returns>
	public async Task<MfAsset[]> GetLatestAssetAsync(DateOnly from, DateOnly to) {
		var assets = await this.GetAssetsAsync(from, to);
		if (assets.Length == 0) {
			return [];
		}
		var max = assets.Max(x => x.Date);
		return assets.Where(x => x.Date == max).ToArray();
	}

	/// <summary>
	/// 取引履歴取得
	/// </summary>
	/// <param name="from">取得対象開始日</param>
	/// <param name="to">取得対象終了日</param>
	/// <returns>取引履歴データ</returns>
	public async Task<MfTransaction[]> GetTransactionsAsync(DateOnly from, DateOnly to) {
		return await
			this._db
				.MfTransactions
				.Where(x => x.IsCalculateTarget)
				.Where(x => from <= x.Date && to >= x.Date)
				.OrderBy(x => x.Date)
				.ToArrayAsync();
	}

	/// <summary>
	/// 投資商品情報登録・更新
	/// </summary>
	/// <param name="dto">DTO</param>
	/// <returns>true:成功/false:更新対象なし</returns>
	public async Task<bool> RegisterInvestmentProduct(RegisterInvestmentProductRequestDto dto) {
		InvestmentProduct? record;
		if (dto.InvestmentProductId == 0) {
			record = new InvestmentProduct();
			await this._db.InvestmentProducts.AddAsync(record);
		} else {
			record = await this._db.InvestmentProducts.SingleOrDefaultAsync(x => x.InvestmentProductId == dto.InvestmentProductId);
			if (record == null) {
				return false;
			}
		}
		record.Name = dto.Name;
		record.Key = dto.Key;
		record.Type = dto.Type;
		record.Category = dto.Category;
		record.InvestmentCurrencyUnitId = dto.CurrencyUnitId;
		record.Enable = dto.Enable;
		await this._db.SaveChangesAsync();
		return true;
	}

	/// <summary>
	/// 投資商品削除
	/// </summary>
	/// <remarks>
	/// 取得量が残っている商品は削除しない。
	/// </remarks>
	/// <param name="dto">DTO</param>
	/// <returns>true:成功/false:取得量が残っているため削除不可</returns>
	public async Task<bool> DeleteInvestmentProduct(DeleteInvestmentProductRequestDto dto) {
		await using var transaction = await this._db.Database.BeginTransactionAsync();
		if (await this._db.InvestmentProductAmounts.AnyAsync(x => x.InvestmentProductId == dto.InvestmentProductId)) {
			return false;
		}
		await this._db.InvestmentProductRates.Where(x => x.InvestmentProductId == dto.InvestmentProductId).ExecuteDeleteAsync();
		await this._db.InvestmentProducts.Where(x => x.InvestmentProductId == dto.InvestmentProductId).ExecuteDeleteAsync();
		await transaction.CommitAsync();
		return true;
	}

	/// <summary>
	/// 投資商品取得量登録・更新
	/// </summary>
	/// <param name="dto">DTO</param>
	/// <returns>true:成功/false:更新対象なし</returns>
	public async Task<bool> RegisterInvestmentProductAmount(RegisterInvestmentProductRequestAmountDto dto) {
		var date = DateOnly.Parse(dto.Date);
		await using var transaction = await this._db.Database.BeginTransactionAsync();
		var record = await this._db.InvestmentProductAmounts
			.FirstOrDefaultAsync(x =>
			x.InvestmentProductId == dto.InvestmentProductId && x.InvestmentProductAmountId == dto.InvestmentProductAmountId);
		if (record == null) {
			if (dto.InvestmentProductAmountId != 0) {
				return false;
			}
			var max = this._db
				.InvestmentProductAmounts
				.Where(x => x.InvestmentProductId == dto.InvestmentProductId)
				.Max(x => (int?)x.InvestmentProductAmountId) ?? 0;
			await this._db.InvestmentProductAmounts.AddAsync(new InvestmentProductAmount {
				InvestmentProductId = dto.InvestmentProductId,
				InvestmentProductAmountId = max + 1,
				TradingAccountId = dto.TradingAccountId,
				TradingAccountCategoryId = dto.TradingAccountCategoryId,
				Date = date,
				Amount = dto.Amount,
				Price = dto.Price
			});
		} else {
			record.Date = date;
			record.Amount = dto.Amount;
			record.Price = dto.Price;
			record.TradingAccountId = dto.TradingAccountId;
			record.TradingAccountCategoryId = dto.TradingAccountCategoryId;
			this._db.InvestmentProductAmounts.Update(record);
		}

		await this._db.SaveChangesAsync();
		await transaction.CommitAsync();
		return true;
	}

	/// <summary>
	/// 投資商品取得量削除
	/// </summary>
	/// <param name="dto">DTO</param>
	public async Task DeleteInvestmentProductAmount(DeleteInvestmentProductAmountRequestDto dto) {
		await this._db
			.InvestmentProductAmounts
			.Where(x => x.InvestmentProductId == dto.InvestmentProductId && x.InvestmentProductAmountId == dto.InvestmentProductAmountId)
			.ExecuteDeleteAsync();
	}

	/// <summary>
	/// 投資商品詳細取得
	/// </summary>
	/// <param name="investmentProductId"></param>
	/// <returns></returns>
	public async Task<GetInvestmentProductDetailDto> GetInvestmentProductDetailAsync(int investmentProductId) {
		var rates =
			await this._db
				.InvestmentCurrencyUnits
				.Include(x => x.InvestmentCurrencyRates)
				.Select(x => new {
					id = x.Id,
					rate = x.InvestmentCurrencyRates.OrderByDescending(r => r.Date).First().Value
				})
				.ToArrayAsync();
		 var result = await
			this._db
				.InvestmentProducts
				.Include(x => x.InvestmentProductRates)
				.Include(x => x.InvestmentProductAmounts)
				.Where(x => x.InvestmentProductId == investmentProductId)
				.Select(x => new GetInvestmentProductDetailDto {
					InvestmentProductId = x.InvestmentProductId,
					Name = x.Name,
					Key = x.Key,
					Type = x.Type,
					Category = x.Category,
					CurrencyUnitId = x.InvestmentCurrencyUnitId,
					Enable = x.Enable,
					Amount = x.InvestmentProductAmounts.Sum(ipa => ipa.Amount),
					AverageRate = x.InvestmentProductAmounts.Sum(ipa => ipa.Amount) == 0 ? 0 : x.InvestmentProductAmounts.Sum(ipa => ipa.Amount * ipa.Price) / x.InvestmentProductAmounts.Sum(ipa => ipa.Amount),
					LatestRate = (double?)x.InvestmentProductRates.OrderByDescending(ipr => ipr.Date).First().Value ?? 0,
					LatestRateDate = x.InvestmentProductRates.Max(ipr => (DateOnly?)ipr.Date)
				})
				.FirstAsync();
		if (result.LatestRateDate == null) {
			result.LatestRate = result.AverageRate;
		}

		var latestRate = (await this._db.InvestmentProductRates.Where(x => x.InvestmentProductId == investmentProductId).ToArrayAsync()).MaxBy(x => x.Date)?.Value;
		result.InvestmentProductRateList = await this._db.InvestmentProductRates.Where(x => x.InvestmentProductId == investmentProductId).Select(x => new GetInvestmentProductDetailDto.InvestmentProductRate {
			Date = x.Date,
			Rate = x.Value
		}).OrderBy(x => x.Date).ToArrayAsync();
		result.InvestmentProductAmountList = (await
			this
				._db
				.InvestmentProductAmounts
				.Include(x => x.TradingAccount)
				.Join(this._db.TradingAccountCategories, x => new { x.TradingAccountId, x.TradingAccountCategoryId }, x => new { x.TradingAccountId, x.TradingAccountCategoryId }, (Amounts, x) => new { Amounts, x.TradingAccountCategoryName })
				.Where(x => x.Amounts.InvestmentProductId == investmentProductId)
				.OrderByDescending(x => x.Amounts.Date)
				.ToArrayAsync())
				.Select(x => new GetInvestmentProductDetailDto.InvestmentProductAmount {
					InvestmentProductId = x.Amounts.InvestmentProductId,
					InvestmentProductAmountId = x.Amounts.InvestmentProductAmountId,
					Date = x.Amounts.Date,
					Amount = x.Amounts.Amount,
					Price = x.Amounts.Price,
					LatestRate = latestRate ?? x.Amounts.Price,
					TradingAccountId = x.Amounts.TradingAccountId,
					TradingAccountCategoryId = x.Amounts.TradingAccountCategoryId,
					TradingAccountName = x.Amounts.TradingAccount.Name,
					TradingAccountLogo = x.Amounts.TradingAccount.Logo,
					TradingAccountCategoryName = x.TradingAccountCategoryName
				})
				.ToArray();
		return result;
	}


	/// <summary>
	/// 口座情報取得
	/// </summary>
	/// <param name="tradingAccountId"></param>
	/// <returns></returns>
	public async Task<GetTradingAccountDetailDto> GetTradingAccountDetailAsync(int tradingAccountId) {
		var amountList = await this._db
				.InvestmentProductAmounts
				.Include(x => x.InvestmentProduct)
				.ThenInclude(x => x.InvestmentProductRates)
				.Join(this._db.TradingAccountCategories, x => new { x.TradingAccountId, x.TradingAccountCategoryId }, x => new { x.TradingAccountId, x.TradingAccountCategoryId }, (Amounts, x) => new { Amounts, x.TradingAccountCategoryName })
				.Where(x => x.Amounts.TradingAccountId == tradingAccountId)
				.Select(x => new GetTradingAccountDetailDto.TradingAccountDetailAmount {
					TradingAccountCategoryName = x.TradingAccountCategoryName,
					InvestmentProductId = x.Amounts.InvestmentProductId,
					InvestmentProductName = x.Amounts.InvestmentProduct.Name,
					InvestmentProductAmountId = x.Amounts.InvestmentProductAmountId,
					CurrencyUnitId = x.Amounts.InvestmentProduct.InvestmentCurrencyUnitId,
					Date = x.Amounts.Date,
					Amount = x.Amounts.Amount,
					Price = x.Amounts.Price,
					LatestRate = (double?)x.Amounts.InvestmentProduct.InvestmentProductRates.OrderByDescending(x => x.Date).First().Value ?? x.Amounts.Price
				})
				.OrderByDescending(x => x.Date)
				.ToArrayAsync();

		var amountListSummaryWithCategoryListSource = await this._db
				.InvestmentProducts
				.Include(x => x.InvestmentProductRates)
				.Include(x => x.InvestmentProductAmounts)
				.Select(x =>
					new {
						Summary = new GetTradingAccountDetailDto.TradingAccountDetailAmountSummary {
							InvestmentProductId = x.InvestmentProductId,
							Name = x.Name,
							Key = x.Key,
							Type = x.Type,
							Category = x.Category,
							CurrencyUnitId = x.InvestmentCurrencyUnitId,
							Enable = x.Enable,
							Amount = x.InvestmentProductAmounts.Where(x => x.TradingAccountId == tradingAccountId).Sum(ipa => ipa.Amount),
							AverageRate = x.InvestmentProductAmounts.Where(x => x.TradingAccountId == tradingAccountId).Sum(ipa => ipa.Amount) == 0 ? 0 : x.InvestmentProductAmounts.Where(x => x.TradingAccountId == tradingAccountId).Sum(ipa => ipa.Amount * ipa.Price) / x.InvestmentProductAmounts.Where(x => x.TradingAccountId == tradingAccountId).Sum(ipa => ipa.Amount),
							LatestRate = (double?)x.InvestmentProductRates.OrderByDescending(ipr => ipr.Date).First().Value ?? 0,
						},
						HasRate = x.InvestmentProductRates.Any(),
						CategoryListSource = x.InvestmentProductAmounts
						.Where(x => x.TradingAccountId == tradingAccountId)
						.ToArray()
					})
				.Where(x => x.Summary.Amount != 0)
				.ToArrayAsync();
		var categoryList = await this._db.TradingAccountCategories.Where(x => x.TradingAccountId == tradingAccountId).Select(x => new {
			x.TradingAccountCategoryId,
			x.TradingAccountCategoryName
		}).ToArrayAsync();

		foreach (var summary in amountListSummaryWithCategoryListSource) {
			if (!summary.HasRate) {
				summary.Summary.LatestRate = summary.Summary.AverageRate;
			}
			summary.Summary.TradingAccountCategoryDetailAmountList = summary.CategoryListSource
				.GroupBy(x => x.TradingAccountCategoryId)
				.Select(x => new GetTradingAccountDetailDto.TradingAccountDetailAmountSummary.TradingAccountCategoryDetailAmount {
					TradingAccountCategoryName = categoryList.Single(c => c.TradingAccountCategoryId == x.Key).TradingAccountCategoryName,
					Amount = x.Where(ipa => ipa.TradingAccountId == tradingAccountId && ipa.TradingAccountCategoryId == x.Key).Sum(ipa => ipa.Amount),
					AverageRate = x.Where(
						ipa => ipa.TradingAccountId == tradingAccountId && ipa.TradingAccountCategoryId == x.Key).Sum(ipa => ipa.Amount) == 0 ?
						0 :
						x.Where(ipa => ipa.TradingAccountId == tradingAccountId && ipa.TradingAccountCategoryId == x.Key).Sum(ipa => ipa.Amount * ipa.Price) / x.Where(ipa => ipa.TradingAccountId == tradingAccountId && ipa.TradingAccountCategoryId == x.Key).Sum(ipa => ipa.Amount)
				}).ToArray();
		}
		var amountListSummary = amountListSummaryWithCategoryListSource.Select(x => x.Summary);

		var account = await this._db.TradingAccounts.SingleAsync(x => x.TradingAccountId == tradingAccountId);

		var rates =
			await this._db
				.InvestmentCurrencyUnits
				.Include(x => x.InvestmentCurrencyRates)
				.Select(x => new {
					id = x.Id,
					rate = x.InvestmentCurrencyRates.OrderByDescending(r => r.Date).First().Value
				})
				.ToArrayAsync();

		return new GetTradingAccountDetailDto() {
			TradingAccountName = account.Name,
			TradingAccountLogo = account.Logo,
			TradingAccountDetailAmountList = amountList,
			TradingAccountDetailAmountSummaryList = [.. amountListSummary.OrderByDescending(x => x.Amount * x.LatestRate * rates.First(r => r.id == x.CurrencyUnitId).rate)]
		};
	}

	/// <summary>
	/// 投資商品情報一覧取得
	/// </summary>
	/// <returns>投資商品情報リスト</returns>
	public async Task<GetInvestmentProductListResponseDto[]> GetInvestmentProductList() {
		var rates =
			await this._db
				.InvestmentCurrencyUnits
				.Include(x => x.InvestmentCurrencyRates)
				.Select(x => new {
					id = x.Id,
					rate = x.InvestmentCurrencyRates.OrderByDescending(r => r.Date).First().Value
				})
				.ToArrayAsync();
		var products = await
			this._db
				.InvestmentProducts
				.Include(x => x.InvestmentProductRates)
				.Include(x => x.InvestmentProductAmounts)
				.Select(x => new GetInvestmentProductListResponseDto {
					InvestmentProductId = x.InvestmentProductId,
					Name = x.Name,
					Key = x.Key,
					Type = x.Type,
					Category = x.Category,
					CurrencyUnitId = x.InvestmentCurrencyUnitId,
					Enable = x.Enable,
					Amount = x.InvestmentProductAmounts.Sum(ipa => ipa.Amount),
					AverageRate = x.InvestmentProductAmounts.Sum(ipa => ipa.Amount) == 0 ? 0 : x.InvestmentProductAmounts.Sum(ipa => ipa.Amount * ipa.Price) / x.InvestmentProductAmounts.Sum(ipa => ipa.Amount),
					LatestRate = (double?)x.InvestmentProductRates.OrderByDescending(ipr => ipr.Date).First().Value ?? 0,
					LatestRateDate = x.InvestmentProductRates.Max(ipr => (DateOnly?)ipr.Date)
				})
				.ToArrayAsync();
		foreach (var product in products.Where(x => x.LatestRateDate == null)) {
			product.LatestRate = product.AverageRate;
		}
		return [.. products.OrderByDescending(x => x.Amount * x.LatestRate * rates.First(r => r.id == x.CurrencyUnitId).rate)];
	}

	public async Task<GetInvestmentCurrencyUnitListResponseDto[]> GetInvestmentCurrencyUnitList() {
		return await this._db.InvestmentCurrencyUnits.Include(x => x.InvestmentCurrencyRates).Select(x => new GetInvestmentCurrencyUnitListResponseDto {
			Id = x.Id,
			Name = x.Name,
			Unit = x.Unit,
			NumberOfDecimalPoint = x.NumberOfDecimalPoint,
			LatestRate = x.InvestmentCurrencyRates.OrderByDescending(r => r.Date).First().Value
		}).ToArrayAsync();
	}

	/// <summary>
	/// 証券口座リスト取得
	/// </summary>
	/// <param name="investmentProductId"></param>
	/// <returns></returns>
	public async Task<GetTradingAccountListDto[]> GetTradingAccountListAsync() {
		return await
			this
				._db
				.TradingAccounts
				.Include(x => x.TradingAccountCategories)
				.OrderBy(x => x.TradingAccountId)
				.Select(x => new GetTradingAccountListDto {
					TradingAccountId = x.TradingAccountId,
					Name = x.Name,
					Logo = x.Logo,
					TradingAccountCategories = x.TradingAccountCategories.Select(x => new GetTradingAccountListDto.TradingAccountCategory() {
						TradingAccountCategoryId = x.TradingAccountCategoryId,
						TradingAccountCategoryName = x.TradingAccountCategoryName,
						DefaultFlag = x.DefaultFlag
					}).ToArray()
				})
				.ToArrayAsync();
	}

	public async Task<string[]> GetInvestmentProductTypeList() {
		return await this._db.InvestmentProducts.Select(x => x.Type).Distinct().ToArrayAsync();
	}
	public async Task<string[]> GetInvestmentProductCategoryList() {
		return await this._db.InvestmentProducts.Select(x => x.Category).Distinct().ToArrayAsync();
	}


	/// <summary>
	/// 投資資産推移取得
	/// </summary>
	/// <param name="from">取得対象開始日</param>
	/// <param name="to">取得対象終了日</param>
	/// <returns>投資資産推移データ</returns>
	public async Task<GetInvestmentAssetResponseDto> GetInvestmentAssetsAsync(DateOnly from, DateOnly to) {
		var result = new GetInvestmentAssetResponseDto {
			InvestmentAssetProducts = await this._db
				.InvestmentProducts
				.Select(x =>
					new InvestmentAssetProduct {
						InvestmentProductId = x.InvestmentProductId,
						Name = x.Name,
						Category = x.Category,
						CurrencyUnitId = x.InvestmentCurrencyUnitId,
						DailyRates = x.DailyAssetProgresses.Where(y => y.Date >= from && y.Date <= to).OrderBy(y => y.Date).Select(y => new DailyRate {
							Date = y.Date,
							// 最初の株価より前に買った日は株価がないので、取得価格で評価する
							Rate = y.Rate ?? y.AverageRate,
							Amount = y.Amount,
							AverageRate = y.AverageRate,
							CurrencyRate = y.CurrencyRate
						}).ToArray()
					}).ToArrayAsync()
		};
		return result;
	}

	/// <summary>
	/// 財務データの最終日取得
	/// </summary>
	/// <remarks>
	/// バッチの取得が止まっていないかを画面で確認するために使う。
	/// 株価・為替は、保有中で取得対象になっている商品だけを見る。
	/// </remarks>
	/// <returns>財務データの最終日</returns>
	public async Task<GetLatestDataDatesResponseDto> GetLatestDataDatesAsync() {
		var products = await this._db
			.InvestmentProducts
			.Where(x => x.Enable && x.InvestmentProductAmounts.Sum(ipa => ipa.Amount) != 0)
			.Select(x => new {
				x.InvestmentCurrencyUnitId,
				RateDate = x.InvestmentProductRates.Max(ipr => (DateOnly?)ipr.Date)
			})
			.ToArrayAsync();
		var currencyUnitIds = products.Select(x => x.InvestmentCurrencyUnitId).Distinct().ToArray();
		// Keyのない通貨（日本円）はレートの取得対象外
		var currencyRateDates = await this._db
			.InvestmentCurrencyUnits
			.Where(x => x.Key != null && currencyUnitIds.Contains(x.Id))
			.Select(x => x.InvestmentCurrencyRates.Max(icr => (DateOnly?)icr.Date))
			.ToArrayAsync();

		return new GetLatestDataDatesResponseDto {
			AssetDate = await this._db.MfAssets.MaxAsync(x => (DateOnly?)x.Date),
			InvestmentRateDate = products.Min(x => x.RateDate),
			CurrencyRateDate = currencyRateDates.Min()
		};
	}
}