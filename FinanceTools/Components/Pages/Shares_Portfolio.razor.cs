using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;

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

        [Inject]
        private IJSRuntime JSRuntime { get; set; } = default!;

        private List<EventSell> events = [];
        private string? saveMessage;
        private string tickerFilter = string.Empty;
        private int? selectedFinancialYearEndYear;
        private int currentPage;

        private IEnumerable<int> FinancialYearEndYears => events
            .Select(buyEvent => GetFinancialYearEndYear(buyEvent.ContractDate))
            .Distinct()
            .OrderByDescending(year => year);

        private IEnumerable<EventSell> FilteredEvents => events
            .Where(sellEvent => string.IsNullOrWhiteSpace(tickerFilter)
                || sellEvent.Symbol.Contains(
                        tickerFilter.Trim(),
                        StringComparison.OrdinalIgnoreCase))
            .Where(sellEvent => selectedFinancialYearEndYear is null
                || GetFinancialYearEndYear(sellEvent.ContractDate) == selectedFinancialYearEndYear);

        private int FilteredEventCount => FilteredEvents.Count();

        private IEnumerable<EventSell> CurrentPageEvents => FilteredEvents
            .Skip(currentPage * PageSize)
            .Take(PageSize);

        protected override async Task OnInitializedAsync()
        {
            await LoadSellEventsAsync();
        }

        private async Task LoadSellEventsAsync()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            events = await DbContext.SellEvents
                .AsNoTracking()
                .Include(sellEvent => sellEvent.SellAllocations)
                    .ThenInclude(allocation => allocation.EventBuy)
                .Include(sellEvent => sellEvent.Broker)
                .Where(sellEvent => sellEvent.UserId == user.Id)
                .OrderBy(sellEvent => sellEvent.ContractDate)
                .ToListAsync();
            currentPage = 0;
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

        private static int GetFinancialYearEndYear(DateTime date)
        {
            return date.Month >= 7 ? date.Year + 1 : date.Year;
        }

        private async Task<ApplicationUser> GetCurrentUserAsync()
        {
            AuthenticationState authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            return await UserManager.GetUserAsync(authenticationState.User)
                ?? throw new InvalidOperationException("The authenticated user could not be loaded.");
        }
    }
}