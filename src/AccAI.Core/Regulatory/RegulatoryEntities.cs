namespace AccAI.Core.Regulatory;

/// <summary>
/// One version of a normative parameter (minimum wage, a contribution rate, a threshold...). Versions are never
/// deleted or edited: a change creates a new version. Only the approval fields move along the lifecycle.
/// For a date, the active version with the highest <see cref="Version"/> whose period covers the date applies.
/// </summary>
public class RegulatoryRule
{
    public int Id { get; set; }
    /// <summary>Stable code, e.g. MINIMUM_WAGE_MONTHLY. The period is in ValidFrom/ValidTo, not in the code.</summary>
    public string RuleCode { get; set; } = "";
    public string RuleName { get; set; } = "";
    public RegulatoryArea Category { get; set; }
    public decimal Value { get; set; }
    /// <summary>EUR, EUR/h, %, days...</summary>
    public string Unit { get; set; } = "";
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    /// <summary>Date of promulgation in the State Gazette.</summary>
    public DateOnly? PublishedAt { get; set; }
    /// <summary>E.g. "бр. 100/03.11.2026".</summary>
    public string GazetteIssue { get; set; } = "";
    public string LegalAct { get; set; } = "";
    public string LegalArticle { get; set; } = "";
    public string LegalParagraph { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    /// <summary>SHA-256 of the archived original document this value was read from.</summary>
    public string? SourceHash { get; set; }
    public RegulatoryApprovalStatus ApprovalStatus { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public int Version { get; set; }

    /// <summary>Date from which an approved version becomes active (Насрочи активиране). Null: on approval.</summary>
    public DateOnly? ActivationDate { get; set; }
    public DateTime? ActivatedAt { get; set; }
    /// <summary>Why the version needs legal review, was rejected or rolled back.</summary>
    public string? StatusReason { get; set; }
    /// <summary>Whether the value was read in the official text or in secondary sources only.</summary>
    public string Confirmation { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int? ProposalId { get; set; }
    /// <summary>The version this one replaces for the same period, or the version a rollback restores.</summary>
    public int? PreviousVersionId { get; set; }
}

/// <summary>A State Gazette issue seen on dv.parliament.bg.</summary>
public class GazetteIssue
{
    public int Id { get; set; }
    public int Year { get; set; }
    public int Number { get; set; }
    public DateOnly? PublishedOn { get; set; }
    public bool IsExtraordinary { get; set; }
    /// <summary>The issue id used by the site, when it has one.</summary>
    public string? ExternalId { get; set; }
    public string SourceUrl { get; set; } = "";
    public DateTime DetectedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public int MaterialCount { get; set; }
    public string? Error { get; set; }
}

/// <summary>An archived original document with its hash. The file itself is stored write-once under its SHA-256.</summary>
public class RegulatoryDocument
{
    public int Id { get; set; }
    public int? GazetteIssueId { get; set; }
    public RegulatorySourceKind SourceKind { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Закон, Постановление, Наредба, Указ...</summary>
    public string ActType { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    /// <summary>The site's id of the material (e.g. idMat), for detecting new versions of the same material.</summary>
    public string? ExternalId { get; set; }
    public string Sha256 { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string StoragePath { get; set; } = "";
    public DateTime DownloadedAt { get; set; }
    public int Version { get; set; } = 1;
    public int? PreviousVersionId { get; set; }
    public TextExtractionMethod ExtractionMethod { get; set; }
    public string? ExtractedText { get; set; }
    /// <summary>Text per page separated by form feed (\f), so findings can name the page.</summary>
    public int PageCount { get; set; }
    public RegulatoryDocumentStatus Status { get; set; }
    /// <summary>Comma separated <see cref="RegulatoryArea"/> values.</summary>
    public string Areas { get; set; } = "";
    public int? DuplicateOfId { get; set; }
    public string? Error { get; set; }
    /// <summary>For a file added by hand: who added it, and the official source and date the person stated.</summary>
    public string? UploadedBy { get; set; }
    public string? OriginalFileName { get; set; }
    public DateOnly? StatedPublishedOn { get; set; }
    public string? UploadNote { get; set; }
    /// <summary>
    /// Verified: the content is confirmed to come from the official source. Downloaded by the monitor from an official
    /// host = verified by origin. A file added by hand is verified only after another responsible person compares it
    /// with the official publication.
    /// </summary>
    public string? SourceVerifiedBy { get; set; }
    public DateTime? SourceVerifiedAt { get; set; }

    public bool IsSourceVerified => SourceKind != RegulatorySourceKind.Manual || SourceVerifiedAt is not null;
}

/// <summary>The state of one official source: when it last answered and when it last failed.</summary>
public class RegulatorySourceState
{
    public int Id { get; set; }
    /// <summary>Stable key, e.g. "dv:issues" or the URL of a watched page.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public RegulatorySourceKind Kind { get; set; }
    public RegulatorySourceStatus Status { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public DateTime? LastFailureAt { get; set; }
    public DateTime? LastCheckedAt { get; set; }
    public string? LastError { get; set; }
    public int ConsecutiveFailures { get; set; }
    /// <summary>Scheduled checks skip the source until then (growing backoff); a manual check ignores it.</summary>
    public DateTime? NextAttemptAt { get; set; }
}

/// <summary>One run of the monitor, scheduled or manual. Every run is logged.</summary>
public class RegulatoryMonitorRun
{
    public int Id { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string Trigger { get; set; } = "";
    public string? TriggeredBy { get; set; }
    public MonitorRunStatus Status { get; set; }
    public int IssuesFound { get; set; }
    public int DocumentsDownloaded { get; set; }
    public int Duplicates { get; set; }
    public int Retries { get; set; }
    public string? LastIssueSeen { get; set; }
    public string Log { get; set; } = "";
}

/// <summary>The analysis of one document: by the deterministic parser and, when configured, by AI.</summary>
public class RegulatoryAnalysis
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Analyzer { get; set; } = "";
    public AnalysisStatus Status { get; set; }
    public string ActType { get; set; } = "";
    public string ActTitle { get; set; } = "";
    public string? GazetteIssue { get; set; }
    public DateOnly? PromulgationDate { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public string? EffectiveDateText { get; set; }
    public bool HasDeferredEntry { get; set; }
    public bool HasTransitionalProvisions { get; set; }
    public string Areas { get; set; } = "";
    public string? ReviewReasons { get; set; }
    public string? Error { get; set; }
    public bool InjectionSuspected { get; set; }
    public List<RegulatoryFinding> Findings { get; set; } = [];
}

/// <summary>One extracted statement, always with the exact place and excerpt in the original.</summary>
public class RegulatoryFinding
{
    public int Id { get; set; }
    public int AnalysisId { get; set; }
    public FindingKind Kind { get; set; }
    /// <summary>"§ 5" of the amending act.</summary>
    public string? Section { get; set; }
    public string? Article { get; set; }
    public string? Paragraph { get; set; }
    public string? Point { get; set; }
    public int Page { get; set; }
    public string Excerpt { get; set; } = "";
    public string? OldText { get; set; }
    public string? NewText { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public string? RuleCode { get; set; }
    public decimal? Value { get; set; }
    public string? Unit { get; set; }
    /// <summary>0–1. Never a substitute for legal review.</summary>
    public decimal Confidence { get; set; }
    public FindingVerification Verification { get; set; }
    public string Source { get; set; } = "";
}

/// <summary>A prepared update: a new parameter version (A) or a logic change (B). Activation always needs a person.</summary>
public class RegulatoryChangeProposal
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public int? AnalysisId { get; set; }
    public RegulatoryChangeKind Kind { get; set; }
    public RegulatoryArea Area { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? RuleCode { get; set; }
    public int? ProposedRuleId { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public RegulatoryApprovalStatus Status { get; set; }
    public string? ReviewReasons { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    public DateOnly? ScheduledActivation { get; set; }

    // Logic changes (B)
    public string? TechnicalProposal { get; set; }
    public string? BranchName { get; set; }
    public string? PullRequestUrl { get; set; }
    public bool UnitTestsPassed { get; set; }
    public bool IntegrationTestsPassed { get; set; }
    public bool BackwardCompatibilityChecked { get; set; }
    public bool BuildPassed { get; set; }
    public bool DiffReviewed { get; set; }
    public string? TestResults { get; set; }

    public List<RegulatoryAffectedModule> AffectedModules { get; set; } = [];
}

public class RegulatoryAffectedModule
{
    public int Id { get; set; }
    public int ProposalId { get; set; }
    public AppModule Module { get; set; }
    public string WhatToChange { get; set; } = "";
}

/// <summary>An in-app notice about a new normative change.</summary>
public class RegulatoryNotification
{
    public int Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Title { get; set; } = "";
    public string LawName { get; set; } = "";
    public string GazetteIssue { get; set; } = "";
    public string Essence { get; set; } = "";
    public string Modules { get; set; } = "";
    public DateOnly? EffectiveDate { get; set; }
    public bool NeedsApproval { get; set; }
    public int? ProposalId { get; set; }
    public int? DocumentId { get; set; }
    public DateTime? ReadAt { get; set; }
    public string? ReadBy { get; set; }
    public DateTime? EmailedAt { get; set; }
}

/// <summary>
/// Append-only journal of every regulatory event. Each entry carries the hash of the previous one, so a removed or
/// edited entry breaks the chain. The database context refuses updates and deletes.
/// </summary>
public class RegulatoryJournalEntry
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string Details { get; set; } = "";
    public string PreviousHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
