using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AccAI.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class RegulatoryIntelligenceCenter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RegulatoryBasis",
                table: "PayrollRuns",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GazetteIssues",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    PublishedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    IsExtraordinary = table.Column<bool>(type: "boolean", nullable: false),
                    ExternalId = table.Column<string>(type: "text", nullable: true),
                    SourceUrl = table.Column<string>(type: "text", nullable: false),
                    DetectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MaterialCount = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GazetteIssues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryJournal",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "text", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    EntityType = table.Column<string>(type: "text", nullable: false),
                    EntityId = table.Column<string>(type: "text", nullable: false),
                    Details = table.Column<string>(type: "text", nullable: false),
                    PreviousHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryJournal", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryMonitorRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Trigger = table.Column<string>(type: "text", nullable: false),
                    TriggeredBy = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IssuesFound = table.Column<int>(type: "integer", nullable: false),
                    DocumentsDownloaded = table.Column<int>(type: "integer", nullable: false),
                    Duplicates = table.Column<int>(type: "integer", nullable: false),
                    Retries = table.Column<int>(type: "integer", nullable: false),
                    LastIssueSeen = table.Column<string>(type: "text", nullable: true),
                    Log = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryMonitorRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryNotifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    LawName = table.Column<string>(type: "text", nullable: false),
                    GazetteIssue = table.Column<string>(type: "text", nullable: false),
                    Essence = table.Column<string>(type: "text", nullable: false),
                    Modules = table.Column<string>(type: "text", nullable: false),
                    EffectiveDate = table.Column<DateOnly>(type: "date", nullable: true),
                    NeedsApproval = table.Column<bool>(type: "boolean", nullable: false),
                    ProposalId = table.Column<int>(type: "integer", nullable: true),
                    DocumentId = table.Column<int>(type: "integer", nullable: true),
                    ReadAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReadBy = table.Column<string>(type: "text", nullable: true),
                    EmailedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryNotifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RuleCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    RuleName = table.Column<string>(type: "text", nullable: false),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    Value = table.Column<decimal>(type: "numeric", nullable: false),
                    Unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ValidFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    ValidTo = table.Column<DateOnly>(type: "date", nullable: true),
                    PublishedAt = table.Column<DateOnly>(type: "date", nullable: true),
                    GazetteIssue = table.Column<string>(type: "text", nullable: false),
                    LegalAct = table.Column<string>(type: "text", nullable: false),
                    LegalArticle = table.Column<string>(type: "text", nullable: false),
                    LegalParagraph = table.Column<string>(type: "text", nullable: false),
                    SourceUrl = table.Column<string>(type: "text", nullable: false),
                    SourceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ApprovalStatus = table.Column<int>(type: "integer", nullable: false),
                    ApprovedBy = table.Column<string>(type: "text", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ActivationDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ActivatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StatusReason = table.Column<string>(type: "text", nullable: true),
                    Confirmation = table.Column<string>(type: "text", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProposalId = table.Column<int>(type: "integer", nullable: true),
                    PreviousVersionId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryDocuments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GazetteIssueId = table.Column<int>(type: "integer", nullable: true),
                    SourceKind = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    ActType = table.Column<string>(type: "text", nullable: false),
                    SourceUrl = table.Column<string>(type: "text", nullable: false),
                    ExternalId = table.Column<string>(type: "text", nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    StoragePath = table.Column<string>(type: "text", nullable: false),
                    DownloadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    PreviousVersionId = table.Column<int>(type: "integer", nullable: true),
                    ExtractionMethod = table.Column<int>(type: "integer", nullable: false),
                    ExtractedText = table.Column<string>(type: "text", nullable: true),
                    PageCount = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Areas = table.Column<string>(type: "text", nullable: false),
                    DuplicateOfId = table.Column<int>(type: "integer", nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryDocuments_GazetteIssues_GazetteIssueId",
                        column: x => x.GazetteIssueId,
                        principalTable: "GazetteIssues",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RegulatoryDocuments_RegulatoryDocuments_DuplicateOfId",
                        column: x => x.DuplicateOfId,
                        principalTable: "RegulatoryDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RegulatoryDocuments_RegulatoryDocuments_PreviousVersionId",
                        column: x => x.PreviousVersionId,
                        principalTable: "RegulatoryDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryAnalyses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DocumentId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Analyzer = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ActType = table.Column<string>(type: "text", nullable: false),
                    ActTitle = table.Column<string>(type: "text", nullable: false),
                    GazetteIssue = table.Column<string>(type: "text", nullable: true),
                    PromulgationDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EffectiveDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EffectiveDateText = table.Column<string>(type: "text", nullable: true),
                    HasDeferredEntry = table.Column<bool>(type: "boolean", nullable: false),
                    HasTransitionalProvisions = table.Column<bool>(type: "boolean", nullable: false),
                    Areas = table.Column<string>(type: "text", nullable: false),
                    ReviewReasons = table.Column<string>(type: "text", nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true),
                    InjectionSuspected = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryAnalyses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryAnalyses_RegulatoryDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "RegulatoryDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryChangeProposals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DocumentId = table.Column<int>(type: "integer", nullable: false),
                    AnalysisId = table.Column<int>(type: "integer", nullable: true),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Area = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false),
                    RuleCode = table.Column<string>(type: "text", nullable: true),
                    ProposedRuleId = table.Column<int>(type: "integer", nullable: true),
                    EffectiveDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ReviewReasons = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    DecidedBy = table.Column<string>(type: "text", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DecisionNote = table.Column<string>(type: "text", nullable: true),
                    ScheduledActivation = table.Column<DateOnly>(type: "date", nullable: true),
                    TechnicalProposal = table.Column<string>(type: "text", nullable: true),
                    BranchName = table.Column<string>(type: "text", nullable: true),
                    PullRequestUrl = table.Column<string>(type: "text", nullable: true),
                    UnitTestsPassed = table.Column<bool>(type: "boolean", nullable: false),
                    IntegrationTestsPassed = table.Column<bool>(type: "boolean", nullable: false),
                    BackwardCompatibilityChecked = table.Column<bool>(type: "boolean", nullable: false),
                    BuildPassed = table.Column<bool>(type: "boolean", nullable: false),
                    DiffReviewed = table.Column<bool>(type: "boolean", nullable: false),
                    TestResults = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryChangeProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryChangeProposals_RegulatoryAnalyses_AnalysisId",
                        column: x => x.AnalysisId,
                        principalTable: "RegulatoryAnalyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RegulatoryChangeProposals_RegulatoryDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "RegulatoryDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RegulatoryChangeProposals_RegulatoryRules_ProposedRuleId",
                        column: x => x.ProposedRuleId,
                        principalTable: "RegulatoryRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryFindings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AnalysisId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Section = table.Column<string>(type: "text", nullable: true),
                    Article = table.Column<string>(type: "text", nullable: true),
                    Paragraph = table.Column<string>(type: "text", nullable: true),
                    Point = table.Column<string>(type: "text", nullable: true),
                    Page = table.Column<int>(type: "integer", nullable: false),
                    Excerpt = table.Column<string>(type: "text", nullable: false),
                    OldText = table.Column<string>(type: "text", nullable: true),
                    NewText = table.Column<string>(type: "text", nullable: true),
                    EffectiveDate = table.Column<DateOnly>(type: "date", nullable: true),
                    RuleCode = table.Column<string>(type: "text", nullable: true),
                    Value = table.Column<decimal>(type: "numeric", nullable: true),
                    Unit = table.Column<string>(type: "text", nullable: true),
                    Confidence = table.Column<decimal>(type: "numeric", nullable: false),
                    Verification = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryFindings_RegulatoryAnalyses_AnalysisId",
                        column: x => x.AnalysisId,
                        principalTable: "RegulatoryAnalyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryAffectedModules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProposalId = table.Column<int>(type: "integer", nullable: false),
                    Module = table.Column<int>(type: "integer", nullable: false),
                    WhatToChange = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryAffectedModules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryAffectedModules_RegulatoryChangeProposals_Proposa~",
                        column: x => x.ProposalId,
                        principalTable: "RegulatoryChangeProposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GazetteIssues_Year_Number",
                table: "GazetteIssues",
                columns: new[] { "Year", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryAffectedModules_ProposalId",
                table: "RegulatoryAffectedModules",
                column: "ProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryAnalyses_DocumentId",
                table: "RegulatoryAnalyses",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryChangeProposals_AnalysisId",
                table: "RegulatoryChangeProposals",
                column: "AnalysisId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryChangeProposals_DocumentId",
                table: "RegulatoryChangeProposals",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryChangeProposals_ProposedRuleId",
                table: "RegulatoryChangeProposals",
                column: "ProposedRuleId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryChangeProposals_Status_CreatedAt",
                table: "RegulatoryChangeProposals",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryDocuments_DuplicateOfId",
                table: "RegulatoryDocuments",
                column: "DuplicateOfId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryDocuments_ExternalId_Version",
                table: "RegulatoryDocuments",
                columns: new[] { "ExternalId", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryDocuments_GazetteIssueId",
                table: "RegulatoryDocuments",
                column: "GazetteIssueId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryDocuments_PreviousVersionId",
                table: "RegulatoryDocuments",
                column: "PreviousVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryDocuments_Sha256",
                table: "RegulatoryDocuments",
                column: "Sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryFindings_AnalysisId",
                table: "RegulatoryFindings",
                column: "AnalysisId");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryJournal_TimestampUtc",
                table: "RegulatoryJournal",
                column: "TimestampUtc");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryMonitorRuns_StartedAt",
                table: "RegulatoryMonitorRuns",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryNotifications_ReadAt_CreatedAt",
                table: "RegulatoryNotifications",
                columns: new[] { "ReadAt", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryRules_RuleCode_ApprovalStatus_ValidFrom",
                table: "RegulatoryRules",
                columns: new[] { "RuleCode", "ApprovalStatus", "ValidFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryRules_RuleCode_Version",
                table: "RegulatoryRules",
                columns: new[] { "RuleCode", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RegulatoryAffectedModules");

            migrationBuilder.DropTable(
                name: "RegulatoryFindings");

            migrationBuilder.DropTable(
                name: "RegulatoryJournal");

            migrationBuilder.DropTable(
                name: "RegulatoryMonitorRuns");

            migrationBuilder.DropTable(
                name: "RegulatoryNotifications");

            migrationBuilder.DropTable(
                name: "RegulatoryChangeProposals");

            migrationBuilder.DropTable(
                name: "RegulatoryAnalyses");

            migrationBuilder.DropTable(
                name: "RegulatoryRules");

            migrationBuilder.DropTable(
                name: "RegulatoryDocuments");

            migrationBuilder.DropTable(
                name: "GazetteIssues");

            migrationBuilder.DropColumn(
                name: "RegulatoryBasis",
                table: "PayrollRuns");
        }
    }
}
