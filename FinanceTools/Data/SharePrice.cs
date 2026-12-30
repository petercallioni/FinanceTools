namespace FinanceTools.Data
{
    public class SharePrice
    {
        public string Symbol { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public string Currency { get; set; } = string.Empty;
        public string Provider { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAtUtc { get; set; }
        public DateTimeOffset? QuoteTimeUtc { get; set; }
        public decimal? DayChange { get; set; }
        public decimal? DayChangePercent { get; set; }
    }
}
