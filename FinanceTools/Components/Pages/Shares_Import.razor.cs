using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using FinanceTools.Services.Imports;
using FinanceTools.Static;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FinanceTools.Components.Pages
{
    public partial class Shares_Import
    {
        private const string ImportBrokerName = "CommSec";

        [Inject]
        private ApplicationDbContext DbContext { get; set; } = default!;

        [Inject]
        private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

        [Inject]
        private UserManager<ApplicationUser> UserManager { get; set; } = default!;

        private List<CommSecImportRow> rows = [];
        private string? parseMessage;
        private string? importMessage;
        private bool hasParseResult;

        private int ReadyCount => rows.Count(row => row.Status == ImportRowStatus.Ready);
        private int DuplicateCount => rows.Count(row => row.Status == ImportRowStatus.Duplicate);
        private int SkippedSellCount => rows.Count(row => row.Status == ImportRowStatus.SkippedSell);
        private int SkippedRowCount => rows.Count(row => row.Status == ImportRowStatus.SkippedRow);
        private int ErrorCount => rows.Count(row => row.Status == ImportRowStatus.Error);

        private async Task HandleUpload(InputFileChangeEventArgs e)
        {
            using Stream stream = e.File.OpenReadStream(5_000_000);
            using StreamReader reader = new(stream);
            string content = await reader.ReadToEndAsync();

            CommSecParseResult result = CommSecCsvParser.Parse(content);
            rows = result.Rows;
            hasParseResult = true;
            importMessage = null;
            parseMessage = result.Error;

            if (result.Error is null && rows.Count(row => row.Status == ImportRowStatus.Ready) > 0)
            {
                await MarkDatabaseDuplicatesAsync();
            }
        }

        /// <summary>
        /// Marks ready rows that already exist in this user's buy events (same
        /// symbol, contract date and quantity) as duplicates, so re-importing
        /// the same file is safe.
        /// </summary>
        private async Task MarkDatabaseDuplicatesAsync()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            List<(string Symbol, DateTime Date, decimal Quantity)> existingBuys = await DbContext.BuyEvents
                .AsNoTracking()
                .Where(buyEvent => buyEvent.UserId == user.Id)
                .Select(buyEvent => new ValueTuple<string, DateTime, decimal>(
                    buyEvent.Symbol.ToUpper(), buyEvent.ContractDate.Date, buyEvent.Quantity))
                .ToListAsync();
            HashSet<(string Symbol, DateTime Date, decimal Quantity)> seen = existingBuys.ToHashSet();

            for (int i = 0; i < rows.Count; i++)
            {
                CommSecImportRow row = rows[i];
                if (row.Status == ImportRowStatus.Ready
                    && seen.Contains((row.Symbol, row.ContractDate.Date, row.Quantity)))
                {
                    rows[i] = row with
                    {
                        Status = ImportRowStatus.Duplicate,
                        Message = "Already imported (matching symbol, date and quantity)."
                    };
                }
            }
        }

        private async Task ImportReadyRows()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            Broker? broker = await DbContext.Brokers
                .SingleOrDefaultAsync(existingBroker => existingBroker.Name == ImportBrokerName);
            if (broker is null)
            {
                broker = new Broker { Name = ImportBrokerName };
                DbContext.Brokers.Add(broker);
            }

            int importedCount = 0;
            foreach (CommSecImportRow row in rows.Where(row => row.Status == ImportRowStatus.Ready))
            {
                string companyName = string.IsNullOrWhiteSpace(row.CompanyName)
                    ? new TickerLookup().GetCompanyName(row.Symbol)
                    : row.CompanyName;

                DbContext.BuyEvents.Add(new EventBuy
                {
                    UserId = user.Id,
                    Broker = broker,
                    Symbol = row.Symbol,
                    CompanyName = companyName.Trim(),
                    Quantity = row.Quantity,
                    TotalCost = row.TotalCost,
                    BrokerageFee = row.Fee,
                    ContractDate = row.ContractDate
                });
                importedCount++;
            }

            await DbContext.SaveChangesAsync();
            importMessage = $"Imported {importedCount} buy {(importedCount == 1 ? "event" : "events")} as CommSec trades.";

            // Re-run the duplicate pass so the preview reflects what now exists.
            await MarkDatabaseDuplicatesAsync();
        }

        private async Task<ApplicationUser> GetCurrentUserAsync()
        {
            AuthenticationState authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            return await UserManager.GetUserAsync(authenticationState.User)
                ?? throw new InvalidOperationException("The authenticated user could not be loaded.");
        }
    }
}