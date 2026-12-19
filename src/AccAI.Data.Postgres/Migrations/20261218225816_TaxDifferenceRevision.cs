using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class TaxDifferenceRevision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "TaxDifferences",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Revision",
                table: "TaxDifferences");
        }
    }
}
