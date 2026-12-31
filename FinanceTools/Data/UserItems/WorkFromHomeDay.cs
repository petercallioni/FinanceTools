namespace FinanceTools.Data.UserItems
{
    public class WorkFromHomeDay
    {
        // Navigation
        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = default!;

        // Properties
        public int Id { get; set; }
        public DateTime Date { get; set; }
        public decimal Hours { get; set; }
        public string? Note { get; set; }
    }
}