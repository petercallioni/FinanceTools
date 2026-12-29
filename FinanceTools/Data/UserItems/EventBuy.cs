namespace FinanceTools.Data.UserItems
{
    public class EventBuy
    {
        // Navigation
        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = default!;
        public int BrokerId { get; set; }
        public Broker Broker { get; set; } = default!;

        public ICollection<EventSellAllocation> SellAllocations { get; set; } = new List<EventSellAllocation>();


        // Properties
        public int Id { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }

        public decimal TotalCost { get; set; }
        public decimal BrokerageFee { get; set; } = 0;
        public DateTime ContractDate { get; set; }
        public decimal? TransitionValuePerUnit { get; set; }

        public decimal AveragePurchasePrice => Quantity != 0 ? TotalCost / Quantity : 0;
        public decimal AverageCostPerUnitExBrokerage => Quantity != 0 ? (TotalCost - BrokerageFee) / Quantity : 0;
    }
}
