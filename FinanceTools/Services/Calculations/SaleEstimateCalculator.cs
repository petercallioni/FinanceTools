using FinanceTools.Data;
using FinanceTools.Data.UserItems;

namespace FinanceTools.Services.Calculations
{
    /// <summary>
    /// Estimated capital gain/loss and tax for a sell event under the Australian
    /// CGT rules modelled by the app: a 50% discount for gains held at least
    /// 12 months before 1 July 2027, CPI indexation of eligible cost bases from
    /// 1 July 2027, and transition values for assets bought before then.
    /// </summary>
    public sealed record SaleEstimate(decimal CapitalGainLoss, decimal? EstimatedTax, string? MissingInput);

    public static class SaleEstimateCalculator
    {
        public const decimal EstimatedMedicareLevyRate = 0.02m;
        public const decimal ReformMinimumTaxRate = 0.30m;
        public static readonly DateTime CgtReformStartDate = new(2027, 7, 1);

        /// <summary>
        /// Estimates the capital gain/loss and tax for one sell event. Capital
        /// losses do not offset gains from other parcels or sales. EstimatedTax
        /// is null when a required CPI or transition value is missing;
        /// MissingInput then names what is missing.
        /// </summary>
        public static SaleEstimate GetEstimate(
            EventSell sellEvent,
            AustralianIncomeTaxBracket taxBracket,
            IReadOnlyCollection<CpiFinancialYear> cpiFinancialYears)
        {
            if (sellEvent.Quantity == 0 || sellEvent.SellAllocations.Count == 0)
            {
                return new SaleEstimate(0, 0, null);
            }

            decimal netSaleProceeds = sellEvent.TotalCapital - sellEvent.BrokerageFee;
            decimal capitalGainLoss = sellEvent.SellAllocations.Sum(allocation =>
            {
                EventBuy buyEvent = allocation.EventBuy;
                decimal allocatedProceeds = netSaleProceeds * allocation.Quantity / sellEvent.Quantity;
                decimal allocatedCostBase = buyEvent.Quantity == 0
                    ? 0
                    : buyEvent.TotalCost * allocation.Quantity / buyEvent.Quantity;
                return allocatedProceeds - allocatedCostBase;
            });
            decimal preReformTaxableGain = 0;
            decimal postReformTaxableGain = 0;
            foreach (EventSellAllocation allocation in sellEvent.SellAllocations)
            {
                EventBuy buyEvent = allocation.EventBuy;
                decimal allocatedProceeds = netSaleProceeds * allocation.Quantity / sellEvent.Quantity;
                decimal allocatedCostBase = buyEvent.Quantity == 0
                    ? 0
                    : buyEvent.TotalCost * allocation.Quantity / buyEvent.Quantity;
                decimal parcelGain = allocatedProceeds - allocatedCostBase;
                bool heldForAtLeastTwelveMonths =
                    sellEvent.ContractDate >= buyEvent.ContractDate.AddMonths(12);

                if (sellEvent.ContractDate < CgtReformStartDate)
                {
                    if (parcelGain > 0)
                    {
                        preReformTaxableGain += parcelGain * (heldForAtLeastTwelveMonths ? 0.5m : 1m);
                    }
                    continue;
                }

                if (buyEvent.ContractDate < CgtReformStartDate)
                {
                    if (buyEvent.TransitionValuePerUnit is not decimal transitionValuePerUnit)
                    {
                        return new SaleEstimate(capitalGainLoss, null, "transition value");
                    }

                    decimal transitionCostBase = allocation.Quantity * transitionValuePerUnit;
                    decimal preTransitionGain = transitionCostBase - allocatedCostBase;
                    if (preTransitionGain > 0)
                    {
                        preReformTaxableGain += preTransitionGain * (heldForAtLeastTwelveMonths ? 0.5m : 1m);
                    }

                    decimal? transitionIndexationFactor = GetIndexationFactor(CgtReformStartDate, sellEvent.ContractDate, cpiFinancialYears);
                    if (transitionIndexationFactor is null)
                    {
                        return new SaleEstimate(capitalGainLoss, null, "CPI values");
                    }

                    decimal indexedTransitionCostBase = transitionCostBase * transitionIndexationFactor.Value;
                    decimal postTransitionGain = allocatedProceeds - indexedTransitionCostBase;
                    postReformTaxableGain += Math.Max(0, postTransitionGain);
                    continue;
                }

                decimal indexedCostBase = allocatedCostBase;
                if (heldForAtLeastTwelveMonths)
                {
                    decimal? indexationFactor = GetIndexationFactor(buyEvent.ContractDate, sellEvent.ContractDate, cpiFinancialYears);
                    if (indexationFactor is null)
                    {
                        return new SaleEstimate(capitalGainLoss, null, "CPI values");
                    }
                    indexedCostBase *= indexationFactor.Value;
                }

                postReformTaxableGain += Math.Max(0, allocatedProceeds - indexedCostBase);
            }

            decimal marginalRateWithMedicare = taxBracket.MarginalRate() + EstimatedMedicareLevyRate;
            decimal postReformTaxRate = Math.Max(marginalRateWithMedicare, ReformMinimumTaxRate);
            decimal estimatedTax = preReformTaxableGain * marginalRateWithMedicare
                + postReformTaxableGain * postReformTaxRate;

            return new SaleEstimate(capitalGainLoss, estimatedTax, null);
        }

