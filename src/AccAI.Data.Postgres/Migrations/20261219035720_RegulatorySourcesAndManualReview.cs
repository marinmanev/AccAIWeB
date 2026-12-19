using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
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
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SourceVerifiedAt",
                table: "RegulatoryDocuments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceVerifiedBy",
                table: "RegulatoryDocuments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "StatedPublishedOn",
                table: "RegulatoryDocuments",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UploadNote",
                table: "RegulatoryDocuments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UploadedBy",
                table: "RegulatoryDocuments",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RegulatorySourceStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LastSuccessAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastFailureAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCheckedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "text", nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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
