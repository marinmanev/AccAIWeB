using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class TaxDifferenceRegister : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaxDifferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompanyId = table.Column<int>(type: "integer", nullable: false),
                    OriginYear = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Nature = table.Column<int>(type: "integer", nullable: false),
                    Direction = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    ExpectedReversalYear = table.Column<int>(type: "integer", nullable: true),
                    LegalBasis = table.Column<string>(type: "text", nullable: true),
                    EvidenceReference = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxDifferences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TaxDifferenceReversals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompanyId = table.Column<int>(type: "integer", nullable: false),
                    TaxDifferenceId = table.Column<int>(type: "integer", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    LegalBasis = table.Column<string>(type: "text", nullable: true),
                    EvidenceReference = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxDifferenceReversals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TaxDifferenceReversals_TaxDifferences_TaxDifferenceId",
                        column: x => x.TaxDifferenceId,
                        principalTable: "TaxDifferences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TaxDifferenceReversals_CompanyId_Year",
                table: "TaxDifferenceReversals",
                columns: new[] { "CompanyId", "Year" });

            migrationBuilder.CreateIndex(
                name: "IX_TaxDifferenceReversals_TaxDifferenceId",
                table: "TaxDifferenceReversals",
                column: "TaxDifferenceId");

            migrationBuilder.CreateIndex(
                name: "IX_TaxDifferences_CompanyId_OriginYear",
                table: "TaxDifferences",
                columns: new[] { "CompanyId", "OriginYear" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TaxDifferenceReversals");

            migrationBuilder.DropTable(
                name: "TaxDifferences");
        }
    }
}
