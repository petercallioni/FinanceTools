namespace FinanceTools.Data
{
    public class SharePriceHistory
    {
        public int Id { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public string Currency { get; set; } = string.Empty;
        public string Provider { get; set; } = string.Empty;
        public DateTimeOffset? QuoteTimeUtc { get; set; }
        public DateTimeOffset RecordedAtUtc { get; set; }
    }
}