        /// <summary>
        /// CPI indexation factor for a cost base acquired on <paramref name="costDate"/>
        /// and disposed of on <paramref name="disposalDate"/>: 1 when both dates fall
        /// in the same CPI quarter, otherwise the disposal-quarter index divided by
        /// the cost-quarter index, rounded to 3 decimals. Null when either quarter's
        /// index has not been entered.
        /// </summary>
        public static decimal? GetIndexationFactor(
            DateTime costDate,
            DateTime disposalDate,
            IReadOnlyCollection<CpiFinancialYear> cpiFinancialYears)
        {
            if (GetCpiQuarterKey(costDate) == GetCpiQuarterKey(disposalDate))
            {
                return 1m;
            }

            decimal? costQuarterIndex = GetQuarterIndex(costDate, cpiFinancialYears);
            decimal? disposalQuarterIndex = GetQuarterIndex(disposalDate, cpiFinancialYears);
            if (costQuarterIndex is null || disposalQuarterIndex is null)
            {
                return null;
            }

            decimal factor = disposalQuarterIndex.Value / costQuarterIndex.Value;
            return Math.Round(factor, 3, MidpointRounding.AwayFromZero);
        }

        public static (int FinancialYearEndYear, int Quarter) GetCpiQuarterKey(DateTime date) =>
            (FinancialYear.EndYear(date), date.Month switch
            {
                7 or 8 or 9 => 1,
                10 or 11 or 12 => 2,
                1 or 2 or 3 => 3,
                4 or 5 or 6 => 4,
                _ => 0
            });

        public static decimal? GetQuarterIndex(DateTime date, IReadOnlyCollection<CpiFinancialYear> cpiFinancialYears)
        {
            int financialYearEndYear = FinancialYear.EndYear(date);
            CpiFinancialYear? cpiYear = cpiFinancialYears
                .FirstOrDefault(year => year.FinancialYearEndYear == financialYearEndYear);
            if (cpiYear is null)
            {
                return null;
            }

            return date.Month switch
            {
                7 or 8 or 9 => cpiYear.SeptemberQuarterIndex,
                10 or 11 or 12 => cpiYear.DecemberQuarterIndex,
                1 or 2 or 3 => cpiYear.MarchQuarterIndex,
                4 or 5 or 6 => cpiYear.JuneQuarterIndex,
                _ => null
            };
        }
    }
}