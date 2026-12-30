using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using FinanceTools.Services.Calculations;
using FinanceTools.Static;

namespace FinanceTools.Tests;

/// <summary>
/// Unit tests for the shared calculation helpers extracted from the Blazor pages.
/// Fixtures are hand-computed; tax bracket From135001To190000 has a 37% marginal
/// rate, so with the 2% Medicare levy the effective rate is 39%.
/// </summary>
public class CalculationTests
{
    private static EventBuy Buy(
        string symbol = "SKS",
        decimal quantity = 100,
        decimal totalCost = 905,
        decimal fee = 5,
        DateTime? contractDate = null,
        string companyName = "Test Company",
        decimal? transitionValuePerUnit = null) => new()
    {
        Symbol = symbol,
        CompanyName = companyName,
        Quantity = quantity,
        TotalCost = totalCost,
        BrokerageFee = fee,
        ContractDate = contractDate ?? new DateTime(2025, 6, 1),
        TransitionValuePerUnit = transitionValuePerUnit
    };

    private static EventSell Sell(
        decimal quantity = 40,
        decimal totalCapital = 405,
        decimal fee = 5,
        DateTime? contractDate = null,
        params (EventBuy buy, decimal quantity)[] allocations) =>
        new()
    {
        Quantity = quantity,
        TotalCapital = totalCapital,
        BrokerageFee = fee,
        ContractDate = contractDate ?? new DateTime(2026, 9, 1)
    };

    private static void Link(EventSell sell, EventBuy buy, decimal quantity)
    {
        var allocation = new EventSellAllocation { EventBuy = buy, EventSell = sell, Quantity = quantity };
        sell.SellAllocations.Add(allocation);
        buy.SellAllocations.Add(allocation);
    }

    private static CpiFinancialYear CpiYear(int endYear, decimal? september = null, decimal? december = null, decimal? march = null, decimal? june = null) =>
        new()
    {
        FinancialYearEndYear = endYear,
        SeptemberQuarterIndex = september,
        DecemberQuarterIndex = december,
        MarchQuarterIndex = march,
        JuneQuarterIndex = june
    };

    private static SharePrice Price(string symbol, decimal price, string currency = "AUD") => new()
    {
        Symbol = symbol,
        Price = price,
        Currency = currency,
        Provider = "Test",
        UpdatedAtUtc = DateTimeOffset.UtcNow,
        QuoteTimeUtc = DateTimeOffset.UtcNow
    };

    // ---------- FinancialYear ----------

    [Fact]
    public void EndYear_JuneBelongsToSameYear() =>
        Assert.Equal(2026, FinancialYear.EndYear(new DateTime(2026, 6, 30)));

    [Fact]
    public void EndYear_JulyBelongsToFollowingYear() =>
        Assert.Equal(2027, FinancialYear.EndYear(new DateTime(2026, 7, 1)));

    [Fact]
    public void EndYear_DecemberBelongsToFollowingYear() =>
        Assert.Equal(2026, FinancialYear.EndYear(new DateTime(2025, 12, 31)));

    [Fact]
    public void Label_FormatsAsAustralianFinancialYear()
    {
        Assert.Equal("FY 2026-27", FinancialYear.Label(2027));
        Assert.Equal("FY 2025-26", FinancialYear.Label(2026));
    }

    // ---------- PortfolioCalculator.BuildHoldings ----------

    [Fact]
    public void BuildHoldings_PartialSaleDerivesOpenPositionExBrokerage()
    {
        var buy = Buy(quantity: 100, totalCost: 905, fee: 5);
        var sell = Sell(quantity: 40, totalCapital: 405, fee: 5);
        Link(sell, buy, 40);

        List<HoldingSummary> holdings = PortfolioCalculator.BuildHoldings([buy]);

        var holding = Assert.Single(holdings);
        Assert.Equal("SKS", holding.Symbol);
        Assert.Equal("Test Company", holding.CompanyName);
        Assert.Equal(60, holding.QuantityHeld);
        // (905 - 5) - 40 * 9.00 = 540
        Assert.Equal(540m, holding.CostBasisExBrokerage);
        // 40 * (10.00 - 9.00) = 40
        Assert.Equal(40m, holding.RealizedProfitLoss);
        Assert.Equal(9m, holding.AverageCostPerUnitExBrokerage);
    }

    [Fact]
    public void BuildHoldings_FullySoldSymbolIsDropped()
    {
        var buy = Buy(quantity: 100, totalCost: 905, fee: 5);
        var sell = Sell(quantity: 100, totalCapital: 1005, fee: 5);
        Link(sell, buy, 100);

        Assert.Empty(PortfolioCalculator.BuildHoldings([buy]));
    }

