namespace AccAI.Core.Entities;

public enum RetentionCategory
{
    /// <summary>Ведомости за заплати – ЗСч чл. 12, ал. 1, т. 1.</summary>
    Payroll,
    /// <summary>Счетоводни регистри и финансови отчети – ЗСч чл. 12, ал. 1, т. 2.</summary>
    RegistersAndStatements,
}

public enum RetentionStatus
{
    /// <summary>Within the retention period.</summary>
    Retained,
    /// <summary>The period has passed; a person must review it. Nothing is deleted automatically.</summary>
    PendingRetentionReview,
    /// <summary>Reviewed: may be destroyed by the company under its own procedure. AccAI still deletes nothing.</summary>
    ReleasedAfterReview,
}

/// <summary>
/// Retention of one category of accounting information of one reporting year. AccAI never deletes data when the period
/// ends: the record moves to <see cref="RetentionStatus.PendingRetentionReview"/>; a legal hold keeps it retained.
/// </summary>
public class RetentionRecord
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public RetentionCategory RetentionCategory { get; set; }
    /// <summary>Reporting year the information belongs to.</summary>
    public int PeriodYear { get; set; }
    /// <summary>1 January of the reporting period following <see cref="PeriodYear"/>.</summary>
    public DateOnly RetentionStartDate { get; set; }
    public int RetentionYears { get; set; }
    public string LegalBasis { get; set; } = "";
    /// <summary>RetentionStartDate + RetentionYears: the first day on which a review may take place.</summary>
    public DateOnly EarliestReviewDate { get; set; }
    public bool LegalHold { get; set; }
    /// <summary>Inspection, tax audit, court case or other legal ground for keeping the information longer.</summary>
    public string? LegalHoldReason { get; set; }
    /// <summary>Extended review date because of the hold, if known.</summary>
    public DateOnly? LegalHoldUntil { get; set; }
    public RetentionStatus Status { get; set; }
    /// <summary>Set at review: special periods under ДОПК, КСО and other acts were checked.</summary>
    public bool SpecialPeriodsChecked { get; set; }
    public string? ReviewNote { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
}
