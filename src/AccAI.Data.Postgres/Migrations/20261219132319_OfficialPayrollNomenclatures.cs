using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class OfficialPayrollNomenclatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AccidentRate",
                table: "Payslips",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AccidentRateManual",
                table: "Payslips",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AccidentRateSource",
                table: "Payslips",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ActivityCode",
                table: "Payslips",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MinimumInsurableIncome",
                table: "Payslips",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MinimumInsurableIncomeManual",
                table: "Payslips",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "MinimumInsurableIncomeRow",
                table: "Payslips",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MinimumInsurableIncomeSource",
                table: "Payslips",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NkpdCode",
                table: "Payslips",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualificationGroup",
                table: "Payslips",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinimumIncomePersonnel",
                table: "Employees",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "MinimumInsurableIncomeActivityCode",
                table: "Employees",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MinimumInsurableIncomeAppendix",
                table: "Employees",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MinimumInsurableIncomeEnteredAt",
                table: "Employees",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MinimumInsurableIncomeEnteredBy",
                table: "Employees",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinimumInsurableIncomeGroup",
                table: "Employees",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MinimumInsurableIncomeLaw",
                table: "Employees",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinimumInsurableIncomeRow",
                table: "Employees",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AccidentRateIsManual",
                table: "Companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "AccidentRateManualAt",
                table: "Companies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AccidentRateManualBasis",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AccidentRateManualBy",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AccidentRateManualReason",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NomenclatureDatasets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Version = table.Column<string>(type: "text", nullable: false),
                    ResourceName = table.Column<string>(type: "text", nullable: false),
                    DatasetSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceUrl = table.Column<string>(type: "text", nullable: false),
                    OriginalFileName = table.Column<string>(type: "text", nullable: false),
                    OriginalSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ValidFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    ValidTo = table.Column<DateOnly>(type: "date", nullable: true),
                    ImportedAt = table.Column<DateOnly>(type: "date", nullable: false),
                    ItemCount = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RegisteredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<string>(type: "text", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StatusReason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NomenclatureDatasets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NomenclatureDatasets_DatasetSha256",
                table: "NomenclatureDatasets",
                column: "DatasetSha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NomenclatureDatasets_Kind_Status",
                table: "NomenclatureDatasets",
                columns: new[] { "Kind", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NomenclatureDatasets");

            migrationBuilder.DropColumn(
                name: "AccidentRate",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "AccidentRateManual",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "AccidentRateSource",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "ActivityCode",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncome",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeManual",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeRow",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeSource",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "NkpdCode",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "QualificationGroup",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "MinimumIncomePersonnel",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeActivityCode",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeAppendix",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeEnteredAt",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeEnteredBy",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeGroup",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeLaw",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "MinimumInsurableIncomeRow",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "AccidentRateIsManual",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "AccidentRateManualAt",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "AccidentRateManualBasis",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "AccidentRateManualBy",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "AccidentRateManualReason",
                table: "Companies");
        }
    }
}
