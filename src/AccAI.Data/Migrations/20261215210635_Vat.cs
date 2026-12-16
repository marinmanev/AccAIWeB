using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    /// <inheritdoc />
    public partial class Vat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "CancelledOn",
                table: "Documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VatTreatment",
                table: "Documents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PostCode",
                table: "Companies",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VatSubmitterEgn",
                table: "Companies",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "VatSubmitterIsManager",
                table: "Companies",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "VatSubmitterName",
                table: "Companies",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "VatReturns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Month = table.Column<int>(type: "INTEGER", nullable: false),
                    Coefficient = table.Column<decimal>(type: "TEXT", nullable: false),
                    SalesCount = table.Column<int>(type: "INTEGER", nullable: false),
                    PurchaseCount = table.Column<int>(type: "INTEGER", nullable: false),
                    VatCharged = table.Column<decimal>(type: "TEXT", nullable: false),
                    TaxCredit = table.Column<decimal>(type: "TEXT", nullable: false),
                    Payable = table.Column<decimal>(type: "TEXT", nullable: false),
                    Refundable = table.Column<decimal>(type: "TEXT", nullable: false),
                    CreditUsed = table.Column<decimal>(type: "TEXT", nullable: false),
                    ToPay = table.Column<decimal>(type: "TEXT", nullable: false),
                    FiledAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VatReturns", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VatReturns_CompanyId_Year_Month",
                table: "VatReturns",
                columns: new[] { "CompanyId", "Year", "Month" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VatReturns");

            migrationBuilder.DropColumn(
                name: "CancelledOn",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "VatTreatment",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "PostCode",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "VatSubmitterEgn",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "VatSubmitterIsManager",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "VatSubmitterName",
                table: "Companies");
        }
    }
}
