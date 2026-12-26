using FinanceTools.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceTools.Migrations
{
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261025100000_RefactorEventTotals")]
    public partial class RefactorEventTotals : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "AveragePurchasePrice",
                table: "BuyEvents",
                newName: "TotalCost");

            migrationBuilder.Sql(
                "UPDATE BuyEvents SET TotalCost = (TotalCost * Quantity) + BrokerageFee;");

            migrationBuilder.RenameColumn(
                name: "AverageSalePrice",
                table: "SellEvents",
                newName: "TotalCapital");

            migrationBuilder.Sql(
                "UPDATE SellEvents SET TotalCapital = (TotalCapital * Quantity) + BrokerageFee;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE BuyEvents SET TotalCost = CASE WHEN Quantity = 0 THEN 0 ELSE (TotalCost - BrokerageFee) / Quantity END;");

            migrationBuilder.RenameColumn(
                name: "TotalCost",
                table: "BuyEvents",
                newName: "AveragePurchasePrice");

            migrationBuilder.Sql(
                "UPDATE SellEvents SET TotalCapital = CASE WHEN Quantity = 0 THEN 0 ELSE (TotalCapital - BrokerageFee) / Quantity END;");

            migrationBuilder.RenameColumn(
                name: "TotalCapital",
                table: "SellEvents",
                newName: "AverageSalePrice");
        }
    }
}
