using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using FinanceTools.Services.Calculations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace FinanceTools.Components.Pages
{
    public partial class Shares_Portfolio
    {
        private const int PageSize = 10;

        [Inject]
        private ApplicationDbContext DbContext { get; set; } = default!;

        [Inject]
        private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

        [Inject]
        private UserManager<ApplicationUser> UserManager { get; set; } = default!;

        private List<EventBuy> buyEvents = [];
        private List<EventSell> sellEvents = [];
        private List<HoldingSummary> holdings = [];
        private Dictionary<string, SharePrice> sharePrices = new(StringComparer.OrdinalIgnoreCase);
        private UserTaxSettings? taxSettings;
        private List<CpiFinancialYear> cpiFinancialYears = [];
        private CashHoldingInput cashInput = new();
        private string? cashSaveMessage;
        private string? cashErrorMessage;
        private int? selectedFinancialYearEndYear;
        private int currentPage;
        private static readonly string[] PortfolioChartColors =
        [
            "#2f6b3b", "#4b83a8", "#8a5ca6", "#d18b32", "#3a8c8c",
            "#b45656", "#708238", "#5967a8", "#aa6e45", "#6e6e6e"
        ];

        private sealed record PortfolioSlice(string Label, decimal Amount, decimal Percentage, string Color, string Path);

        private sealed class CashHoldingInput
        {
            public decimal Amount { get; set; }
        }

        private bool HasCompleteMarketPrices => PortfolioCalculator.HasCompleteMarketPrices(holdings, sharePrices);

        private decimal? TotalMarketValue => HasCompleteMarketPrices
            ? holdings.Sum(holding => GetMarketValue(holding) ?? 0)
            : null;

        /// <summary>
        /// Sum of unrealized P/L across all holdings, mirroring the gating of
        /// TotalMarketValue: null unless every held symbol has an AUD price.
        /// </summary>
        private decimal? TotalUnrealizedProfitLoss => HasCompleteMarketPrices
            ? holdings.Sum(holding => GetUnrealizedProfitLoss(holding) ?? 0)
            : null;

        private decimal TotalPortfolioValueForChart => (TotalMarketValue ?? 0) + cashInput.Amount;

        private List<PortfolioSlice> PortfolioSlices
        {
            get
            {
                if (!HasCompleteMarketPrices)
                {
                    return [];
                }

                List<(string Label, decimal Amount)> values = holdings
                    .Select(holding => (holding.Symbol, GetMarketValue(holding) ?? 0))
                    .Where(value => value.Item2 > 0)
                    .ToList();
                if (cashInput.Amount > 0)
                {
                    values.Add(("Cash", cashInput.Amount));
                }

                decimal total = values.Sum(value => value.Amount);
                if (total <= 0)
                {
                    return [];
                }

                const double center = 100;
                const double radius = 80;
                double angle = -Math.PI / 2;
                List<PortfolioSlice> slices = [];
                for (int index = 0; index < values.Count; index++)
                {
                    (string label, decimal amount) = values[index];
                    double sweep = (double)(amount / total) * Math.PI * 2;
                    string path;
                    if (sweep >= Math.PI * 2 - 0.000001)
                    {
                        path = $"M {center} {center - radius} A {radius} {radius} 0 1 1 {center} {center + radius} A {radius} {radius} 0 1 1 {center} {center - radius} Z";
                    }
                    else
                    {
                        double endAngle = angle + sweep;
                        double startX = center + radius * Math.Cos(angle);
                        double startY = center + radius * Math.Sin(angle);
                        double endX = center + radius * Math.Cos(endAngle);
                        double endY = center + radius * Math.Sin(endAngle);
                        int largeArc = sweep > Math.PI ? 1 : 0;
                        path = FormattableString.Invariant(
                            $"M {center} {center} L {startX:0.###} {startY:0.###} A {radius} {radius} 0 {largeArc} 1 {endX:0.###} {endY:0.###} Z");
                        angle = endAngle;
                    }

                    slices.Add(new PortfolioSlice(
                        label,
                        amount,
                        amount / total,
                        PortfolioChartColors[index % PortfolioChartColors.Length],
                        path));
                }

                return slices;
            }
        }

        private string PortfolioChartLabel =>
            $"Portfolio allocation based on current AUD share prices and cash, total {TotalPortfolioValueForChart.ToString("C2", CultureInfo.CurrentCulture)}";

        private decimal? GetMarketValue(HoldingSummary holding) =>
            PortfolioCalculator.GetMarketValue(holding, sharePrices);

        /// <summary>
        /// Unrealized profit/loss for a holding: current market value minus the
        /// remaining cost basis (excluding brokerage), mirroring how the page
        /// reports realized P/L on the ex-brokerage side. Null when no AUD price
        /// is available for the symbol.
        /// </summary>
        private decimal? GetUnrealizedProfitLoss(HoldingSummary holding) =>
            PortfolioCalculator.GetUnrealizedProfitLoss(holding, sharePrices);

        private static string GetPriceUpdateTooltip(SharePrice price)
        {
            string fetchedAt = price.UpdatedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
            string quoteTime = price.QuoteTimeUtc is DateTimeOffset quoteTimeUtc
                ? $" Source quote time: {quoteTimeUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}."
                : string.Empty;
            return $"Fetched {fetchedAt} from {price.Provider}.{quoteTime}";
        }

        private string EstimateFormula =>
            "Capital gain/loss = allocated sale proceeds after sale brokerage − allocated purchase cost including purchase brokerage. " +
            $"For CGT events before 1 July 2027, each positive parcel gain held for at least 12 months is discounted by 50%; shorter-held gains are not discounted. " +
            $"From 1 July 2027, post-transition gains use an indexed cost base: eligible cost × round(CPI of sale quarter ÷ CPI of cost quarter, 3 decimals); assets held less than 12 months are not indexed. " +
            "For pre-transition assets, the gain to 1 July 2027 uses the entered transition value (the pre-transition gain may receive the 50% discount) and the later gain uses indexed transition value. " +
            $"Estimated tax = positive pre-reform taxable gain × {SelectedMarginalRate + SaleEstimateCalculator.EstimatedMedicareLevyRate:P0}, plus positive post-reform taxable gain × the greater of that rate or 30%. " +
            "Capital losses do not offset gains from other parcels or sales in this estimate. Missing CPI or transition values make the tax estimate incomplete.";

        private IEnumerable<int> FinancialYearEndYears
        {
            get
            {
                int currentFinancialYearEndYear = FinancialYear.EndYear(DateTime.Now);
                return sellEvents
                    .Select(sellEvent => FinancialYear.EndYear(sellEvent.ContractDate))
                    .Union([currentFinancialYearEndYear])
                    .OrderByDescending(year => year)
                    .ToList();
            }
        }

        private IEnumerable<EventSell> FilteredEvents => sellEvents
            .Where(sellEvent => selectedFinancialYearEndYear is null
                || FinancialYear.EndYear(sellEvent.ContractDate) == selectedFinancialYearEndYear)
            .OrderBy(sellEvent => sellEvent.ContractDate);

        private int FilteredEventCount => FilteredEvents.Count();

        private IEnumerable<EventSell> CurrentPageEvents => FilteredEvents
            .Skip(currentPage * PageSize)
            .Take(PageSize);

        private string FinancialYearLabel => selectedFinancialYearEndYear is int year
            ? FinancialYear.Label(year)
            : "any financial year";

        private decimal TotalCostBasisExBrokerage => holdings.Sum(holding => holding.CostBasisExBrokerage);

        private decimal TotalRealizedProfitLoss => holdings.Sum(holding => holding.RealizedProfitLoss);

        private decimal FilteredCapitalGainLoss => FilteredEvents.Sum(sellEvent => GetSaleEstimate(sellEvent).CapitalGainLoss);

        private decimal? FilteredEstimatedTax
        {
            get
            {
                SaleEstimate[] estimates = FilteredEvents
                    .Select(GetSaleEstimate)
                    .ToArray();
                return estimates.Any(estimate => estimate.EstimatedTax is null)
                    ? null
                    : estimates.Sum(estimate => estimate.EstimatedTax!.Value);
            }
        }

        private AustralianIncomeTaxBracket SelectedTaxBracket =>
            taxSettings?.IncomeTaxBracket ?? AustralianIncomeTaxBracket.From135001To190000;

        private decimal SelectedMarginalRate => SelectedTaxBracket.MarginalRate();

        protected override async Task OnInitializedAsync()
        {
            await LoadEventsAsync();
            RebuildHoldings();
            selectedFinancialYearEndYear = FinancialYear.EndYear(DateTime.Now);
        }

        private async Task LoadEventsAsync()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            UserPortfolioSettings? portfolioSettings = await DbContext.UserPortfolioSettings
                .AsNoTracking()
                .SingleOrDefaultAsync(settings => settings.UserId == user.Id);
            cashInput.Amount = portfolioSettings?.CashHoldingAmount ?? 0;
            taxSettings = await DbContext.UserTaxSettings
                .AsNoTracking()
                .Include(settings => settings.CpiFinancialYears)
                .SingleOrDefaultAsync(settings => settings.UserId == user.Id);
            cpiFinancialYears = taxSettings?.CpiFinancialYears.ToList() ?? [];
            buyEvents = await DbContext.BuyEvents
                .AsNoTracking()
                .Include(buyEvent => buyEvent.SellAllocations)
                    .ThenInclude(allocation => allocation.EventSell)
                .Where(buyEvent => buyEvent.UserId == user.Id)
                .ToListAsync();
            sellEvents = await DbContext.SellEvents
                .AsNoTracking()
                .Include(sellEvent => sellEvent.SellAllocations)
                    .ThenInclude(allocation => allocation.EventBuy)
                .Include(sellEvent => sellEvent.Broker)
                .Where(sellEvent => sellEvent.UserId == user.Id)
                .OrderBy(sellEvent => sellEvent.ContractDate)
                .ToListAsync();
            string[] heldSymbols = buyEvents
                .Select(buyEvent => buyEvent.Symbol.Trim().ToUpperInvariant())
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            sharePrices = heldSymbols.Length == 0
                ? new Dictionary<string, SharePrice>(StringComparer.OrdinalIgnoreCase)
                : await DbContext.SharePrices
                    .AsNoTracking()
                    .Where(price => heldSymbols.Contains(price.Symbol))
                    .ToDictionaryAsync(price => price.Symbol, StringComparer.OrdinalIgnoreCase);
            currentPage = 0;
        }

        private async Task SaveCashHoldingAsync()
        {
            cashSaveMessage = null;
            cashErrorMessage = null;
            if (cashInput.Amount < 0)
            {
                cashErrorMessage = "Cash holding must be zero or greater.";
                return;
            }

            ApplicationUser user = await GetCurrentUserAsync();
            UserPortfolioSettings? settings = await DbContext.UserPortfolioSettings
                .SingleOrDefaultAsync(existingSettings => existingSettings.UserId == user.Id);
            if (settings is null)
            {
                settings = new UserPortfolioSettings { UserId = user.Id };
                DbContext.UserPortfolioSettings.Add(settings);
            }

            settings.CashHoldingAmount = cashInput.Amount;
            await DbContext.SaveChangesAsync();
            cashSaveMessage = "Cash holding saved.";
        }

        private SaleEstimate GetSaleEstimate(EventSell sellEvent) =>
            SaleEstimateCalculator.GetEstimate(sellEvent, SelectedTaxBracket, cpiFinancialYears);

        private void RebuildHoldings()
        {
            holdings = PortfolioCalculator.BuildHoldings(buyEvents);
        }

        private void ResetPagination()
        {
            currentPage = 0;
        }

        private void PreviousPage()
        {
            if (currentPage > 0)
            {
                currentPage--;
            }
        }

        private void NextPage()
        {
            if ((currentPage + 1) * PageSize < FilteredEventCount)
            {
                currentPage++;
            }
        }

        private async Task<ApplicationUser> GetCurrentUserAsync()
        {
            AuthenticationState authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            return await UserManager.GetUserAsync(authenticationState.User)
                ?? throw new InvalidOperationException("The authenticated user could not be loaded.");
        }
    }
}
