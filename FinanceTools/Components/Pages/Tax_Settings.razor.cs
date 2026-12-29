using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FinanceTools.Components.Pages
{
    public partial class Tax_Settings
    {
        private static readonly DateTime CgtReformStartDate = new(2027, 7, 1);

        [Inject]
        private ApplicationDbContext DbContext { get; set; } = default!;

        [Inject]
        private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

        [Inject]
        private UserManager<ApplicationUser> UserManager { get; set; } = default!;

        private TaxSettingsInput Input { get; set; } = new();
        private List<CpiYearInput> CpiYears { get; set; } = [];
        private List<TransitionLotInput> TransitionLots { get; set; } = [];
        private string? ErrorMessage { get; set; }
        private string? SaveMessage { get; set; }

        protected override async Task OnInitializedAsync()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            UserTaxSettings? settings = await DbContext.UserTaxSettings
                .AsNoTracking()
                .Include(existingSettings => existingSettings.CpiFinancialYears)
                .SingleOrDefaultAsync(existingSettings => existingSettings.UserId == user.Id);

            if (settings is not null)
            {
                Input.IncomeTaxBracket = settings.IncomeTaxBracket;
                CpiYears = settings.CpiFinancialYears
                    .OrderBy(cpiYear => cpiYear.FinancialYearEndYear)
                    .Select(cpiYear => new CpiYearInput
                    {
                        FinancialYearEndYear = cpiYear.FinancialYearEndYear,
                        SeptemberQuarterIndex = cpiYear.SeptemberQuarterIndex,
                        DecemberQuarterIndex = cpiYear.DecemberQuarterIndex,
                        MarchQuarterIndex = cpiYear.MarchQuarterIndex,
                        JuneQuarterIndex = cpiYear.JuneQuarterIndex
                    })
                    .ToList();
            }

            if (CpiYears.Count == 0)
            {
                int firstFinancialYearEnd = GetFinancialYearEndYear(DateTime.Today) + 1;
                CpiYears = Enumerable.Range(firstFinancialYearEnd, 5)
                    .Select(year => new CpiYearInput { FinancialYearEndYear = year })
                    .ToList();
            }

            List<EventBuy> preReformBuys = await DbContext.BuyEvents
                .AsNoTracking()
                .Include(buyEvent => buyEvent.SellAllocations)
                    .ThenInclude(allocation => allocation.EventSell)
                .Where(buyEvent => buyEvent.UserId == user.Id
                    && buyEvent.ContractDate < CgtReformStartDate)
                .OrderBy(buyEvent => buyEvent.ContractDate)
                .ToListAsync();

            TransitionLots = preReformBuys
                .Select(buyEvent => new TransitionLotInput
                {
                    BuyEventId = buyEvent.Id,
                    Symbol = buyEvent.Symbol,
                    BuyDate = buyEvent.ContractDate,
                    QuantityAtTransition = buyEvent.Quantity - buyEvent.SellAllocations
                        .Where(allocation => allocation.EventSell.ContractDate < CgtReformStartDate)
                        .Sum(allocation => allocation.Quantity),
                    ValuePerUnit = buyEvent.TransitionValuePerUnit
                })
                .Where(lot => lot.QuantityAtTransition > 0)
                .ToList();
        }

        private void AddCpiYear()
        {
            int nextYear = Math.Max(
                GetFinancialYearEndYear(DateTime.Today) + 1,
                CpiYears.Count == 0 ? 0 : CpiYears.Max(year => year.FinancialYearEndYear) + 1);
            CpiYears.Add(new CpiYearInput { FinancialYearEndYear = nextYear });
        }

        private async Task SaveAsync(EditContext editContext)
        {
            ErrorMessage = null;
            SaveMessage = null;

            if (editContext.GetValidationMessages().Any())
            {
                ErrorMessage = "Correct the invalid values before saving.";
                return;
            }

            if (!Enum.IsDefined(Input.IncomeTaxBracket))
            {
                ErrorMessage = "Select a valid income tax bracket.";
                return;
            }

            if (CpiYears.Any(year => year.FinancialYearEndYear < 1985
                    || year.FinancialYearEndYear > 2200)
                || CpiYears.Select(year => year.FinancialYearEndYear).Distinct().Count() != CpiYears.Count)
            {
                ErrorMessage = "Financial years must be unique and between 1985 and 2200.";
                return;
            }

            if (CpiYears.Any(year => new[]
                {
                    year.SeptemberQuarterIndex,
                    year.DecemberQuarterIndex,
                    year.MarchQuarterIndex,
                    year.JuneQuarterIndex
                }.Any(value => value is <= 0 or > 10000))
                || TransitionLots.Any(lot => lot.ValuePerUnit is < 0 or > 1000000000))
            {
                ErrorMessage = "CPI indices must be greater than zero, and transition values cannot be negative.";
                return;
            }

            ApplicationUser user = await GetCurrentUserAsync();
            UserTaxSettings? settings = await DbContext.UserTaxSettings
                .SingleOrDefaultAsync(existingSettings => existingSettings.UserId == user.Id);
            if (settings is null)
            {
                settings = new UserTaxSettings { UserId = user.Id };
                DbContext.UserTaxSettings.Add(settings);
            }

            settings.IncomeTaxBracket = Input.IncomeTaxBracket;

            List<CpiFinancialYear> existingCpiYears = await DbContext.CpiFinancialYears
                .Where(cpiYear => cpiYear.UserId == user.Id)
                .ToListAsync();
            Dictionary<int, CpiFinancialYear> existingByYear = existingCpiYears
                .ToDictionary(cpiYear => cpiYear.FinancialYearEndYear);
            HashSet<int> yearsWithValues = [];
            foreach (CpiYearInput year in CpiYears.Where(HasCpiValue))
            {
                yearsWithValues.Add(year.FinancialYearEndYear);
                if (!existingByYear.TryGetValue(year.FinancialYearEndYear, out CpiFinancialYear? cpiYear))
                {
                    cpiYear = new CpiFinancialYear
                    {
                        UserId = user.Id,
                        FinancialYearEndYear = year.FinancialYearEndYear
                    };
                    DbContext.CpiFinancialYears.Add(cpiYear);
                }

                cpiYear.SeptemberQuarterIndex = year.SeptemberQuarterIndex;
                cpiYear.DecemberQuarterIndex = year.DecemberQuarterIndex;
                cpiYear.MarchQuarterIndex = year.MarchQuarterIndex;
                cpiYear.JuneQuarterIndex = year.JuneQuarterIndex;
            }

            foreach (CpiFinancialYear cpiYear in existingCpiYears
                .Where(cpiYear => !yearsWithValues.Contains(cpiYear.FinancialYearEndYear)))
            {
                DbContext.CpiFinancialYears.Remove(cpiYear);
            }

            int[] transitionBuyIds = TransitionLots.Select(lot => lot.BuyEventId).ToArray();
            List<EventBuy> buyEvents = await DbContext.BuyEvents
                .Where(buyEvent => buyEvent.UserId == user.Id && transitionBuyIds.Contains(buyEvent.Id))
                .ToListAsync();
            if (buyEvents.Count != transitionBuyIds.Length)
            {
                throw new InvalidOperationException("One or more buy events for transition valuation could not be found.");
            }

            Dictionary<int, decimal?> transitionValues = TransitionLots
                .ToDictionary(lot => lot.BuyEventId, lot => lot.ValuePerUnit);
            foreach (EventBuy buyEvent in buyEvents)
            {
                buyEvent.TransitionValuePerUnit = transitionValues[buyEvent.Id];
            }

            await DbContext.SaveChangesAsync();
            SaveMessage = "Tax settings saved.";
        }

        private static bool HasCpiValue(CpiYearInput year) =>
            year.SeptemberQuarterIndex.HasValue
            || year.DecemberQuarterIndex.HasValue
            || year.MarchQuarterIndex.HasValue
            || year.JuneQuarterIndex.HasValue;

        private static int GetFinancialYearEndYear(DateTime date) =>
            date.Month >= 7 ? date.Year + 1 : date.Year;

        private async Task<ApplicationUser> GetCurrentUserAsync()
        {
            AuthenticationState authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            return await UserManager.GetUserAsync(authenticationState.User)
                ?? throw new InvalidOperationException("The authenticated user could not be loaded.");
        }

        private sealed class TaxSettingsInput
        {
            public AustralianIncomeTaxBracket IncomeTaxBracket { get; set; } =
                AustralianIncomeTaxBracket.From135001To190000;
        }

        private sealed class CpiYearInput
        {
            public int FinancialYearEndYear { get; set; }
            public decimal? SeptemberQuarterIndex { get; set; }
            public decimal? DecemberQuarterIndex { get; set; }
            public decimal? MarchQuarterIndex { get; set; }
            public decimal? JuneQuarterIndex { get; set; }
        }

        private sealed class TransitionLotInput
        {
            public int BuyEventId { get; set; }
            public string Symbol { get; set; } = string.Empty;
            public DateTime BuyDate { get; set; }
            public decimal QuantityAtTransition { get; set; }
            public decimal? ValuePerUnit { get; set; }
        }
    }
}
