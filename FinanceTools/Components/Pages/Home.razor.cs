using System.Globalization;
using System.Text;
using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using FinanceTools.Services.Calculations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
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

        [Inject]
        private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

        private ApplicationUser? user;

        private decimal cashHoldingAmount;
        private decimal? holdingsMarketValue;
        private decimal realizedProfitLoss;
        private IReadOnlyList<SharePrice> sharePrices = [];
        private IReadOnlyList<RecentActivityItem> recentActivity = [];
        private WfhFinancialYearSummary? wfhSummary;

        private bool priceChartHasData;
        private bool priceChartHasVisibleSeries;
        private IReadOnlyList<PriceChartLegendItem> priceChartLegend = [];
        private MarkupString priceChartMarkup = new MarkupString(string.Empty);
        private IReadOnlyList<SharePriceHistory> priceHistoryRows = [];
        private IReadOnlyList<string> priceChartSymbols = [];
        private int? chartRangeDays;
        private HashSet<string> chartHiddenSymbols = new(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] PriceChartColors =
        [
            "#2f6b3b", "#4b83a8", "#8a5ca6", "#d18b32", "#3a8c8c",
            "#b45656", "#708238", "#5967a8", "#aa6e45", "#6e6e6e"
        ];

        private const string BenchmarkColor = "#6c757d";
        private const string BenchmarkSymbol = "XJO";

        private static readonly (string Label, int? Days)[] ChartRanges =
        [
            ("30d", 30),
            ("90d", 90),
            ("1y", 365),
            ("All", null)
        ];

        protected override async Task OnInitializedAsync()
        {
            AuthenticationState authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            if (authenticationState.User.Identity is { IsAuthenticated: true })
            {
                user = await UserManager.GetUserAsync(authenticationState.User);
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

            int financialYearEndYear = FinancialYear.EndYear(DateTime.Today);
            wfhSummary = await LoadWfhSummaryAsync(user, financialYearEndYear);

            await LoadPriceChartAsync();
        }

        /// <summary>
        /// Mirrors Shares_Portfolio via PortfolioCalculator so the dashboard and the portfolio page
        /// always report the same market value and realized P&amp;L.
        /// </summary>
        private void BuildPortfolioSnapshot(List<EventBuy> buyEvents, Dictionary<string, SharePrice> pricesBySymbol)
        {
            List<HoldingSummary> holdings = PortfolioCalculator.BuildHoldings(buyEvents);
            bool hasMarketValue = PortfolioCalculator.HasCompleteMarketPrices(holdings, pricesBySymbol);
            decimal marketValue = holdings.Sum(holding => PortfolioCalculator.GetMarketValue(holding, pricesBySymbol) ?? 0);
            realizedProfitLoss = holdings.Sum(holding => holding.RealizedProfitLoss);
            holdingsMarketValue = holdings.Count > 0 && hasMarketValue ? marketValue : null;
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
                FinancialYear.Label(financialYearEndYear),
                days.Count,
                recordedHours,
                recurringDays,
                recurringHours);
        }

        private static string PriceUpdatedText(SharePrice price)
        {
            return $"Fetched {price.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm 'UTC'")} from {price.Provider}.";
        }

        private static string PriceChangeCssClass(SharePrice price)
        {
            if (price.DayChange is not decimal dayChange)
            {
                return "text-secondary";
            }

            return dayChange switch
            {
                > 0m => "text-success",
                < 0m => "text-danger",
                _ => "text-secondary",
            };
        }

        private static string PriceChangeText(SharePrice price)
        {
            List<string> parts = [];

            if (price.DayChange is decimal dayChange)
            {
                string arrow = dayChange > 0m ? "▲ " : dayChange < 0m ? "▼ " : string.Empty;
                parts.Add($"{arrow}{dayChange.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}");
            }

            if (price.DayChangePercent is decimal dayChangePercent)
            {
                string percentText = dayChangePercent.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
                if (parts.Count == 0)
                {
                    parts.Add($"{percentText}%");
                }
                else
                {
                    parts.Add($"({percentText}%)");
                }
            }

            return parts.Count == 0 ? "—" : string.Join(" ", parts);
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

        private string ChartRangeButtonCssClass(int? days) =>
            chartRangeDays == days ? "active" : string.Empty;

        private void SetChartRange(int? days)
        {
            chartRangeDays = days;
            RebuildPriceChart();
        }

        private void ToggleChartSymbol(string symbol)
        {
            if (!chartHiddenSymbols.Add(symbol))
            {
                chartHiddenSymbols.Remove(symbol);
            }

            RebuildPriceChart();
        }

        /// <summary>
        /// Builds the Home price-movement chart data from SharePriceHistory. Every series is
        /// indexed so 100 = its first recorded price, which makes absolute prices comparable
        /// on one axis (e.g. a $6.99 stock vs. a 9,078 index). XJO is drawn as the benchmark.
        /// </summary>
        private async Task LoadPriceChartAsync()
        {
            priceHistoryRows = await DbContext.SharePriceHistory
                .AsNoTracking()
                .ToListAsync();

            priceChartHasData = priceHistoryRows.Count > 0;
            priceChartSymbols = priceHistoryRows
                .Select(row => row.Symbol)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(symbol => symbol, StringComparer.OrdinalIgnoreCase)
                .ToList();

            RebuildPriceChart();
        }

        /// <summary>
        /// (Re)builds the price-movement chart from the in-memory history using the current
        /// range and symbol filters. Colours are assigned from the FULL ordered symbol list,
        /// so hiding a symbol or narrowing the range never reshuffles the palette.
        /// </summary>
        private void RebuildPriceChart()
        {
            priceChartLegend = [];
            priceChartMarkup = new MarkupString(string.Empty);
            priceChartHasVisibleSeries = false;

            if (priceHistoryRows.Count == 0)
            {
                return;
            }

            Dictionary<string, string> colorBySymbol = new(StringComparer.OrdinalIgnoreCase);
            int colorIndex = 0;
            foreach (string symbol in priceChartSymbols)
            {
                bool isBenchmark = string.Equals(symbol, BenchmarkSymbol, StringComparison.OrdinalIgnoreCase);
                if (isBenchmark)
                {
                    colorBySymbol[symbol] = BenchmarkColor;
                }
                else
                {
                    colorBySymbol[symbol] = PriceChartColors[colorIndex % PriceChartColors.Length];
                    colorIndex++;
                }
            }

            List<SharePriceHistory> rows = priceHistoryRows.ToList();

            if (chartRangeDays is int rangeDays)
            {
                DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-rangeDays);
                rows = rows
                    .Where(row => (row.QuoteTimeUtc ?? row.RecordedAtUtc) >= cutoff)
                    .ToList();
            }

            if (chartHiddenSymbols.Count > 0)
            {
                rows = rows
                    .Where(row => !chartHiddenSymbols.Contains(row.Symbol))
                    .ToList();
            }

            if (rows.Count == 0)
            {
                return;
            }

            List<PriceChartSeries> series = [];
            foreach (IGrouping<string, SharePriceHistory> symbolGroup in rows
                .GroupBy(row => row.Symbol, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                bool isBenchmark = string.Equals(symbolGroup.Key, BenchmarkSymbol, StringComparison.OrdinalIgnoreCase);

                List<SharePriceHistory> orderedRows = symbolGroup
                    .OrderBy(row => row.QuoteTimeUtc ?? row.RecordedAtUtc)
                    .ThenBy(row => row.RecordedAtUtc)
                    .ToList();

                decimal firstPrice = orderedRows[0].Price;
                if (firstPrice <= 0m)
                {
                    continue;
                }

                List<PriceChartPoint> points = orderedRows
                    .Select(row => new PriceChartPoint(
                        row.QuoteTimeUtc ?? row.RecordedAtUtc,
                        row.Price,
                        PriceChartMath.IndexTo100(row.Price, firstPrice)))
                    .ToList();

                series.Add(new PriceChartSeries(symbolGroup.Key, colorBySymbol[symbolGroup.Key], isBenchmark, points));
            }

            if (series.Count == 0)
            {
                return;
            }

            List<PriceChartLegendItem> legend = [];
            foreach (PriceChartSeries chartSeries in series)
            {
                PriceChartPoint latest = chartSeries.Points[^1];
                decimal changeFromStart = latest.Index - 100m;
                string changeText = changeFromStart.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
                string symbolLabel = chartSeries.IsBenchmark
                    ? $"{chartSeries.Symbol} (benchmark)"
                    : chartSeries.Symbol;
                string latestText = latest.Index.ToString("0.0", CultureInfo.InvariantCulture);
                legend.Add(new PriceChartLegendItem(
                    chartSeries.Symbol,
                    chartSeries.Color,
                    chartSeries.IsBenchmark,
                    $"{symbolLabel} — {latestText} ({changeText}%)"));
            }

            priceChartHasVisibleSeries = true;
            priceChartLegend = legend;
            priceChartMarkup = BuildPriceChartSvg(series);
        }

        private static MarkupString BuildPriceChartSvg(List<PriceChartSeries> series)
        {
            const double ViewWidth = 640;
            const double ViewHeight = 240;
            const double Left = 46;
            const double Right = 632;
            const double Top = 14;
            const double Bottom = 196;
            const double PlotWidth = Right - Left;
            const double PlotHeight = Bottom - Top;

            List<double> indexValues = series
                .SelectMany(chartSeries => chartSeries.Points)
                .Select(point => (double)point.Index)
                .ToList();

            var (axisMin, axisMax, axisStep) = PriceChartMath.NiceAxis(indexValues.Min(), indexValues.Max(), 4);

            static string FormatNumber(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

            double PlotY(double value) => Bottom - (value - axisMin) / (axisMax - axisMin) * PlotHeight;

            DateTimeOffset timeMin = series
                .SelectMany(chartSeries => chartSeries.Points)
                .Select(point => point.Time)
                .Min();
            DateTimeOffset timeMax = series
                .SelectMany(chartSeries => chartSeries.Points)
                .Select(point => point.Time)
                .Max();

            double totalDays = (timeMax - timeMin).TotalDays;
            if (totalDays <= 0)
            {
                timeMin = timeMin.AddHours(-6);
                timeMax = timeMax.AddHours(6);
                totalDays = 0.5;
            }
            else
            {
                double paddingDays = totalDays * 0.05;
                timeMin = timeMin.AddHours(-paddingDays * 24);
                timeMax = timeMax.AddHours(paddingDays * 24);
                totalDays = (timeMax - timeMin).TotalDays;
            }

            double PlotX(DateTimeOffset time) => Left + (time - timeMin).TotalDays / totalDays * PlotWidth;

            bool showTimeOnAxis = totalDays < 3;

            StringBuilder svg = new();
            svg.Append(
                $"<svg class=\"price-movement-chart\" viewBox=\"0 0 {FormatNumber(ViewWidth)} {FormatNumber(ViewHeight)}\" " +
                $"role=\"img\" aria-label=\"Share price movement. Each ticker is indexed to 100 at its first recorded price; XJO is the dashed benchmark.\">");

            // Horizontal gridlines and y-axis value labels.
            for (double tick = axisMin; tick <= axisMax + 1e-6; tick += axisStep)
            {
                double y = PlotY(tick);
                svg.Append(
                    $"<line x1=\"{FormatNumber(Left)}\" y1=\"{FormatNumber(y)}\" x2=\"{FormatNumber(Right)}\" y2=\"{FormatNumber(y)}\" " +
                    $"stroke=\"currentColor\" stroke-opacity=\"0.18\" stroke-width=\"1\" />");
                svg.Append(
                    $"<text x=\"{FormatNumber(Left - 6)}\" y=\"{FormatNumber(y + 4)}\" text-anchor=\"end\" font-size=\"11\" " +
                    $"fill=\"currentColor\" fill-opacity=\"0.75\">{FormatNumber(tick)}</text>");
            }

            // Faint reference line at the 100 anchor (start of each series), when in range.
            if (axisMin <= 100 && 100 <= axisMax)
            {
                double y = PlotY(100);
                svg.Append(
                    $"<line x1=\"{FormatNumber(Left)}\" y1=\"{FormatNumber(y)}\" x2=\"{FormatNumber(Right)}\" y2=\"{FormatNumber(y)}\" " +
                    $"stroke=\"currentColor\" stroke-opacity=\"0.4\" stroke-width=\"1\" stroke-dasharray=\"2 3\" />");
            }

            // One line (or a marker when there is a single point) per series.
            foreach (PriceChartSeries chartSeries in series)
            {
                string strokeDash = chartSeries.IsBenchmark ? " stroke-dasharray=\"6 4\"" : string.Empty;

                if (chartSeries.Points.Count >= 2)
                {
                    string pointList = string.Join(" ", chartSeries.Points.Select(point =>
                        $"{FormatNumber(PlotX(point.Time))},{FormatNumber(PlotY((double)point.Index))}"));
                    string tooltip = $"{chartSeries.Symbol}: {chartSeries.Points.Count} points, latest {chartSeries.Points[^1].Index.ToString("0.0", CultureInfo.InvariantCulture)}";
                    svg.Append(
                        $"<polyline points=\"{pointList}\" fill=\"none\" stroke=\"{chartSeries.Color}\" stroke-width=\"2\"{strokeDash}>" +
                        $"<title>{tooltip}</title></polyline>");
                }
                else
                {
                    PriceChartPoint onlyPoint = chartSeries.Points[0];
                    string tooltip = $"{chartSeries.Symbol}: {onlyPoint.Price.ToString("C2", CultureInfo.CurrentCulture)} on {onlyPoint.Time.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}";
                    svg.Append(
                        $"<circle cx=\"{FormatNumber(PlotX(onlyPoint.Time))}\" cy=\"{FormatNumber(PlotY((double)onlyPoint.Index))}\" r=\"4\" fill=\"{chartSeries.Color}\">" +
                        $"<title>{tooltip}</title></circle>");
                }
            }

            // X axis baseline, tick marks and date labels.
            svg.Append(
                $"<line x1=\"{FormatNumber(Left)}\" y1=\"{FormatNumber(Bottom)}\" x2=\"{FormatNumber(Right)}\" y2=\"{FormatNumber(Bottom)}\" " +
                $"stroke=\"currentColor\" stroke-opacity=\"0.5\" stroke-width=\"1\" />");

            const int xAxisTickCount = 4;
            for (int i = 0; i < xAxisTickCount; i++)
            {
                double fraction = (double)i / (xAxisTickCount - 1);
                DateTimeOffset tickTime = timeMin.AddHours(fraction * totalDays * 24);
                double x = PlotX(tickTime);
                string label = showTimeOnAxis
                    ? tickTime.ToString("d MMM HH:mm", CultureInfo.CurrentCulture)
                    : tickTime.ToString("d MMM", CultureInfo.CurrentCulture);
                svg.Append(
                    $"<line x1=\"{FormatNumber(x)}\" y1=\"{FormatNumber(Bottom)}\" x2=\"{FormatNumber(x)}\" y2=\"{FormatNumber(Bottom + 5)}\" " +
                    $"stroke=\"currentColor\" stroke-opacity=\"0.5\" stroke-width=\"1\" />");
                svg.Append(
                    $"<text x=\"{FormatNumber(x)}\" y=\"{FormatNumber(Bottom + 20)}\" text-anchor=\"middle\" font-size=\"11\" " +
                    $"fill=\"currentColor\" fill-opacity=\"0.75\">{label}</text>");
            }

            // Y axis spine.
            svg.Append(
                $"<line x1=\"{FormatNumber(Left)}\" y1=\"{FormatNumber(Top)}\" x2=\"{FormatNumber(Left)}\" y2=\"{FormatNumber(Bottom)}\" " +
                $"stroke=\"currentColor\" stroke-opacity=\"0.5\" stroke-width=\"1\" />");

            svg.Append("</svg>");
            return new MarkupString(svg.ToString());
        }

        private sealed record PriceChartPoint(DateTimeOffset Time, decimal Price, decimal Index);

        private sealed record PriceChartSeries(string Symbol, string Color, bool IsBenchmark, IReadOnlyList<PriceChartPoint> Points);

        private sealed record PriceChartLegendItem(string Symbol, string Color, bool IsBenchmark, string LegendText);
    }
}
