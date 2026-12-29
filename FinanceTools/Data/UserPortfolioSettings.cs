namespace FinanceTools.Data
{
    public class UserPortfolioSettings
    {
        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = default!;
        public decimal CashHoldingAmount { get; set; }
    }
}
