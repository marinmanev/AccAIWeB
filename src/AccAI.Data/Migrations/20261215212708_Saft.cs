using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    /// <inheritdoc />
    public partial class Saft : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Iban",
                table: "Companies",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Iban",
                table: "Companies");
        }
    }
}
