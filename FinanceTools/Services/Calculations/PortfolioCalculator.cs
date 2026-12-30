using FinanceTools.Data;
using FinanceTools.Data.UserItems;

namespace FinanceTools.Services.Calculations
{
    /// <summary>
    /// A share position aggregated from buy events: quantity still held, remaining
    /// cost basis excluding brokerage, and realized profit/loss from sell
    /// allocations (all ex-brokerage, matching how the portfolio reports P/L).
    /// </summary>
    public sealed record HoldingSummary(
        string Symbol,
        string CompanyName,
        decimal QuantityHeld,
        decimal CostBasisExBrokerage,
        decimal RealizedProfitLoss)
    {
        public decimal AverageCostPerUnitExBrokerage => QuantityHeld != 0
            ? CostBasisExBrokerage / QuantityHeld
            : 0;
    }

    /// <summary>
    /// Pure portfolio calculations shared by the dashboard and the portfolio page
    /// so both report identical market values and realized P/L.
    /// </summary>
    public static class PortfolioCalculator
    {
        /// <summary>
        /// Groups buy events by ticker (case-insensitive), subtracts sell
        /// allocations to derive open holdings, and drops fully sold symbols.
        /// Cost basis and realized P/L are computed ex-brokerage.
        /// </summary>
        public static List<HoldingSummary> BuildHoldings(IEnumerable<EventBuy> buyEvents)
        {
            List<HoldingSummary> rebuiltHoldings = [];
            foreach (IGrouping<string, EventBuy> group in buyEvents
                .GroupBy(buyEvent => buyEvent.Symbol, StringComparer.OrdinalIgnoreCase))
            {
                decimal quantityHeld = group.Sum(buyEvent => buyEvent.Quantity)
                    - group.Sum(buyEvent => buyEvent.SellAllocations
                        .Sum(allocation => allocation.Quantity));
                if (quantityHeld <= 0)
                {
                    continue;
                }
                decimal costBasisExBrokerage = group.Sum(buyEvent => buyEvent.TotalCost - buyEvent.BrokerageFee)
                    - group.Sum(buyEvent => buyEvent.SellAllocations
                        .Sum(allocation => allocation.Quantity * buyEvent.AverageCostPerUnitExBrokerage));
                decimal realizedProfitLoss = group.Sum(buyEvent => buyEvent.SellAllocations
                    .Sum(allocation => allocation.Quantity
                        * (allocation.EventSell.AverageCostPerUnitExBrokerage - buyEvent.AverageCostPerUnitExBrokerage)));
                string companyName = group
                    .Select(buyEvent => buyEvent.CompanyName)
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
                    ?? string.Empty;
                rebuiltHoldings.Add(new HoldingSummary(
                    group.Key,
                    companyName,
                    quantityHeld,
                    costBasisExBrokerage,
                    realizedProfitLoss));
            }
            return rebuiltHoldings
                .OrderBy(holding => holding.Symbol, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Market value of a holding at its latest AUD quote, or null when no
        /// suitable quote exists for the symbol.
        /// </summary>
        public static decimal? GetMarketValue(HoldingSummary holding, IReadOnlyDictionary<string, SharePrice> sharePrices) =>
            sharePrices.TryGetValue(holding.Symbol, out SharePrice? price)
            && price.Currency.Equals("AUD", StringComparison.OrdinalIgnoreCase)
                ? holding.QuantityHeld * price.Price
                : null;

        /// <summary>
        /// Unrealized profit/loss for a holding: current market value minus the
        /// remaining cost basis (excluding brokerage). Null when no AUD price
        /// is available for the symbol.
        /// </summary>
        public static decimal? GetUnrealizedProfitLoss(HoldingSummary holding, IReadOnlyDictionary<string, SharePrice> sharePrices) =>
            GetMarketValue(holding, sharePrices) is decimal marketValue
                ? marketValue - holding.CostBasisExBrokerage
                : null;

        /// <summary>
        /// True when every holding has an AUD quote with a positive price — the
        /// gating condition for reporting market-value totals.
        /// </summary>
        public static bool HasCompleteMarketPrices(IReadOnlyCollection<HoldingSummary> holdings, IReadOnlyDictionary<string, SharePrice> sharePrices) =>
            holdings.All(holding =>
                sharePrices.TryGetValue(holding.Symbol, out SharePrice? price)
                && price.Currency.Equals("AUD", StringComparison.OrdinalIgnoreCase)
                && price.Price > 0);
    }
}