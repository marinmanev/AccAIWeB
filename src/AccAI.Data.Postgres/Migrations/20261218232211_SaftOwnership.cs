using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class SaftOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SaftOwnershipCode",
                table: "Companies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SaftUltimateOwnerCountry",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SaftUltimateOwnerNameBg",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SaftUltimateOwnerNameForeignCyrillic",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SaftUltimateOwnerNameForeignLatin",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SaftUltimateOwnerUic",
                table: "Companies",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SaftOwnershipCode",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SaftUltimateOwnerCountry",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SaftUltimateOwnerNameBg",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SaftUltimateOwnerNameForeignCyrillic",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SaftUltimateOwnerNameForeignLatin",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SaftUltimateOwnerUic",
                table: "Companies");
        }
    }
}
