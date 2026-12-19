namespace AccAI.Data.Ai;

/// <summary>
/// A normative rule the assistant may cite as law in force: approved by a responsible person, from a verified official
/// source, with its version, effective dates and the exact article and paragraph.
/// </summary>
public sealed record VerifiedLegalRule(
    string RuleCode,
    string RuleName,
    string Area,
    decimal Value,
    string Unit,
    DateOnly ValidFrom,
    DateOnly? ValidTo,
    string LegalAct,
    string LegalArticle,
    string LegalParagraph,
    string GazetteIssue,
    string SourceUrl,
    int Version,
    string Status);

/// <summary>
/// What the assistant knows about the law: only rules that the Regulatory Intelligence Center has approved.
/// Drafts, proposals, rules waiting for approval or legal review, rejected and rolled-back versions are never returned.
/// </summary>
public interface IRegulatoryKnowledge
{
    /// <summary>True when a rule store is connected (even if it has no rules yet).</summary>
    bool IsConnected { get; }

    /// <summary>Rules in force on <paramref name="asOf"/> that match the text (code, name, act or area). Empty when none are verified.</summary>
    Task<IReadOnlyList<VerifiedLegalRule>> FindAsync(string? query, DateOnly asOf, CancellationToken ct = default);
}

/// <summary>Used until the Regulatory Intelligence Center is installed: there are no verified rules, and the assistant says so.</summary>
public sealed class NoRegulatoryKnowledge : IRegulatoryKnowledge
{
    public static readonly NoRegulatoryKnowledge Instance = new();
    public bool IsConnected => false;
    public Task<IReadOnlyList<VerifiedLegalRule>> FindAsync(string? query, DateOnly asOf, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<VerifiedLegalRule>>([]);
}

/// <summary>
/// The gate every rule store must pass its rules through. Status names follow the Regulatory Intelligence Center's
/// RegulatoryApprovalStatus: only Approved, Active and Scheduled versions with a verified source, whose period covers
/// the date, count as law. Everything else (Draft, PendingApproval, NeedsLegalReview, Rejected, Superseded, RolledBack)
/// is a proposal at most.
/// </summary>
public static class RegulatoryGate
{
    private static readonly HashSet<string> Usable = new(StringComparer.OrdinalIgnoreCase) { "Approved", "Active", "Scheduled" };

    public static bool IsUsable(string status, bool sourceVerified, DateOnly validFrom, DateOnly? validTo, DateOnly? activationDate, DateOnly asOf) =>
        Usable.Contains(status) && sourceVerified && validFrom <= asOf && (validTo is null || validTo >= asOf)
        && (activationDate is null || activationDate <= asOf);

    public static IReadOnlyList<VerifiedLegalRule> Match(IEnumerable<VerifiedLegalRule> rules, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return rules.ToList();
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return rules.Where(r => words.Any(w =>
            $"{r.RuleCode} {r.RuleName} {r.Area} {r.LegalAct} {r.LegalArticle}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
    }
}

/// <summary>A fixed list of rules, filtered through <see cref="RegulatoryGate"/>. For tests and for an adapter that loads rules itself.</summary>
public sealed class StaticRegulatoryKnowledge(IEnumerable<(VerifiedLegalRule Rule, bool SourceVerified, DateOnly? ActivationDate)> rules) : IRegulatoryKnowledge
{
    private readonly List<(VerifiedLegalRule Rule, bool SourceVerified, DateOnly? ActivationDate)> _rules = rules.ToList();

    public bool IsConnected => true;

    public Task<IReadOnlyList<VerifiedLegalRule>> FindAsync(string? query, DateOnly asOf, CancellationToken ct = default) =>
        Task.FromResult(RegulatoryGate.Match(
            _rules.Where(r => RegulatoryGate.IsUsable(r.Rule.Status, r.SourceVerified, r.Rule.ValidFrom, r.Rule.ValidTo, r.ActivationDate, asOf))
                  .Select(r => r.Rule), query));
}
