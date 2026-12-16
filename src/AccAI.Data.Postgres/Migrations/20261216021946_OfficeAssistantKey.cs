using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class OfficeAssistantKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AssistantKeyProtected",
                table: "Offices",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AssistantKeyProtected",
                table: "Offices");
        }
    }
}
