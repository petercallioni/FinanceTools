namespace FinanceTools.Data.UserItems
{
    public class WorkFromHomeExclusion
    {
        // Navigation
        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = default!;

        // Properties
        public int Id { get; set; }
        public DateTime Date { get; set; }
    }
}
