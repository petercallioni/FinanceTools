namespace FinanceTools.Services.MarketData
{
    /// <summary>
    /// Supplies quotes from a source that permits automated retrieval and storage.
    /// Register exactly one implementation for the background updater.
    /// </summary>
    public interface ISharePriceProvider
    {
        string Name { get; }

        /// <summary>
        /// Gets the latest quote for an application ticker symbol.
        /// Return a quote timestamp in UTC when the source provides one.
        /// </summary>
        Task<SharePriceQuote> GetQuoteAsync(string symbol, CancellationToken cancellationToken);
    }

    public sealed record SharePriceQuote(
        decimal Price,
        string Currency,
        DateTimeOffset? QuoteTimeUtc);
}
