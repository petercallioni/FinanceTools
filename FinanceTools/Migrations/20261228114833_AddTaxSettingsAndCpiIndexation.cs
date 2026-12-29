using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceTools.Migrations
{
    /// <inheritdoc />
    public partial class AddTaxSettingsAndCpiIndexation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "TransitionValuePerUnit",
                table: "BuyEvents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "UserTaxSettings",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    IncomeTaxBracket = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserTaxSettings", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_UserTaxSettings_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CpiFinancialYears",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    FinancialYearEndYear = table.Column<int>(type: "INTEGER", nullable: false),
                    SeptemberQuarterIndex = table.Column<decimal>(type: "TEXT", nullable: true),
                    DecemberQuarterIndex = table.Column<decimal>(type: "TEXT", nullable: true),
                    MarchQuarterIndex = table.Column<decimal>(type: "TEXT", nullable: true),
                    JuneQuarterIndex = table.Column<decimal>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CpiFinancialYears", x => new { x.UserId, x.FinancialYearEndYear });
                    table.ForeignKey(
                        name: "FK_CpiFinancialYears_UserTaxSettings_UserId",
                        column: x => x.UserId,
                        principalTable: "UserTaxSettings",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CpiFinancialYears");

            migrationBuilder.DropTable(
                name: "UserTaxSettings");

            migrationBuilder.DropColumn(
                name: "TransitionValuePerUnit",
                table: "BuyEvents");
        }
    }
}
