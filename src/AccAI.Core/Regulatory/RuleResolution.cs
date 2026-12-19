namespace AccAI.Core.Regulatory;

/// <summary>Picks the rule version that applies to a date. Pure, so calculations and tests share it.</summary>
public static class RuleResolution
{
    /// <summary>
    /// The active version with the highest version number whose period covers the date, or null. A version approved
    /// later for a later period never changes the value for earlier periods, because its period does not cover them.
    /// </summary>
    public static RegulatoryRule? Resolve(IEnumerable<RegulatoryRule> versions, string code, DateOnly date) =>
        versions
            .Where(r => r.RuleCode == code && r.ApprovalStatus == RegulatoryApprovalStatus.Active &&
                        r.ValidFrom <= date && (r.ValidTo == null || r.ValidTo >= date))
            .OrderByDescending(r => r.Version)
            .FirstOrDefault();
}

/// <summary>The inputs the guard needs about one rule version, gathered by the service from the database.</summary>
public sealed record ActivationContext(
    RegulatoryRule Rule,
    /// <summary>The archived original whose SHA-256 equals the rule's SourceHash, if any, and whether it could be read.</summary>
    bool SourceDocumentVerified,
    /// <summary>The proposal's finding was found word for word in the original or confirmed by a reviewer.</summary>
    bool FindingVerified,
    /// <summary>Other pending or approved versions for the same code and an overlapping period with a different value.</summary>
    IReadOnlyList<RegulatoryRule> ConflictingVersions,
    /// <summary>For a logic change: unit, integration, compatibility, build and diff review all done.</summary>
    bool ChecksPassed,
    IReadOnlyList<string> CheckFailures);

/// <summary>
/// Refuses to activate a change when anything is uncertain. The answer is a list of reasons; empty means the change
/// may be activated. AI confidence is never one of the inputs: it is not a substitute for legal review.
/// </summary>
public static class ActivationGuard
{
    public static List<string> Check(ActivationContext c)
    {
        var r = c.Rule;
        var reasons = new List<string>();
        if (string.IsNullOrWhiteSpace(r.SourceUrl) || string.IsNullOrWhiteSpace(r.SourceHash) || !c.SourceDocumentVerified)
            reasons.Add("Няма проверен оригинален източник (архивиран документ със съвпадащ SHA-256).");
        if (!c.FindingVerified)
            reasons.Add("Стойността не е открита дословно в оригиналния текст и не е потвърдена от проверяващ.");
        if (r.ValidFrom == default)
            reasons.Add("Не е установена датата на влизане в сила.");
        if (r.ValidTo is DateOnly to && to < r.ValidFrom)
            reasons.Add("Крайната дата на периода е преди началната.");
        if (string.IsNullOrWhiteSpace(r.LegalAct) || string.IsNullOrWhiteSpace(r.LegalArticle))
            reasons.Add("Правното основание е неясно (липсва акт или член).");
        if (c.ConflictingVersions.Count > 0)
            reasons.Add("Има противоречиви източници: " + string.Join("; ", c.ConflictingVersions.Select(v =>
                $"{v.RuleCode} v{v.Version} = {v.Value} {v.Unit} ({v.SourceUrl})")));
        if (!c.ChecksPassed)
            reasons.Add("Проверките не преминават: " + string.Join("; ", c.CheckFailures));
        if (string.IsNullOrWhiteSpace(r.ApprovedBy) || r.ApprovedAt is null)
            reasons.Add("Няма одобрение от отговорно лице.");
        else if (string.Equals(r.ApprovedBy, r.CreatedBy, StringComparison.OrdinalIgnoreCase))
            reasons.Add("Одобряващият не може да е лицето, което е подготвило промяната.");
        return reasons;
    }

    /// <summary>
    /// Automatic sanity checks for a parameter value (the "tests" of a type A change): positive, same unit as the
    /// previous version, and not more than 50 % away from it. A larger jump is not refused as wrong, it goes to legal review.
    /// </summary>
    public static List<string> ParameterChecks(RegulatoryRule proposed, RegulatoryRule? previous)
    {
        var failures = new List<string>();
        if (proposed.Value <= 0 && !(proposed.Unit == "%" && proposed.Value == 0))
            failures.Add("Стойността трябва да е положителна.");
        if (proposed.Unit == "%" && proposed.Value > 100)
            failures.Add("Процент над 100.");
        if (RuleCatalog.Find(proposed.RuleCode) is { } def && def.Unit != proposed.Unit)
            failures.Add($"Мерната единица {proposed.Unit} не съвпада с каталога ({def.Unit}).");
        if (previous is not null)
        {
            if (previous.Unit != proposed.Unit) failures.Add($"Мерната единица се различава от предходната версия ({previous.Unit}).");
            if (previous.Value > 0 && Math.Abs(proposed.Value - previous.Value) / previous.Value > 0.5m)
                failures.Add($"Промяна с над 50 % спрямо предходната версия ({previous.Value} → {proposed.Value}).");
        }
        return failures;
    }
}
