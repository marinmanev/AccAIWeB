using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    public partial class TaxResearchDevelopmentExpense : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaxResearchDevelopmentExpenses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompanyId = table.Column<int>(type: "integer", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    ActivityKind = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    IsContracted = table.Column<bool>(type: "boolean", nullable: false),
                    MarketTermsConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    HasPublicFinancialAid = table.Column<bool>(type: "boolean", nullable: false),
                    OtherRequirementsConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    CapitalizedAsIntangibleAsset = table.Column<bool>(type: "boolean", nullable: false),
                    EvidenceReference = table.Column<string>(type: "text", nullable: true)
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