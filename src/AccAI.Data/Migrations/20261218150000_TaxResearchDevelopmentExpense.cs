using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    public partial class TaxResearchDevelopmentExpense : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaxResearchDevelopmentExpenses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    ActivityKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    IsContracted = table.Column<bool>(type: "INTEGER", nullable: false),
                    MarketTermsConfirmed = table.Column<bool>(type: "INTEGER", nullable: false),
                    HasPublicFinancialAid = table.Column<bool>(type: "INTEGER", nullable: false),
                    OtherRequirementsConfirmed = table.Column<bool>(type: "INTEGER", nullable: false),
                    CapitalizedAsIntangibleAsset = table.Column<bool>(type: "INTEGER", nullable: false),
                    EvidenceReference = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_TaxResearchDevelopmentExpenses", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_TaxResearchDevelopmentExpenses_CompanyId_Year",
                table: "TaxResearchDevelopmentExpenses",
                columns: new[] { "CompanyId", "Year" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "TaxResearchDevelopmentExpenses");
        }
    }
}