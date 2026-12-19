using AccAI.Core.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Ai;

/// <summary>
/// The assistant's view of the Regulatory Intelligence Center: the same rule versions the calculations use
/// (status Active, period covering the date, highest version per code), and only when a responsible person approved
/// them and the archived source is recorded. Everything else in the center stays a proposal and is never returned.
/// The rules are shared law, not office data, so no office's books are read.
/// </summary>
public sealed class RegulatoryRuleKnowledge(Func<AccAIDbContext> createDb) : IRegulatoryKnowledge
{
    public bool IsConnected => true;

    public async Task<IReadOnlyList<VerifiedLegalRule>> FindAsync(string? query, DateOnly asOf, CancellationToken ct = default)
    {
        await using var db = createDb();
        var rows = await db.RegulatoryRules.AsNoTracking()
            .Where(r => r.ApprovalStatus == RegulatoryApprovalStatus.Active && r.ValidFrom <= asOf && (r.ValidTo == null || r.ValidTo >= asOf))
            .ToListAsync(ct);
        var usable = rows
            .GroupBy(r => r.RuleCode)
            .Select(g => RuleResolution.Resolve(g, g.Key, asOf))
            .OfType<RegulatoryRule>()
            .Where(r => RegulatoryGate.IsUsable(r.ApprovalStatus.ToString(), IsSourceVerified(r), r.ValidFrom, r.ValidTo, r.ActivationDate, asOf))
            .OrderBy(r => r.RuleCode, StringComparer.Ordinal)
            .Select(r => new VerifiedLegalRule(r.RuleCode, r.RuleName, r.Category.ToString(), r.Value, r.Unit, r.ValidFrom, r.ValidTo,
                r.LegalAct, r.LegalArticle, r.LegalParagraph, r.GazetteIssue, r.SourceUrl, r.Version, r.ApprovalStatus.ToString()));
        return RegulatoryGate.Match(usable, query);
    }

    /// <summary>Approved by a person, with an official source and the archived original's hash.</summary>
    private static bool IsSourceVerified(RegulatoryRule r) =>
        !string.IsNullOrWhiteSpace(r.SourceUrl) && !string.IsNullOrWhiteSpace(r.SourceHash)
        && !string.IsNullOrWhiteSpace(r.ApprovedBy) && r.ApprovedAt != null;
}
