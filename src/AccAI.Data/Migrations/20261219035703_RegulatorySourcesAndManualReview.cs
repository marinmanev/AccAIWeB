using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    /// <inheritdoc />
    public partial class RegulatorySourcesAndManualReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OriginalFileName",
                table: "RegulatoryDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SourceVerifiedAt",
                table: "RegulatoryDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceVerifiedBy",
                table: "RegulatoryDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "StatedPublishedOn",
                table: "RegulatoryDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UploadNote",
                table: "RegulatoryDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UploadedBy",
                table: "RegulatoryDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RegulatorySourceStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Key = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSuccessAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastFailureAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastCheckedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatorySourceStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RegulatorySourceStates_Key",
                table: "RegulatorySourceStates",
                column: "Key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RegulatorySourceStates");

            migrationBuilder.DropColumn(
                name: "OriginalFileName",
                table: "RegulatoryDocuments");

            migrationBuilder.DropColumn(
                name: "SourceVerifiedAt",
                table: "RegulatoryDocuments");

            migrationBuilder.DropColumn(
                name: "SourceVerifiedBy",
                table: "RegulatoryDocuments");

            migrationBuilder.DropColumn(
                name: "StatedPublishedOn",
                table: "RegulatoryDocuments");

            migrationBuilder.DropColumn(
                name: "UploadNote",
                table: "RegulatoryDocuments");

            migrationBuilder.DropColumn(
                name: "UploadedBy",
                table: "RegulatoryDocuments");
        }
    }
}
