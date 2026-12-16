using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    /// <inheritdoc />
    public partial class Payroll : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AccidentRate",
                table: "Companies",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "ActivityCode",
                table: "Companies",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "Employees",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    FirstName = table.Column<string>(type: "TEXT", nullable: false),
                    MiddleName = table.Column<string>(type: "TEXT", nullable: false),
                    LastName = table.Column<string>(type: "TEXT", nullable: false),
                    Egn = table.Column<string>(type: "TEXT", nullable: false),
                    Position = table.Column<string>(type: "TEXT", nullable: false),
                    NkpdCode = table.Column<string>(type: "TEXT", nullable: false),
                    ContractNumber = table.Column<string>(type: "TEXT", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    BaseSalary = table.Column<decimal>(type: "TEXT", nullable: false),
                    HoursPerDay = table.Column<int>(type: "INTEGER", nullable: false),
                    PriorExperienceYears = table.Column<decimal>(type: "TEXT", nullable: false),
                    ExperiencePercentPerYear = table.Column<decimal>(type: "TEXT", nullable: false),
                    AnnualLeaveDays = table.Column<int>(type: "INTEGER", nullable: false),
                    Iban = table.Column<string>(type: "TEXT", nullable: true),
                    Address = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Employees", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PayrollRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Month = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    JournalEntryId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Absences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    From = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    To = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Absences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Absences_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Payslips",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PayrollRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    WorkingDays = table.Column<int>(type: "INTEGER", nullable: false),
                    DaysWorked = table.Column<int>(type: "INTEGER", nullable: false),
                    PaidLeaveDays = table.Column<int>(type: "INTEGER", nullable: false),
                    SickDaysEmployer = table.Column<int>(type: "INTEGER", nullable: false),
                    SickDaysNoi = table.Column<int>(type: "INTEGER", nullable: false),
                    MaternityDays = table.Column<int>(type: "INTEGER", nullable: false),
                    UnpaidDays = table.Column<int>(type: "INTEGER", nullable: false),
                    DaysOutsideContract = table.Column<int>(type: "INTEGER", nullable: false),
                    BasePay = table.Column<decimal>(type: "TEXT", nullable: false),
                    ExperiencePay = table.Column<decimal>(type: "TEXT", nullable: false),
                    LeavePay = table.Column<decimal>(type: "TEXT", nullable: false),
                    SickPay = table.Column<decimal>(type: "TEXT", nullable: false),
                    Bonus = table.Column<decimal>(type: "TEXT", nullable: false),
                    Gross = table.Column<decimal>(type: "TEXT", nullable: false),
                    InsurableIncome = table.Column<decimal>(type: "TEXT", nullable: false),
                    EePension = table.Column<decimal>(type: "TEXT", nullable: false),
                    EeUpf = table.Column<decimal>(type: "TEXT", nullable: false),
                    EeSickness = table.Column<decimal>(type: "TEXT", nullable: false),
                    EeUnemployment = table.Column<decimal>(type: "TEXT", nullable: false),
                    EeHealth = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErPension = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErUpf = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErSickness = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErUnemployment = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErAccident = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErGuarantee = table.Column<decimal>(type: "TEXT", nullable: false),
                    ErHealth = table.Column<decimal>(type: "TEXT", nullable: false),
                    TaxableIncome = table.Column<decimal>(type: "TEXT", nullable: false),
                    IncomeTax = table.Column<decimal>(type: "TEXT", nullable: false),
                    Net = table.Column<decimal>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payslips", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Payslips_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payslips_PayrollRuns_PayrollRunId",
                        column: x => x.PayrollRunId,
                        principalTable: "PayrollRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Absences_EmployeeId_From",
                table: "Absences",
                columns: new[] { "EmployeeId", "From" });

            migrationBuilder.CreateIndex(
                name: "IX_Employees_CompanyId_Egn",
                table: "Employees",
                columns: new[] { "CompanyId", "Egn" });

            migrationBuilder.CreateIndex(
                name: "IX_PayrollRuns_CompanyId_Year_Month",
                table: "PayrollRuns",
                columns: new[] { "CompanyId", "Year", "Month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_EmployeeId",
                table: "Payslips",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_PayrollRunId",
                table: "Payslips",
                column: "PayrollRunId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Absences");

            migrationBuilder.DropTable(
                name: "Payslips");

            migrationBuilder.DropTable(
                name: "Employees");

            migrationBuilder.DropTable(
                name: "PayrollRuns");

            migrationBuilder.DropColumn(
                name: "AccidentRate",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "ActivityCode",
                table: "Companies");
        }
    }
}
