using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    public partial class UniqueSalesInvoiceNumber : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Documents_CompanyId_Number_Sales",
                table: "Documents",
                columns: new[] { "CompanyId", "Number" },
                unique: true,
                filter: "\"Direction\" = 0 AND \"Type\" <> 3 AND \"Number\" <> ''");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_CompanyId_Number_Sales",
                table: "Documents");
        }
    }
}