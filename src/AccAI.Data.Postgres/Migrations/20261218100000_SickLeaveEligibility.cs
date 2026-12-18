using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    public partial class SickLeaveEligibility : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SickLeaveReason",
                table: "Absences",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "SicknessInsuranceServiceMonthsAtStart",
                table: "Absences",
                type: "integer",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "SickLeaveReason", table: "Absences");
            migrationBuilder.DropColumn(name: "SicknessInsuranceServiceMonthsAtStart", table: "Absences");
        }
    }
}