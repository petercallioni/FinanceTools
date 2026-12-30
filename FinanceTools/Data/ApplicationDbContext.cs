using FinanceTools.Data.UserItems;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace FinanceTools.Data
{
    public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
    {
        public DbSet<EventBuy> BuyEvents => Set<EventBuy>();
        public DbSet<EventSell> SellEvents => Set<EventSell>();
        public DbSet<EventSellAllocation> EventSellAllocations => Set<EventSellAllocation>();
        public DbSet<Broker> Brokers => Set<Broker>();
        public DbSet<UserTaxSettings> UserTaxSettings => Set<UserTaxSettings>();
        public DbSet<CpiFinancialYear> CpiFinancialYears => Set<CpiFinancialYear>();
        public DbSet<UserPortfolioSettings> UserPortfolioSettings => Set<UserPortfolioSettings>();
        public DbSet<SharePrice> SharePrices => Set<SharePrice>();

        public DbSet<SharePriceHistory> SharePriceHistory => Set<SharePriceHistory>();

        public DbSet<WorkFromHomeDay> WorkFromHomeDays => Set<WorkFromHomeDay>();
        public DbSet<WorkFromHomePattern> WorkFromHomePatterns => Set<WorkFromHomePattern>();
        public DbSet<WorkFromHomeExclusion> WorkFromHomeExclusions => Set<WorkFromHomeExclusion>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Broker>()
                .HasIndex(broker => broker.Name)
                .IsUnique();

            modelBuilder.Entity<EventSellAllocation>()
                .HasKey(a => new { a.EventBuyId, a.EventSellId });

            modelBuilder.Entity<UserTaxSettings>()
                .HasKey(settings => settings.UserId);

            modelBuilder.Entity<UserTaxSettings>()
                .HasOne(settings => settings.User)
                .WithOne()
                .HasForeignKey<UserTaxSettings>(settings => settings.UserId);

            modelBuilder.Entity<UserPortfolioSettings>()
                .HasKey(settings => settings.UserId);

            modelBuilder.Entity<UserPortfolioSettings>()
                .HasOne(settings => settings.User)
                .WithOne()
                .HasForeignKey<UserPortfolioSettings>(settings => settings.UserId);

            modelBuilder.Entity<SharePrice>()
                .HasKey(sharePrice => sharePrice.Symbol);

            modelBuilder.Entity<SharePriceHistory>()
                .HasIndex(history => new { history.Symbol, history.RecordedAtUtc });

            modelBuilder.Entity<WorkFromHomeDay>()
                .HasIndex(day => new { day.UserId, day.Date })
                .IsUnique();

            modelBuilder.Entity<WorkFromHomePattern>()
                .HasIndex(pattern => new { pattern.UserId, pattern.DayOfWeek })
                .IsUnique();

            modelBuilder.Entity<WorkFromHomeExclusion>()
                .HasIndex(exclusion => new { exclusion.UserId, exclusion.Date })
                .IsUnique();

            modelBuilder.Entity<CpiFinancialYear>()
                .HasKey(cpiYear => new { cpiYear.UserId, cpiYear.FinancialYearEndYear });

            modelBuilder.Entity<CpiFinancialYear>()
                .HasOne(cpiYear => cpiYear.TaxSettings)
                .WithMany(settings => settings.CpiFinancialYears)
                .HasForeignKey(cpiYear => cpiYear.UserId);

            modelBuilder.Entity<EventBuy>()
                .HasOne(buyEvent => buyEvent.Broker)
                .WithMany(broker => broker.EventBuys)
                .HasForeignKey(buyEvent => buyEvent.BrokerId);

            modelBuilder.Entity<EventSell>()
                .HasOne(sellEvent => sellEvent.Broker)
                .WithMany(broker => broker.EventSells)
                .HasForeignKey(sellEvent => sellEvent.BrokerId);
        }
    }
}
