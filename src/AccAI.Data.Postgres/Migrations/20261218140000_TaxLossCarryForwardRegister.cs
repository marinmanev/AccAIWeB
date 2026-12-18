using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    public partial class TaxLossCarryForwardRegister : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaxLossCarryForwards",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompanyId = table.Column<int>(type: "integer", nullable: false),
                    OriginYear = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    GeneratedBySystem = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_TaxLossCarryForwards", x => x.Id));

            migrationBuilder.CreateTable(
                name: "TaxLossApplications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompanyId = table.Column<int>(type: "integer", nullable: false),
                    TaxLossCarryForwardId = table.Column<int>(type: "integer", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxLossApplications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TaxLossApplications_TaxLossCarryForwards_TaxLossCarryForwardId",
                        column: x => x.TaxLossCarryForwardId,
                        principalTable: "TaxLossCarryForwards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TaxLossCarryForwards_CompanyId_OriginYear",
                table: "TaxLossCarryForwards",
                columns: new[] { "CompanyId", "OriginYear" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TaxLossApplications_CompanyId_Year_TaxLossCarryForwardId",
                table: "TaxLossApplications",
                columns: new[] { "CompanyId", "Year", "TaxLossCarryForwardId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TaxLossApplications_TaxLossCarryForwardId",
                table: "TaxLossApplications",
                column: "TaxLossCarryForwardId");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "TaxLossApplications");
            migrationBuilder.DropTable(name: "TaxLossCarryForwards");
        }
    }
}