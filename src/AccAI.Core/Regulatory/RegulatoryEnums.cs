namespace AccAI.Core.Regulatory;

/// <summary>The normative areas the Regulatory Intelligence Center follows.</summary>
public enum RegulatoryArea
{
    /// <summary>ЗКПО – Закон за корпоративното подоходно облагане.</summary>
    CorporateIncomeTax = 1,
    /// <summary>ЗДДС – Закон за данъка върху добавената стойност.</summary>
    Vat = 2,
    /// <summary>Закон за счетоводството.</summary>
    Accounting = 3,
    /// <summary>КСО – Кодекс за социалното осигуряване.</summary>
    SocialSecurityCode = 4,
    /// <summary>Кодекс на труда.</summary>
    LabourCode = 5,
    /// <summary>ЗДДФЛ – Закон за данъците върху доходите на физическите лица.</summary>
    PersonalIncomeTax = 6,
    /// <summary>Наредба Н-18 (фискални устройства).</summary>
    OrdinanceN18 = 7,
    /// <summary>Осигурителни наредби.</summary>
    SocialSecurityOrdinances = 8,
    /// <summary>Минимална работна заплата.</summary>
    MinimumWage = 9,
    /// <summary>Минимални и максимални осигурителни прагове (ЗБДОО и др.).</summary>
    InsuranceThresholds = 10,
    /// <summary>Амортизации.</summary>
    Depreciation = 11,
    /// <summary>Данъчни облекчения и пренасяне на загуби.</summary>
    TaxReliefAndLosses = 12,
    /// <summary>SAF-T и изисквания на НАП.</summary>
    SaftAndNra = 13,
    /// <summary>Други актове, влияещи върху счетоводството и ТРЗ.</summary>
    Other = 14,
}

/// <summary>Modules of AccAIWeB that a normative change can affect.</summary>
public enum AppModule
{
    Vat = 1,
    CorporateTax = 2,
    Payroll = 3,
    Hr = 4,
    Accounting = 5,
    FixedAssets = 6,
    Saft = 7,
    PersonalIncomeTax = 8,
    FiscalDevices = 9,
    Closing = 10,
}

/// <summary>Lifecycle of a rule version and of a change proposal. Nothing is ever deleted; a version only changes status.</summary>
public enum RegulatoryApprovalStatus
{
    /// <summary>Prepared by the system (parser or AI), not yet sent for approval.</summary>
    Draft = 0,
    /// <summary>Waiting for a responsible person.</summary>
    PendingApproval = 1,
    /// <summary>Uncertain: no verified source, unclear legal basis, unknown effective date, conflicting sources or failed checks.</summary>
    NeedsLegalReview = 2,
    /// <summary>Approved by a responsible person; becomes active on its activation date.</summary>
    Approved = 3,
    /// <summary>Used by calculations for the periods it covers.</summary>
    Active = 4,
    /// <summary>Refused by a responsible person.</summary>
    Rejected = 5,
    /// <summary>Approved with an activation date in the future; becomes Active on that date after the checks run again.</summary>
    Scheduled = 8,
    /// <summary>Replaced by a newer version for the same period.</summary>
    Superseded = 6,
    /// <summary>Withdrawn by a rollback to a previous version.</summary>
    RolledBack = 7,
}

/// <summary>Two kinds of updates: a new value of a parameter, or a change in the program logic.</summary>
public enum RegulatoryChangeKind
{
    /// <summary>A. Minimum wage, thresholds, rates, deadlines, percentages: a new rule version after approval.</summary>
    Parameter = 1,
    /// <summary>B. A new algorithm or format: a technical proposal in a separate branch / pull request, never deployed by the system.</summary>
    Logic = 2,
}

public enum RegulatorySourceKind
{
    StateGazetteMaterial = 1,
    StateGazetteIssuePdf = 2,
    StateGazetteRss = 3,
    Nra = 4,
    Nssi = 5,
    Minfin = 6,
    EurLex = 7,
    Manual = 8,
}

public enum RegulatoryDocumentStatus
{
    Downloaded = 0,
    TextExtracted = 1,
    /// <summary>
    /// No text could be extracted automatically (a PDF without a text layer and no OCR engine configured). The original is
    /// kept and shown; the document is not "analysed" and nothing is concluded about it until a person reviews it or OCR runs.
    /// </summary>
    NeedsManualReview = 2,
    /// <summary>The file could not be read (broken PDF, empty or invalid text).</summary>
    Corrupt = 3,
    Analyzed = 4,
    /// <summary>Not relevant to accounting or payroll.</summary>
    NotRelevant = 5,
    /// <summary>The same act was already archived from another place.</summary>
    DuplicateAct = 6,
}

public enum TextExtractionMethod
{
    None = 0,
    Html = 1,
    PdfText = 2,
    Ocr = 3,
    PlainText = 4,
}

public enum MonitorRunStatus
{
    Running = 0,
    Succeeded = 1,
    /// <summary>Some sources failed; what could be checked was checked.</summary>
    PartiallyFailed = 2,
    Failed = 3,
}

public enum FindingKind
{
    Amended = 1,
    Added = 2,
    Repealed = 3,
    EffectiveDate = 4,
    Transitional = 5,
    Exception = 6,
    Parameter = 7,
    ActIdentity = 8,
}

/// <summary>Whether an extracted statement was found word for word in the original document.</summary>
public enum FindingVerification
{
    /// <summary>Not checked yet.</summary>
    Unverified = 0,
    /// <summary>The excerpt was found in the original text on the stated page.</summary>
    FoundInSource = 1,
    /// <summary>The excerpt is not in the original: the finding is discarded and never used for a rule.</summary>
    NotFoundInSource = 2,
    /// <summary>A responsible person compared it with the original.</summary>
    ConfirmedByReviewer = 3,
}

public enum AnalysisStatus
{
    Succeeded = 1,
    /// <summary>The file is broken or its text is invalid.</summary>
    Failed = 2,
    NeedsLegalReview = 3,
    /// <summary>No extractable text (no OCR): not analysed, no conclusion drawn; a person must read the original.</summary>
    NeedsManualReview = 4,
}

/// <summary>Whether an official source could be reached at its last check. Unavailable never means "no changes".</summary>
public enum RegulatorySourceStatus
{
    NotCheckedYet = 0,
    Available = 1,
    SourceUnavailable = 2,
}

/// <summary>How a watched page is used.</summary>
public enum WatchMode
{
    /// <summary>The page is archived and a change of its content is reported.</summary>
    Content = 0,
    /// <summary>Only whether the source answers is recorded (for home pages that change every day).</summary>
    Reachability = 1,
}
