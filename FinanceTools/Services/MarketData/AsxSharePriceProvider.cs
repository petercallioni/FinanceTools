using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FinanceTools.Services.MarketData
{
    /// <summary>
    /// Supplies share quotes from the ASX market-data API that backs www.asx.com.au
    /// (asx.api.cmfyapp.com). Quotes are in AUD and delayed, matching what the public
    /// website shows. Equities, ETFs and market indices (e.g. XJO, the S&amp;P/ASX 200
    /// benchmark) are all supported. Unknown symbols come back as HTTP 400 with an
    /// error body, which is surfaced as an exception so the updater retains the last
    /// saved quote.
    /// </summary>
    public sealed class AsxSharePriceProvider : ISharePriceProvider
    {
        public const string ClientName = "asx";
        public const string BaseUrl = "https://asx.api.cmfyapp.com/asx-research/1.0/";

        private const int MaximumAttempts = 2;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(1500);

        public string Name => "ASX";

        private readonly HttpClient _client;

        public AsxSharePriceProvider(IHttpClientFactory httpClientFactory)
        {
            _client = httpClientFactory.CreateClient(ClientName);
        }

        /// <summary>
        /// Configures the named HttpClient used by this provider. Shared with the DI
        /// registration so endpoint, timeout and headers are defined in one place.
        /// </summary>
        public static void ConfigureClient(HttpClient client)
        {
            client.BaseAddress = new Uri(BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("FinanceTools/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        public async Task<SharePriceQuote> GetQuoteAsync(string symbol, CancellationToken cancellationToken)
        {
            string asxCode = NormalizeSymbol(symbol);
            string json = await GetQuoteJsonAsync(asxCode, cancellationToken);
            return ParseQuote(asxCode, json);
        }

        private static string NormalizeSymbol(string symbol)
        {
            string normalized = (symbol ?? string.Empty).Trim();
            if (normalized.StartsWith("ASX:", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[4..].Trim();
            }

            if (normalized.Length is 0 or > 10 || !normalized.All(character => char.IsAsciiLetterOrDigit(character)))
            {
                throw new ArgumentException($"'{symbol}' is not a valid ASX ticker symbol.", nameof(symbol));
            }

            return normalized.ToUpperInvariant();
        }

        private async Task<string> GetQuoteJsonAsync(string asxCode, CancellationToken cancellationToken)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using HttpResponseMessage response = await _client.GetAsync($"quote/{asxCode}", cancellationToken);
                    string body = await response.Content.ReadAsStringAsync(cancellationToken);

                    if (response.IsSuccessStatusCode)
                    {
                        return body;
                    }

                    throw new InvalidOperationException(DescribeApiError(asxCode, response.StatusCode, body));
                }
                catch (Exception exception) when (
                    attempt < MaximumAttempts
                    && IsTransientRequestFailure(exception, cancellationToken))
                {
                    await Task.Delay(RetryDelay, cancellationToken);
                }
            }
        }

        private static bool IsTransientRequestFailure(Exception exception, CancellationToken cancellationToken) =>
            !cancellationToken.IsCancellationRequested
            && (exception is HttpRequestException or OperationCanceledException);

        private static string DescribeApiError(string asxCode, HttpStatusCode statusCode, string responseBody)
        {
            // The API reports unknown or invalid symbols as HTTP 400 with a message body.
            try
            {
                using JsonDocument document = JsonDocument.Parse(responseBody);
                if (document.RootElement.TryGetProperty("error", out JsonElement error)
                    && error.TryGetProperty("message", out JsonElement message)
                    && message.ValueKind == JsonValueKind.String)
                {
                    return $"The ASX market data API rejected {asxCode} (HTTP {(int)statusCode}): {message.GetString()}.";
                }
            }
            catch (JsonException)
            {
                // Fall through to the generic message below.
            }

            return $"The ASX market data API returned HTTP {(int)statusCode} for {asxCode}.";
        }

        private static SharePriceQuote ParseQuote(string asxCode, string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.TryGetProperty("error", out JsonElement error))
            {
                throw new InvalidOperationException(DescribeApiError(asxCode, HttpStatusCode.BadRequest, json));
            }

            if (!root.TryGetProperty("data", out JsonElement data))
            {
                throw new InvalidOperationException($"The ASX market data API returned no quote data for {asxCode}.");
            }

            decimal price = 0m;
            if (TryReadPrice(data, "priceLast", out decimal lastPrice) && lastPrice > 0m)
            {
                price = lastPrice;
            }
            else if (TryReadPrice(data, "priceClose", out decimal closePrice) && closePrice > 0m)
            {
                price = closePrice;
            }

            if (price <= 0m)
            {
                throw new InvalidOperationException($"The ASX market data API returned no usable price for {asxCode}.");
            }

            // The API computes prices as doubles and can return float noise
            // (e.g. 7.015000000000001); ASX quotes carry at most 4 decimals.
            price = Math.Round(price, 4, MidpointRounding.AwayFromZero);

            // The exchange also reports the session's price change; treat it as
            // optional (some quotes — e.g. before the market opens — omit it).
            decimal? dayChange = null;
            if (TryReadPrice(data, "priceChange", out decimal rawDayChange))
            {
                dayChange = Math.Round(rawDayChange, 4, MidpointRounding.AwayFromZero);
            }

            decimal? dayChangePercent = null;
            if (TryReadPrice(data, "priceChangePercent", out decimal rawDayChangePercent))
            {
                dayChangePercent = Math.Round(rawDayChangePercent, 2, MidpointRounding.AwayFromZero);
            }

            DateTimeOffset? quoteTimeUtc = null;
            if (data.TryGetProperty("dateAsOf", out JsonElement dateAsOf)
                && dateAsOf.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(
                    dateAsOf.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset parsedQuoteTime))
            {
                quoteTimeUtc = parsedQuoteTime;
            }

            return new SharePriceQuote(price, "AUD", quoteTimeUtc, dayChange, dayChangePercent);
        }

        private static bool TryReadPrice(JsonElement data, string propertyName, out decimal price)
        {
            price = 0m;
            if (!data.TryGetProperty(propertyName, out JsonElement value))
            {
                return false;
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                return value.TryGetDecimal(out price);
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                return decimal.TryParse(value.GetString(), CultureInfo.InvariantCulture, out price);
            }

            return false;
        }
    }
}
