using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    /// <inheritdoc />
    public partial class Offices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Companies_Eik",
                table: "Companies");

            migrationBuilder.AddColumn<int>(
                name: "OfficeId",
                table: "Users",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OfficeId",
                table: "Companies",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OfficeId",
                table: "AuditLog",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Offices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Offices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Users_OfficeId",
                table: "Users",
                column: "OfficeId");

            migrationBuilder.CreateIndex(
                name: "IX_Companies_OfficeId_Eik",
                table: "Companies",
                columns: new[] { "OfficeId", "Eik" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_OfficeId_TimestampUtc",
                table: "AuditLog",
                columns: new[] { "OfficeId", "TimestampUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_Companies_Offices_OfficeId",
                table: "Companies",
                column: "OfficeId",
                principalTable: "Offices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Users_Offices_OfficeId",
                table: "Users",
                column: "OfficeId",
                principalTable: "Offices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Companies_Offices_OfficeId",
                table: "Companies");

            migrationBuilder.DropForeignKey(
                name: "FK_Users_Offices_OfficeId",
                table: "Users");

            migrationBuilder.DropTable(
                name: "Offices");

            migrationBuilder.DropIndex(
                name: "IX_Users_OfficeId",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_Companies_OfficeId_Eik",
                table: "Companies");

            migrationBuilder.DropIndex(
                name: "IX_AuditLog_OfficeId_TimestampUtc",
                table: "AuditLog");

            migrationBuilder.DropColumn(
                name: "OfficeId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "OfficeId",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "OfficeId",
                table: "AuditLog");

            migrationBuilder.CreateIndex(
                name: "IX_Companies_Eik",
                table: "Companies",
                column: "Eik",
                unique: true);
        }
    }
}
