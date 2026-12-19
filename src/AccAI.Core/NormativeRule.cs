namespace AccAI.Core;

/// <summary>Whether a normative value was read in the official text or only in secondary sources.</summary>
public enum NormativeConfirmation
{
    /// <summary>Read in the official State Gazette text (dv.parliament.bg).</summary>
    OfficialText,
    /// <summary>Confirmed by at least two independent secondary sources; official text not read.</summary>
    SecondarySources,
    /// <summary>Checked by the responsible person against the official State Gazette publication and confirmed in writing.</summary>
    ConfirmedByResponsiblePerson,
}

/// <summary>A statutory rule with its source, so the UI and audit report can show where a value comes from.</summary>
public sealed record NormativeRule(
    string Name,
    decimal? Amount,
    string Article,
    string Source,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    DateOnly LastVerified,
    NormativeConfirmation Confirmation,
    string? OpenQuestion = null);

/// <summary>State of a regulatory question that AccAI cannot settle on its own.</summary>
public enum RegulatoryQuestionStatus
{
    /// <summary>The official NAP document that settles it was not available or does not settle it; ask NAP.</summary>
    NeedsNRAClarification,
    /// <summary>The legal basis is unclear; a person responsible for legal compliance must decide.</summary>
    NeedsLegalReview,
    /// <summary>Settled from an official source or by the responsible person.</summary>
    Resolved,
}

/// <summary>An open regulatory question with what was checked, so the behaviour of the program can be traced to it.</summary>
public sealed record RegulatoryQuestion(
    string Code,
    string Title,
    RegulatoryQuestionStatus Status,
    string Finding,
    string Behaviour,
    string OfficialBasis,
    DateOnly LastChecked);
