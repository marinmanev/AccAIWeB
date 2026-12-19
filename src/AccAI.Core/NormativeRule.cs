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
