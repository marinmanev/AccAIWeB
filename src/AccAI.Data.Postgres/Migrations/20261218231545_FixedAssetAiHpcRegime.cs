using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class FixedAssetAiHpcRegime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AiHpcEvidenceReference",
                table: "FixedAssets",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AiHpcNewAndUnused",
                table: "FixedAssets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AiHpcOtherRegimeNotApplied",
                table: "FixedAssets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "AiHpcPurpose",
                table: "FixedAssets",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "AiHpcRegime",
                table: "FixedAssets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AiHpcTechnicalSpecification",
                table: "FixedAssets",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiHpcEvidenceReference",
                table: "FixedAssets");

            migrationBuilder.DropColumn(
                name: "AiHpcNewAndUnused",
                table: "FixedAssets");

            migrationBuilder.DropColumn(
                name: "AiHpcOtherRegimeNotApplied",
                table: "FixedAssets");

            migrationBuilder.DropColumn(
                name: "AiHpcPurpose",
                table: "FixedAssets");

            migrationBuilder.DropColumn(
                name: "AiHpcRegime",
                table: "FixedAssets");

            migrationBuilder.DropColumn(
                name: "AiHpcTechnicalSpecification",
                table: "FixedAssets");
        }
    }
}
