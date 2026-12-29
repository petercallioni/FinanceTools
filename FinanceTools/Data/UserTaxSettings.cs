namespace FinanceTools.Data
{
    public enum AustralianIncomeTaxBracket
    {
        Under18200,
        From18201To45000,
        From45001To135000,
        From135001To190000,
        Over190000
    }

    public static class AustralianIncomeTaxBrackets
    {
        public static string Label(this AustralianIncomeTaxBracket bracket) => bracket switch
        {
            AustralianIncomeTaxBracket.Under18200 => "$0–$18,200 (0%)",
            AustralianIncomeTaxBracket.From18201To45000 => "$18,201–$45,000 (15%)",
            AustralianIncomeTaxBracket.From45001To135000 => "$45,001–$135,000 (30%)",
            AustralianIncomeTaxBracket.From135001To190000 => "$135,001–$190,000 (37%)",
            AustralianIncomeTaxBracket.Over190000 => "Over $190,000 (45%)",
            _ => throw new ArgumentOutOfRangeException(nameof(bracket))
        };

        public static decimal MarginalRate(this AustralianIncomeTaxBracket bracket) => bracket switch
        {
            AustralianIncomeTaxBracket.Under18200 => 0m,
            AustralianIncomeTaxBracket.From18201To45000 => 0.15m,
            AustralianIncomeTaxBracket.From45001To135000 => 0.30m,
            AustralianIncomeTaxBracket.From135001To190000 => 0.37m,
            AustralianIncomeTaxBracket.Over190000 => 0.45m,
            _ => throw new ArgumentOutOfRangeException(nameof(bracket))
        };
    }

    public class UserTaxSettings
    {
        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = default!;
        public AustralianIncomeTaxBracket IncomeTaxBracket { get; set; } =
            AustralianIncomeTaxBracket.From135001To190000;
        public ICollection<CpiFinancialYear> CpiFinancialYears { get; set; } = new List<CpiFinancialYear>();
    }

    public class CpiFinancialYear
    {
        public string UserId { get; set; } = string.Empty;
        public UserTaxSettings TaxSettings { get; set; } = default!;
        public int FinancialYearEndYear { get; set; }
        public decimal? SeptemberQuarterIndex { get; set; }
        public decimal? DecemberQuarterIndex { get; set; }
        public decimal? MarchQuarterIndex { get; set; }
        public decimal? JuneQuarterIndex { get; set; }
    }
}
