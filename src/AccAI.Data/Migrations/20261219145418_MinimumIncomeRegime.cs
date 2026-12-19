using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    /// <inheritdoc />
    public partial class MinimumIncomeRegime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MinimumIncomeRegime",
                table: "Companies",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "MinimumIncomeRegimeEvidence",
                table: "Companies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "MinimumIncomeRegimeFrom",
                table: "Companies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MinimumIncomeRegimeSetAt",
                table: "Companies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MinimumIncomeRegimeSetBy",
                table: "Companies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "MinimumIncomeRegimeTo",
                table: "Companies",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MinimumIncomeRegime",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "MinimumIncomeRegimeEvidence",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "MinimumIncomeRegimeFrom",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "MinimumIncomeRegimeSetAt",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "MinimumIncomeRegimeSetBy",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "MinimumIncomeRegimeTo",
                table: "Companies");
        }
    }
}
