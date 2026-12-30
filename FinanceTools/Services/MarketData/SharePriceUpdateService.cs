using FinanceTools.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceTools.Services.MarketData
{
    public sealed class SharePriceUpdateService(
        IServiceScopeFactory scopeFactory,
        ILogger<SharePriceUpdateService> logger) : BackgroundService
    {
        private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(12);
        private static readonly TimeSpan MaximumRequestJitter = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Symbols refreshed on every update cycle regardless of holdings, for
        /// market benchmarking. XJO is the S&amp;P/ASX 200 index.
        /// </summary>
        private static readonly string[] BenchmarkSymbols = ["XJO"];

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            DateTimeOffset nextUpdateAtUtc = DateTimeOffset.UtcNow;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await UpdatePricesAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "The scheduled share-price update cycle failed.");
                }

                nextUpdateAtUtc += UpdateInterval;
                TimeSpan delayUntilNextUpdate = nextUpdateAtUtc - DateTimeOffset.UtcNow;
                if (delayUntilNextUpdate <= TimeSpan.Zero)
                {
                    nextUpdateAtUtc = DateTimeOffset.UtcNow + UpdateInterval;
                    delayUntilNextUpdate = UpdateInterval;
                }

                try
                {
                    await Task.Delay(delayUntilNextUpdate, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        private async Task UpdatePricesAsync(CancellationToken cancellationToken)
        {
            string[] symbols = await GetSymbolsToFetchAsync(cancellationToken);
            if (symbols.Length == 0)
            {
                logger.LogInformation("Share-price update skipped because there are no symbols to price.");
                return;
            }

            using (IServiceScope providerCheckScope = scopeFactory.CreateScope())
            {
                int providerCount = providerCheckScope.ServiceProvider
                    .GetServices<ISharePriceProvider>()
                    .Count();
                if (providerCount != 1)
                {
                    logger.LogWarning(
                        "Share-price updates require exactly one ISharePriceProvider registration; found {ProviderCount}.",
                        providerCount);
                    return;
                }
            }

            foreach (string symbol in symbols)
            {
                int jitterMilliseconds = Random.Shared.Next(
                    (int)MaximumRequestJitter.TotalMilliseconds + 1);
                await Task.Delay(jitterMilliseconds, cancellationToken);
                string providerName = "the configured provider";

                try
                {
                    using IServiceScope providerScope = scopeFactory.CreateScope();
                    ISharePriceProvider provider = providerScope.ServiceProvider
                        .GetServices<ISharePriceProvider>()
                        .Single();
                    providerName = provider.Name;
                    if (string.IsNullOrWhiteSpace(provider.Name))
                    {
                        logger.LogError("The registered share-price provider has no name; skipping {Symbol}.", symbol);
                        continue;
                    }

                    SharePriceQuote quote = await provider.GetQuoteAsync(symbol, cancellationToken);
                    if (!IsValidQuote(quote))
                    {
                        logger.LogWarning(
                            "Share-price provider {Provider} returned an invalid quote for {Symbol}; the saved quote was left unchanged.",
                            provider.Name,
                            symbol);
                        continue;
                    }

                    using IServiceScope updateScope = scopeFactory.CreateScope();
                    ApplicationDbContext dbContext = updateScope.ServiceProvider
                        .GetRequiredService<ApplicationDbContext>();
                    SharePrice? savedPrice = await dbContext.SharePrices
                        .SingleOrDefaultAsync(price => price.Symbol == symbol, cancellationToken);

                    if (savedPrice is null)
                    {
                        savedPrice = new SharePrice { Symbol = symbol };
                        dbContext.SharePrices.Add(savedPrice);
                    }

                    savedPrice.Price = quote.Price;
                    savedPrice.Currency = quote.Currency.Trim().ToUpperInvariant();
                    savedPrice.Provider = provider.Name;
                    savedPrice.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    savedPrice.QuoteTimeUtc = quote.QuoteTimeUtc?.ToUniversalTime();
                    savedPrice.DayChange = quote.DayChange;
                    savedPrice.DayChangePercent = quote.DayChangePercent;

                    // Append the quote to the price-history table (plotted by the Home
                    // price-movement chart). SharePrices keeps only the latest quote per
                    // symbol; this table keeps the series. Both save atomically.
                    dbContext.SharePriceHistory.Add(new SharePriceHistory
                    {
                        Symbol = symbol,
                        Price = quote.Price,
                        Currency = quote.Currency.Trim().ToUpperInvariant(),
                        Provider = provider.Name,
                        QuoteTimeUtc = quote.QuoteTimeUtc?.ToUniversalTime(),
                        RecordedAtUtc = savedPrice.UpdatedAtUtc,
                    });

                    await dbContext.SaveChangesAsync(cancellationToken);

                    logger.LogInformation(
                        "Updated share price for {Symbol} from {Provider} at {UpdatedAtUtc}.",
                        symbol,
                        provider.Name,
                        savedPrice.UpdatedAtUtc);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(
                        exception,
                        "Failed to update share price for {Symbol} using {Provider}; the last saved quote was retained.",
                        symbol,
                        providerName);
                }
            }
        }

        private async Task<string[]> GetSymbolsToFetchAsync(CancellationToken cancellationToken)
        {
            string[] heldSymbols = await GetHeldSymbolsAsync(cancellationToken);
            if (heldSymbols.Length == 0)
            {
                logger.LogInformation("There are no current holdings; only benchmark symbols will be priced.");
            }

            return heldSymbols
                .Concat(BenchmarkSymbols)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(symbol => symbol, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private async Task<string[]> GetHeldSymbolsAsync(CancellationToken cancellationToken)
        {
            using IServiceScope scope = scopeFactory.CreateScope();
            ApplicationDbContext dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            var buyLots = await dbContext.BuyEvents
                .AsNoTracking()
                .Select(buyEvent => new
                {
                    buyEvent.Symbol,
                    buyEvent.Quantity,
                    SoldQuantity = buyEvent.SellAllocations.Sum(allocation => (decimal?)allocation.Quantity) ?? 0m
                })
                .ToListAsync(cancellationToken);

            return buyLots
                .Where(buy => buy.Quantity - buy.SoldQuantity > 0)
                .Select(buy => buy.Symbol.Trim().ToUpperInvariant())
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(symbol => symbol, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static bool IsValidQuote(SharePriceQuote quote) =>
            quote.Price > 0
            && quote.Currency is { Length: 3 }
            && quote.Currency.All(char.IsAsciiLetter);
    }
}
