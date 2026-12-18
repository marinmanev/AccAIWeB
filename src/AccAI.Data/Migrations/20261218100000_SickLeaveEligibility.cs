using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
{
    public partial class SickLeaveEligibility : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SickLeaveReason",
                table: "Absences",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "SicknessInsuranceServiceMonthsAtStart",
                table: "Absences",
                type: "TEXT",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "SickLeaveReason", table: "Absences");
            migrationBuilder.DropColumn(name: "SicknessInsuranceServiceMonthsAtStart", table: "Absences");
        }
    }
}