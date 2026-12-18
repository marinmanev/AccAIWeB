using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    public partial class VatTurnoverMonitoring : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "VatTurnoverNote",
                table: "Documents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VatTurnoverOverride",
                table: "Documents",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "VatTurnoverAdjustments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompanyId = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Decision = table.Column<int>(type: "integer", nullable: false),
                    LegalBasis = table.Column<string>(type: "text", nullable: true),
                    EvidenceReference = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_VatTurnoverAdjustments", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_VatTurnoverAdjustments_CompanyId_Date",
                table: "VatTurnoverAdjustments",
                columns: new[] { "CompanyId", "Date" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "VatTurnoverAdjustments");
            migrationBuilder.DropColumn(name: "VatTurnoverNote", table: "Documents");
            migrationBuilder.DropColumn(name: "VatTurnoverOverride", table: "Documents");
        }
    }
}