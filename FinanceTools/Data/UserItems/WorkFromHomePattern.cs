namespace FinanceTools.Data.UserItems
{
    public class WorkFromHomePattern
    {
        // Navigation
        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = default!;

        // Properties
        public int Id { get; set; }
        public DayOfWeek DayOfWeek { get; set; }
        public decimal Hours { get; set; }
    }
}