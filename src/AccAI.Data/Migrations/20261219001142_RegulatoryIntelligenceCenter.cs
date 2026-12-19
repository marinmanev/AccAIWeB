using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccAI.Data.Migrations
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
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GazetteIssues",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Number = table.Column<int>(type: "INTEGER", nullable: false),
                    PublishedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    IsExtraordinary = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", nullable: true),
                    SourceUrl = table.Column<string>(type: "TEXT", nullable: false),
                    DetectedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    MaterialCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GazetteIssues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryJournal",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Action = table.Column<string>(type: "TEXT", nullable: false),
                    EntityType = table.Column<string>(type: "TEXT", nullable: false),
                    EntityId = table.Column<string>(type: "TEXT", nullable: false),
                    Details = table.Column<string>(type: "TEXT", nullable: false),
                    PreviousHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryJournal", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryMonitorRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Trigger = table.Column<string>(type: "TEXT", nullable: false),
                    TriggeredBy = table.Column<string>(type: "TEXT", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    IssuesFound = table.Column<int>(type: "INTEGER", nullable: false),
                    DocumentsDownloaded = table.Column<int>(type: "INTEGER", nullable: false),
                    Duplicates = table.Column<int>(type: "INTEGER", nullable: false),
                    Retries = table.Column<int>(type: "INTEGER", nullable: false),
                    LastIssueSeen = table.Column<string>(type: "TEXT", nullable: true),
                    Log = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryMonitorRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryNotifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    LawName = table.Column<string>(type: "TEXT", nullable: false),
                    GazetteIssue = table.Column<string>(type: "TEXT", nullable: false),
                    Essence = table.Column<string>(type: "TEXT", nullable: false),
                    Modules = table.Column<string>(type: "TEXT", nullable: false),
                    EffectiveDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    NeedsApproval = table.Column<bool>(type: "INTEGER", nullable: false),
                    ProposalId = table.Column<int>(type: "INTEGER", nullable: true),
                    DocumentId = table.Column<int>(type: "INTEGER", nullable: true),
                    ReadAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReadBy = table.Column<string>(type: "TEXT", nullable: true),
                    EmailedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryNotifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RuleCode = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    RuleName = table.Column<string>(type: "TEXT", nullable: false),
                    Category = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<decimal>(type: "TEXT", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ValidFrom = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ValidTo = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    PublishedAt = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    GazetteIssue = table.Column<string>(type: "TEXT", nullable: false),
                    LegalAct = table.Column<string>(type: "TEXT", nullable: false),
                    LegalArticle = table.Column<string>(type: "TEXT", nullable: false),
                    LegalParagraph = table.Column<string>(type: "TEXT", nullable: false),
                    SourceUrl = table.Column<string>(type: "TEXT", nullable: false),
                    SourceHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ApprovalStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    ApprovedBy = table.Column<string>(type: "TEXT", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    ActivationDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ActivatedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    StatusReason = table.Column<string>(type: "TEXT", nullable: true),
                    Confirmation = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProposalId = table.Column<int>(type: "INTEGER", nullable: true),
                    PreviousVersionId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegulatoryDocuments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GazetteIssueId = table.Column<int>(type: "INTEGER", nullable: true),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    ActType = table.Column<string>(type: "TEXT", nullable: false),
                    SourceUrl = table.Column<string>(type: "TEXT", nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", nullable: true),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    StoragePath = table.Column<string>(type: "TEXT", nullable: false),
                    DownloadedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    PreviousVersionId = table.Column<int>(type: "INTEGER", nullable: true),
                    ExtractionMethod = table.Column<int>(type: "INTEGER", nullable: false),
                    ExtractedText = table.Column<string>(type: "TEXT", nullable: true),
                    PageCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Areas = table.Column<string>(type: "TEXT", nullable: false),
                    DuplicateOfId = table.Column<int>(type: "INTEGER", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true)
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
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DocumentId = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Analyzer = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ActType = table.Column<string>(type: "TEXT", nullable: false),
                    ActTitle = table.Column<string>(type: "TEXT", nullable: false),
                    GazetteIssue = table.Column<string>(type: "TEXT", nullable: true),
                    PromulgationDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    EffectiveDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    EffectiveDateText = table.Column<string>(type: "TEXT", nullable: true),
                    HasDeferredEntry = table.Column<bool>(type: "INTEGER", nullable: false),
                    HasTransitionalProvisions = table.Column<bool>(type: "INTEGER", nullable: false),
                    Areas = table.Column<string>(type: "TEXT", nullable: false),
                    ReviewReasons = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    InjectionSuspected = table.Column<bool>(type: "INTEGER", nullable: false)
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
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DocumentId = table.Column<int>(type: "INTEGER", nullable: false),
                    AnalysisId = table.Column<int>(type: "INTEGER", nullable: true),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Area = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", nullable: false),
                    RuleCode = table.Column<string>(type: "TEXT", nullable: true),
                    ProposedRuleId = table.Column<int>(type: "INTEGER", nullable: true),
                    EffectiveDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ReviewReasons = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    DecidedBy = table.Column<string>(type: "TEXT", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DecisionNote = table.Column<string>(type: "TEXT", nullable: true),
                    ScheduledActivation = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    TechnicalProposal = table.Column<string>(type: "TEXT", nullable: true),
                    BranchName = table.Column<string>(type: "TEXT", nullable: true),
                    PullRequestUrl = table.Column<string>(type: "TEXT", nullable: true),
                    UnitTestsPassed = table.Column<bool>(type: "INTEGER", nullable: false),
                    IntegrationTestsPassed = table.Column<bool>(type: "INTEGER", nullable: false),
                    BackwardCompatibilityChecked = table.Column<bool>(type: "INTEGER", nullable: false),
                    BuildPassed = table.Column<bool>(type: "INTEGER", nullable: false),
                    DiffReviewed = table.Column<bool>(type: "INTEGER", nullable: false),
                    TestResults = table.Column<string>(type: "TEXT", nullable: true)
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
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AnalysisId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Section = table.Column<string>(type: "TEXT", nullable: true),
                    Article = table.Column<string>(type: "TEXT", nullable: true),
                    Paragraph = table.Column<string>(type: "TEXT", nullable: true),
                    Point = table.Column<string>(type: "TEXT", nullable: true),
                    Page = table.Column<int>(type: "INTEGER", nullable: false),
                    Excerpt = table.Column<string>(type: "TEXT", nullable: false),
                    OldText = table.Column<string>(type: "TEXT", nullable: true),
                    NewText = table.Column<string>(type: "TEXT", nullable: true),
                    EffectiveDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    RuleCode = table.Column<string>(type: "TEXT", nullable: true),
                    Value = table.Column<decimal>(type: "TEXT", nullable: true),
                    Unit = table.Column<string>(type: "TEXT", nullable: true),
                    Confidence = table.Column<decimal>(type: "TEXT", nullable: false),
                    Verification = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false)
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
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProposalId = table.Column<int>(type: "INTEGER", nullable: false),
                    Module = table.Column<int>(type: "INTEGER", nullable: false),
                    WhatToChange = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryAffectedModules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryAffectedModules_RegulatoryChangeProposals_ProposalId",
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