    [Fact]
    public void BuildHoldings_MergesCaseInsensitiveSymbols()
    {
        var buy1 = Buy(symbol: "sks", quantity: 50, totalCost: 452.5m, fee: 2.5m, companyName: "");
        var buy2 = Buy(symbol: "SKS", quantity: 50, totalCost: 452.5m, fee: 2.5m, companyName: "Merged Co");

        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy1, buy2]));
        Assert.Equal(100, holding.QuantityHeld);
        Assert.Equal(900m, holding.CostBasisExBrokerage);
        Assert.Equal("Merged Co", holding.CompanyName);
    }

    [Fact]
    public void BuildHoldings_SortsBySymbol()
    {
        var sks = Buy(symbol: "SKS");
        var ooo = Buy(symbol: "OOO");

        var holdings = PortfolioCalculator.BuildHoldings([sks, ooo]);
        Assert.Equal(["OOO", "SKS"], holdings.Select(h => h.Symbol));
    }

    [Fact]
    public void BuildHoldings_NoBuysProducesNoHoldings() =>
        Assert.Empty(PortfolioCalculator.BuildHoldings([]));

    // ---------- PortfolioCalculator market value ----------

    [Fact]
    public void GetMarketValue_AudPrice()
    {
        var buy = Buy();
        var sell = Sell();
        Link(sell, buy, 40);
        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy]));

        var prices = new Dictionary<string, SharePrice> { ["SKS"] = Price("SKS", 9.5m) };
        Assert.Equal(570m, PortfolioCalculator.GetMarketValue(holding, prices));
    }

    [Fact]
    public void GetMarketValue_MissingPriceIsNull()
    {
        var buy = Buy();
        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy]));
        Assert.Null(PortfolioCalculator.GetMarketValue(holding, new Dictionary<string, SharePrice>()));
    }

    [Fact]
    public void GetMarketValue_NonAudPriceIsNull()
    {
        var buy = Buy();
        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy]));
        var prices = new Dictionary<string, SharePrice> { ["SKS"] = Price("SKS", 9.5m, "USD") };
        Assert.Null(PortfolioCalculator.GetMarketValue(holding, prices));
    }

    [Fact]
    public void GetUnrealizedProfitLoss_MarketValueMinusCostBasis()
    {
        var buy = Buy();
        var sell = Sell();
        Link(sell, buy, 40);
        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy]));

        var prices = new Dictionary<string, SharePrice> { ["SKS"] = Price("SKS", 9.5m) };
        // 60 * 9.5 - 540 = 30
        Assert.Equal(30m, PortfolioCalculator.GetUnrealizedProfitLoss(holding, prices));
    }

    [Fact]
    public void GetUnrealizedProfitLoss_MissingPriceIsNull()
    {
        var buy = Buy();
        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy]));
        Assert.Null(PortfolioCalculator.GetUnrealizedProfitLoss(holding, new Dictionary<string, SharePrice>()));
    }

    [Fact]
    public void HasCompleteMarketPrices_GatesOnAudAndPositivePrice()
    {
        var buy = Buy();
        var holding = Assert.Single(PortfolioCalculator.BuildHoldings([buy]));

        Assert.True(PortfolioCalculator.HasCompleteMarketPrices(
            [holding], new Dictionary<string, SharePrice> { ["SKS"] = Price("SKS", 9.5m) }));
        Assert.False(PortfolioCalculator.HasCompleteMarketPrices(
            [holding], new Dictionary<string, SharePrice> { ["SKS"] = Price("SKS", 0m) }));
        Assert.False(PortfolioCalculator.HasCompleteMarketPrices(
            [holding], new Dictionary<string, SharePrice> { ["SKS"] = Price("SKS", 9.5m, "USD") }));
        Assert.False(PortfolioCalculator.HasCompleteMarketPrices(
            [holding], new Dictionary<string, SharePrice>()));
    }

    // ---------- SaleEstimateCalculator.GetEstimate ----------

    private static readonly AustralianIncomeTaxBracket DefaultBracket = AustralianIncomeTaxBracket.From135001To190000;

    [Fact]
    public void GetEstimate_PreReformGainHeldTwelveMonthsGetsHalfDiscount()
    {
        var buy = Buy(contractDate: new DateTime(2025, 6, 1));
        var sell = Sell(contractDate: new DateTime(2026, 9, 1));
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        // proceeds 400 - cost base 905*40/100 = 38; taxable 19 after discount
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Equal(7.41m, estimate.EstimatedTax!.Value); // 19 * 0.39
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_PreReformShortHoldNoDiscount()
    {
        var buy = Buy(contractDate: new DateTime(2026, 5, 1));
        var sell = Sell(contractDate: new DateTime(2026, 9, 1));
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Equal(14.82m, estimate.EstimatedTax!.Value); // 38 * 0.39
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_LossParcelHasZeroTaxAndNegativeGain()
    {
        var buy = Buy(totalCost: 1005);
        var sell = Sell(totalCapital: 305);
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        // proceeds 300 - cost base 1005*40/100 = 402 → -102
        Assert.Equal(-102m, estimate.CapitalGainLoss);
        Assert.Equal(0m, estimate.EstimatedTax!.Value);
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_EmptySellIsZero()
    {
        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(new EventSell(), DefaultBracket, []);
        Assert.Equal(0m, estimate.CapitalGainLoss);
        Assert.Equal(0m, estimate.EstimatedTax!.Value);
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_PostReformHeldTwelveMonthsIndexesCostBase()
    {
        var buy = Buy(contractDate: new DateTime(2027, 9, 15));
        var sell = Sell(contractDate: new DateTime(2028, 12, 1));
        Link(sell, buy, 40);

        var cpi = new[] { CpiYear(2028, september: 1.0m), CpiYear(2029, december: 1.05m) };
        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, cpi);
        // factor 1.05; indexed cost 362*1.05 = 380.10; taxable 400 - 380.10 = 19.90
        Assert.Equal(38m, estimate.CapitalGainLoss); // raw, unindexed
        Assert.Equal(7.761m, estimate.EstimatedTax!.Value); // 19.90 * 0.39
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_PostReformMissingCpiReportsMissingInput()
    {
        var buy = Buy(contractDate: new DateTime(2027, 9, 15));
        var sell = Sell(contractDate: new DateTime(2028, 12, 1));
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Null(estimate.EstimatedTax);
        Assert.Equal("CPI values", estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_PostReformShortHoldSkipsIndexationEvenWhenCpiMissing()
    {
        var buy = Buy(contractDate: new DateTime(2028, 6, 1)); // FY2028 June quarter, index absent
        var sell = Sell(contractDate: new DateTime(2028, 12, 1)); // FY2029 December
        Link(sell, buy, 40);

        // Held < 12 months, so the cost base must not be indexed and CPI must not be consulted.
        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, [CpiYear(2029, december: 2.0m)]);
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Equal(14.82m, estimate.EstimatedTax!.Value); // 38 * 0.39
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_PreReformBuyPostReformSellMissingTransitionValue()
    {
        var buy = Buy(contractDate: new DateTime(2026, 8, 1));
        var sell = Sell(contractDate: new DateTime(2027, 9, 1));
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Null(estimate.EstimatedTax);
        Assert.Equal("transition value", estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_TransitionLotSplitsPreAndPostReformGains()
    {
        var buy = Buy(contractDate: new DateTime(2026, 8, 1), transitionValuePerUnit: 9.20m);
        var sell = Sell(contractDate: new DateTime(2027, 9, 1));
        Link(sell, buy, 40);

        // Transition cost base 40 * 9.20 = 368; pre-transition gain 368 - 362 = 6,
        // held ≥ 12 months → taxable 3. Both quarters fall in FY2028 Q1, so the
        // transition indexation factor is 1. Post-transition gain 400 - 368 = 32.
        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Equal(13.65m, estimate.EstimatedTax!.Value); // (3 + 32) * 0.39
        Assert.Null(estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_TransitionLotMissingCpiReportsMissingInput()
    {
        var buy = Buy(contractDate: new DateTime(2026, 8, 1), transitionValuePerUnit: 9.20m);
        var sell = Sell(contractDate: new DateTime(2028, 12, 1)); // different CPI quarter from 1 Jul 2027
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, DefaultBracket, []);
        Assert.Equal(38m, estimate.CapitalGainLoss);
        Assert.Null(estimate.EstimatedTax);
        Assert.Equal("CPI values", estimate.MissingInput);
    }

    [Fact]
    public void GetEstimate_TopBracketUsesHigherRate()
    {
        var buy = Buy(contractDate: new DateTime(2025, 6, 1));
        var sell = Sell(contractDate: new DateTime(2026, 9, 1));
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, AustralianIncomeTaxBracket.Over190000, []);
        Assert.Equal(8.93m, estimate.EstimatedTax!.Value); // 19 * 0.47
    }

    [Fact]
    public void GetEstimate_LowBracketPreReformUsesMedicareOnly()
    {
        var buy = Buy(contractDate: new DateTime(2025, 6, 1));
        var sell = Sell(contractDate: new DateTime(2026, 9, 1));
        Link(sell, buy, 40);

        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, AustralianIncomeTaxBracket.Under18200, []);
        Assert.Equal(0.38m, estimate.EstimatedTax!.Value); // 19 * 0.02
    }

    [Fact]
    public void GetEstimate_LowBracketPostReformUsesThirtyPercentMinimum()
    {
        var buy = Buy(contractDate: new DateTime(2027, 9, 15));
        var sell = Sell(contractDate: new DateTime(2028, 12, 1));
        Link(sell, buy, 40);

        var cpi = new[] { CpiYear(2028, september: 1.0m), CpiYear(2029, december: 1.05m) };
        SaleEstimate estimate = SaleEstimateCalculator.GetEstimate(sell, AustralianIncomeTaxBracket.Under18200, cpi);
        Assert.Equal(5.97m, estimate.EstimatedTax!.Value); // 19.90 * max(0.02, 0.30)
    }

    // ---------- SaleEstimateCalculator.GetIndexationFactor ----------

    [Fact]
    public void GetIndexationFactor_SameQuarterIsOne() =>
        Assert.Equal(1m, SaleEstimateCalculator.GetIndexationFactor(
            new DateTime(2025, 7, 10), new DateTime(2025, 8, 20), []));

    [Fact]
    public void GetIndexationFactor_CrossQuarterDividesIndices()
    {
        var cpi = new[] { CpiYear(2025, june: 2.9m), CpiYear(2026, september: 3.0m) };
        // 3.0 / 2.9 = 1.03448… → 1.034 (3 dp)
        Assert.Equal(1.034m, SaleEstimateCalculator.GetIndexationFactor(
            new DateTime(2025, 6, 15), new DateTime(2025, 9, 15), cpi));
    }

    [Fact]
    public void GetIndexationFactor_MissingIndexIsNull() =>
        Assert.Null(SaleEstimateCalculator.GetIndexationFactor(
            new DateTime(2025, 6, 15), new DateTime(2025, 9, 15), []));

    [Fact]
    public void GetIndexationFactor_PartialCpiIsNull()
    {
        var cpi = new[] { CpiYear(2025, june: 2.9m) }; // disposal quarter missing
        Assert.Null(SaleEstimateCalculator.GetIndexationFactor(
            new DateTime(2025, 6, 15), new DateTime(2025, 9, 15), cpi));
    }

    // ---------- SaleEstimateCalculator.GetCpiQuarterKey ----------

    [Theory]
    [InlineData(2027, 7, 1, 2028, 1)]
    [InlineData(2027, 12, 31, 2028, 2)]
    [InlineData(2028, 3, 1, 2028, 3)]
    [InlineData(2028, 6, 30, 2028, 4)]
    public void GetCpiQuarterKey_MapsMonthsToQuarters(int year, int month, int day, int expectedFy, int expectedQuarter)
    {
        var (fy, quarter) = SaleEstimateCalculator.GetCpiQuarterKey(new DateTime(year, month, day));
        Assert.Equal(expectedFy, fy);
        Assert.Equal(expectedQuarter, quarter);
    }

    // ---------- PriceChartMath ----------

    [Fact]
    public void IndexTo100_ScalesToFirstPrice()
    {
        Assert.Equal(105.56m, PriceChartMath.IndexTo100(9.5m, 9.0m));
        Assert.Equal(100m, PriceChartMath.IndexTo100(9m, 9m));
        Assert.Equal(50m, PriceChartMath.IndexTo100(10m, 20m));
    }

    [Theory]
    [InlineData(93.3, 107.4, 4, 90, 110, 5)]
    [InlineData(100, 100, 4, 95, 105, 5)]
    [InlineData(0, 0, 4, -5, 5, 5)]
    [InlineData(0, 100, 4, 0, 100, 50)]
    public void NiceAxis_RoundBoundsAndStep(double min, double max, int targetTicks, double expectedMin, double expectedMax, double expectedStep)
    {
        var (niceMin, niceMax, niceStep) = PriceChartMath.NiceAxis(min, max, targetTicks);
        Assert.Equal(expectedMin, niceMin);
        Assert.Equal(expectedMax, niceMax);
        Assert.Equal(expectedStep, niceStep);
    }

    // ---------- BrokerLookup fees ----------

    [Theory]
    [InlineData(500, 5)]
    [InlineData(1000, 5)]
    [InlineData(1000.01, 10)]
    [InlineData(3000, 10)]
    [InlineData(3000.01, 19.95)]
    [InlineData(10000, 19.95)]
    [InlineData(10000.01, 29.95)]
    [InlineData(25000, 29.95)]
    [InlineData(25001, 300.012)]
    public void CommSecBrokerageFee_Tiers(decimal tradeValue, decimal expectedFee)
    {
        PredefinedBroker commSec = BrokerLookup.Brokers().Single(b => b.Name == "CommSec");
        Assert.Equal(expectedFee, commSec.BrokerageFee(tradeValue));
    }

    [Fact]
    public void BrokersWithoutFeeScheduleReturnZero()
    {
        PredefinedBroker etoro = BrokerLookup.Brokers().Single(b => b.Name == "eToro");
        Assert.Equal(0m, etoro.BrokerageFee(5000));
    }
}