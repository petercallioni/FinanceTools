using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FinanceTools.Components.Pages
{
    public partial class Home
    {
        private const int RecentActivityCount = 5;

        [Inject]
        private ApplicationDbContext DbContext { get; set; } = default!;

        [Inject]
        private UserManager<ApplicationUser> UserManager { get; set; } = default!;

        [CascadingParameter]
        private HttpContext HttpContext { get; set; } = default!;

        private ApplicationUser? user;

        private decimal cashHoldingAmount;
        private decimal? holdingsMarketValue;
        private decimal realizedProfitLoss;
        private IReadOnlyList<SharePrice> sharePrices = [];
        private IReadOnlyList<RecentActivityItem> recentActivity = [];
        private WfhFinancialYearSummary? wfhSummary;

        protected override async Task OnInitializedAsync()
        {
            if (HttpContext.User.Identity is { IsAuthenticated: true })
            {
                user = await UserManager.GetUserAsync(HttpContext.User);
            }

            if (user is null)
            {
                // Guest: the welcome view needs no data.
                return;
            }

            await LoadDashboardAsync(user);
        }

        private async Task LoadDashboardAsync(ApplicationUser user)
        {
            List<SharePrice> trackedPrices = await DbContext.SharePrices
                .AsNoTracking()
                .ToListAsync();

            Dictionary<string, SharePrice> pricesBySymbol = new(StringComparer.OrdinalIgnoreCase);
            foreach (SharePrice price in trackedPrices)
            {
                pricesBySymbol[price.Symbol] = price;
            }

            List<EventBuy> buyEvents = await DbContext.BuyEvents
                .AsNoTracking()
                .Include(buyEvent => buyEvent.SellAllocations)
                    .ThenInclude(allocation => allocation.EventSell)
                .Where(buyEvent => buyEvent.UserId == user.Id)
                .ToListAsync();

            BuildPortfolioSnapshot(buyEvents, pricesBySymbol);

            sharePrices = trackedPrices
                .OrderBy(price => price.Symbol, StringComparer.OrdinalIgnoreCase)
                .ToList();

            UserPortfolioSettings? portfolioSettings = await DbContext.UserPortfolioSettings
                .AsNoTracking()
                .SingleOrDefaultAsync(settings => settings.UserId == user.Id);
            cashHoldingAmount = portfolioSettings?.CashHoldingAmount ?? 0m;

            await LoadRecentActivityAsync(user, buyEvents);

            int financialYearEndYear = GetFinancialYearEndYear(DateTime.Today);
            wfhSummary = await LoadWfhSummaryAsync(user, financialYearEndYear);
        }

        /// <summary>
        /// Mirrors Shares_Portfolio.RebuildHoldings so the dashboard and the portfolio page
        /// always report the same market value and realized P&amp;L.
        /// </summary>
        private void BuildPortfolioSnapshot(List<EventBuy> buyEvents, Dictionary<string, SharePrice> pricesBySymbol)
        {
            int openHoldingsCount = 0;
            decimal marketValue = 0m;
            bool hasMarketValue = true;
            realizedProfitLoss = 0m;

            foreach (IGrouping<string, EventBuy> symbolGroup in buyEvents
                .GroupBy(buyEvent => buyEvent.Symbol, StringComparer.OrdinalIgnoreCase))
            {
                List<EventBuy> buyEventGroup = symbolGroup.ToList();

                decimal quantityHeld = buyEventGroup.Sum(buyEvent => buyEvent.Quantity)
                    - buyEventGroup.SelectMany(buyEvent => buyEvent.SellAllocations)
                        .Sum(allocation => allocation.Quantity);

                if (quantityHeld <= 0m)
                {
                    continue;
                }

                openHoldingsCount++;

                if (!pricesBySymbol.TryGetValue(symbolGroup.Key, out SharePrice? price)
                    || price.Currency != "AUD"
                    || price.Price <= 0m)
                {
                    hasMarketValue = false;
                }
                else
                {
                    marketValue += quantityHeld * price.Price;
                }

                foreach (EventBuy buyEvent in buyEventGroup)
                {
                    foreach (EventSellAllocation allocation in buyEvent.SellAllocations)
                    {
                        EventSell sellEvent = allocation.EventSell;
                        realizedProfitLoss += allocation.Quantity
                            * (sellEvent.AverageCostPerUnitExBrokerage - buyEvent.AverageCostPerUnitExBrokerage);
                    }
                }
            }

            holdingsMarketValue = openHoldingsCount > 0 && hasMarketValue ? marketValue : null;
        }

        private async Task LoadRecentActivityAsync(ApplicationUser user, List<EventBuy> buyEvents)
        {
            List<EventSell> sellEvents = await DbContext.SellEvents
                .AsNoTracking()
                .Include(sellEvent => sellEvent.SellAllocations)
                    .ThenInclude(allocation => allocation.EventBuy)
                .Where(sellEvent => sellEvent.UserId == user.Id)
                .OrderByDescending(sellEvent => sellEvent.ContractDate)
                .Take(RecentActivityCount)
                .ToListAsync();

            List<RecentActivityItem> items = buyEvents
                .OrderByDescending(buyEvent => buyEvent.ContractDate)
                .Take(RecentActivityCount)
                .Select(buyEvent => new RecentActivityItem(
                    buyEvent.ContractDate,
                    "Bought",
                    buyEvent.Symbol,
                    buyEvent.Quantity,
                    buyEvent.TotalCost))
                .Concat(sellEvents.Select(sellEvent => new RecentActivityItem(
                    sellEvent.ContractDate,
                    "Sold",
                    sellEvent.SellAllocations.FirstOrDefault()?.EventBuy?.Symbol ?? string.Empty,
                    sellEvent.Quantity,
                    sellEvent.TotalCapital)))
                .OrderByDescending(item => item.Date)
                .Take(RecentActivityCount)
                .ToList();

            recentActivity = items;
        }

        /// <summary>
        /// Mirrors WFH_Ledger.GetFinancialYearSummary for the current financial year.
        /// </summary>
        private async Task<WfhFinancialYearSummary> LoadWfhSummaryAsync(ApplicationUser user, int financialYearEndYear)
        {
            DateTime start = new DateTime(financialYearEndYear - 1, 7, 1);
            DateTime end = new DateTime(financialYearEndYear, 6, 30);

            List<WorkFromHomeDay> days = await DbContext.WorkFromHomeDays
                .AsNoTracking()
                .Where(day => day.UserId == user.Id && day.Date.Date >= start && day.Date.Date <= end)
                .ToListAsync();

            List<WorkFromHomePattern> patterns = await DbContext.WorkFromHomePatterns
                .AsNoTracking()
                .Where(pattern => pattern.UserId == user.Id)
                .ToListAsync();

            List<WorkFromHomeExclusion> exclusions = await DbContext.WorkFromHomeExclusions
                .AsNoTracking()
                .Where(exclusion => exclusion.UserId == user.Id)
                .ToListAsync();

            HashSet<DateTime> recordedDates = days
                .Select(day => day.Date.Date)
                .ToHashSet();

            Dictionary<DayOfWeek, decimal> patternHoursByWeekday = patterns
                .GroupBy(pattern => pattern.DayOfWeek)
                .ToDictionary(group => group.Key, group => group.First().Hours);

            HashSet<DateTime> excludedDates = exclusions
                .Select(exclusion => exclusion.Date.Date)
                .ToHashSet();

            int recurringDays = 0;
            decimal recurringHours = 0m;
            for (DateTime date = start; date <= end; date = date.AddDays(1))
            {
                if (recordedDates.Contains(date) || excludedDates.Contains(date))
                {
                    continue;
                }
                if (patternHoursByWeekday.TryGetValue(date.DayOfWeek, out decimal patternHours))
                {
                    recurringDays++;
                    recurringHours += patternHours;
                }
            }

            decimal recordedHours = days.Sum(day => day.Hours);

            return new WfhFinancialYearSummary(
                FinancialYearLabel(financialYearEndYear),
                days.Count,
                recordedHours,
                recurringDays,
                recurringHours);
        }

        private static int GetFinancialYearEndYear(DateTime date)
        {
            return date.Month >= 7 ? date.Year + 1 : date.Year;
        }

        private static string FinancialYearLabel(int financialYearEndYear)
        {
            return $"FY {financialYearEndYear - 1}-{financialYearEndYear % 100:00}";
        }

        private static string PriceUpdatedText(SharePrice price)
        {
            return $"Fetched {price.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm 'UTC'")} from {price.Provider}.";
        }

        private string RealizedProfitLossCssClass => realizedProfitLoss >= 0m ? "text-success" : "text-danger";

        private sealed record RecentActivityItem(DateTime Date, string Kind, string Symbol, decimal Quantity, decimal Amount);

        private sealed record WfhFinancialYearSummary(
            string Label,
            int RecordedDayCount,
            decimal RecordedHours,
            int RecurringDayCount,
            decimal RecurringHours)
        {
            public decimal TotalHours => RecordedHours + RecurringHours;
            public int TotalDays => RecordedDayCount + RecurringDayCount;
        }
    }
}
