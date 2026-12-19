using System.Text.Json;
using AccAI.Core.Payroll;
using AccAI.Core.Regulatory;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

/// <summary>A new value for a rule, as prepared from a document or entered by a responsible person.</summary>
public sealed record RuleDraft(
    string RuleCode, decimal Value, string Unit, DateOnly ValidFrom, DateOnly? ValidTo,
    string LegalAct, string LegalArticle, string LegalParagraph, string SourceUrl, string? SourceHash,
    DateOnly? PublishedAt = null, string GazetteIssue = "", string? RuleName = null, RegulatoryArea? Category = null);

/// <summary>One normative value used by a calculation, with where it came from.</summary>
public sealed record UsedRule(string Code, int? RuleId, int? Version, decimal Value, string Unit, string Source, string? SourceHash);

/// <summary>Payroll rates for a date and the exact rule versions behind them.</summary>
public sealed record ResolvedPayrollRates(PayrollRates Rates, MinimumWage MinimumWage, IReadOnlyList<UsedRule> Used)
{
    /// <summary>What the payroll run stores: period, versions, values and source ids.</summary>
    public string ToBasisJson(int year, int month, object? nomenclature = null) => JsonSerializer.Serialize(new
    {
        period = $"{year:D4}-{month:D2}",
        calculatedAtUtc = DateTime.UtcNow,
        rules = Used.Select(u => new { code = u.Code, ruleId = u.RuleId, version = u.Version, value = u.Value, unit = u.Unit, source = u.Source, sourceHash = u.SourceHash }),
        nomenclature,
    }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}

/// <summary>
/// The versioned store of normative parameters. Versions are never edited or deleted. A version becomes active only
/// after a person approves it and every check in <see cref="ActivationGuard"/> passes; otherwise it goes to legal review.
/// </summary>
public sealed class RegulatoryRuleEngine(AccAIDbContext db, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    private static readonly RegulatoryApprovalStatus[] Candidate =
        [RegulatoryApprovalStatus.Draft, RegulatoryApprovalStatus.PendingApproval, RegulatoryApprovalStatus.NeedsLegalReview, RegulatoryApprovalStatus.Approved, RegulatoryApprovalStatus.Scheduled];

    /// <summary>Loads the verified static tables as the first versions, once. Returns how many rows were added.</summary>
    public async Task<int> SeedBaselineAsync(CancellationToken ct = default)
    {
        if (await db.RegulatoryRules.AnyAsync(ct)) return 0;
        var rows = RuleCatalog.Baseline(Now);
        db.RegulatoryRules.AddRange(rows);
        await RegulatoryJournal.AddAsync(db, RuleCatalog.BaselineActor, "BaselineLoaded", nameof(RegulatoryRule), "*",
            new { count = rows.Count, codes = rows.Select(r => r.RuleCode).Distinct() }, ct);
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    public async Task<RegulatoryRule?> ResolveAsync(string code, DateOnly date, CancellationToken ct = default)
    {
        var versions = await db.RegulatoryRules.AsNoTracking()
            .Where(r => r.RuleCode == code && r.ApprovalStatus == RegulatoryApprovalStatus.Active && r.ValidFrom <= date && (r.ValidTo == null || r.ValidTo >= date))
            .ToListAsync(ct);
        return RuleResolution.Resolve(versions, code, date);
    }

    /// <summary>
    /// The minimum wage for a date: the active rule version, else the verified static table. Throws
    /// <see cref="RegulatoryDataMissingException"/> when neither covers the date.
    /// </summary>
    public async Task<(MinimumWage Wage, List<UsedRule> Used)> MinimumWageForAsync(DateOnly date, CancellationToken ct = default)
    {
        var monthly = await ResolveAsync(RuleCatalog.MinimumWageMonthly, date, ct);
        if (monthly is null)
        {
            var w = MinimumWage.For(date);
            return (w, [new UsedRule(RuleCatalog.MinimumWageMonthly, null, null, w.Monthly, "EUR", "Статична таблица MinimumWage: " + w.Source, null)]);
        }
        var hourly = await ResolveAsync(RuleCatalog.MinimumWageHourly, date, ct);
        var used = new List<UsedRule> { Used(monthly) };
        if (hourly is not null) used.Add(Used(hourly));
        return (new MinimumWage(monthly.ValidFrom, monthly.Value, hourly?.Value, Describe(monthly), DateOnly.FromDateTime(monthly.ApprovedAt ?? monthly.CreatedAt)), used);
    }

    /// <summary>
    /// Payroll rates for a date: every code from its active rule version, and the verified static table for codes
    /// without one. Outside the static table's period every code must have an active version, else the calculation stops.
    /// </summary>
    public async Task<ResolvedPayrollRates> PayrollRatesForAsync(DateOnly date, CancellationToken ct = default)
    {
        var codes = RuleCatalog.PayrollCodes.ToList();
        var active = await db.RegulatoryRules.AsNoTracking()
            .Where(r => codes.Contains(r.RuleCode) && r.ApprovalStatus == RegulatoryApprovalStatus.Active && r.ValidFrom <= date && (r.ValidTo == null || r.ValidTo >= date))
            .ToListAsync(ct);
        PayrollRates? baseline = null;
        try { baseline = PayrollRates.For(date); } catch (RegulatoryDataMissingException) { }

        var missing = codes.Where(c => RuleResolution.Resolve(active, c, date) is null).ToList();
        if (baseline is null && missing.Count > 0)
            throw new RegulatoryDataMissingException(
                $"Няма потвърдени осигурителни ставки и максимален осигурителен доход за {date:MM.yyyy} г. Липсват активни нормативни правила: {string.Join(", ", missing)}. " +
                "Изчислението е спряно, за да не се използват остарели стойности; одобрете новите правила в Regulatory Intelligence Center.");

        var rates = baseline ?? PayrollRates.All[^1] with { ValidFrom = date, Source = "" };
        var used = new List<UsedRule>();
        var sources = new List<string>();
        foreach (var code in codes)
        {
            if (RuleResolution.Resolve(active, code, date) is { } rule)
            {
                rates = RuleCatalog.WithPayrollValue(rates, code, rule.Value);
                used.Add(Used(rule));
                sources.Add($"{code} v{rule.Version}: {Describe(rule)}");
            }
            else used.Add(new UsedRule(code, null, null, RuleCatalog.PayrollValue(baseline!, code), RuleCatalog.Find(code)!.Unit, "Статична таблица PayrollRates: " + baseline!.Source, null));
        }
        var (wage, wageUsed) = await MinimumWageForAsync(date, ct);
        used.AddRange(wageUsed);
        rates = rates with
        {
            MinimumWage = wage.Monthly,
            Source = active.Count == 0 && baseline is not null ? baseline.Source : string.Join("; ", sources.Distinct()) + (baseline is null ? "" : "; останалото: " + baseline.Source),
        };
        return new ResolvedPayrollRates(rates, wage, used);
    }

    private static UsedRule Used(RegulatoryRule r) => new(r.RuleCode, r.Id, r.Version, r.Value, r.Unit, Describe(r), r.SourceHash);

    private static string Describe(RegulatoryRule r) =>
        string.Join(", ", new[] { r.LegalAct, r.LegalArticle, r.GazetteIssue, r.SourceUrl }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());

    /// <summary>Creates a new version (never edits an existing one) and evaluates it. It is not active until approved.</summary>
    public async Task<RegulatoryRule> ProposeVersionAsync(RuleDraft d, string actor, int? proposalId = null, CancellationToken ct = default)
    {
        var def = RuleCatalog.Find(d.RuleCode);
        if (def is null && (d.RuleName is null || d.Category is null))
            throw new ValidationFailedException([$"Неизвестен код на правило {d.RuleCode}: посочете наименование и категория."]);
        var last = await db.RegulatoryRules.Where(r => r.RuleCode == d.RuleCode).MaxAsync(r => (int?)r.Version, ct) ?? 0;
        var previous = await ResolveAsync(d.RuleCode, d.ValidFrom, ct);
        var rule = new RegulatoryRule
        {
            RuleCode = d.RuleCode, RuleName = d.RuleName ?? def!.Name, Category = d.Category ?? def!.Area, Value = d.Value, Unit = d.Unit,
            ValidFrom = d.ValidFrom, ValidTo = d.ValidTo, PublishedAt = d.PublishedAt, GazetteIssue = d.GazetteIssue,
            LegalAct = d.LegalAct, LegalArticle = d.LegalArticle, LegalParagraph = d.LegalParagraph, SourceUrl = d.SourceUrl, SourceHash = d.SourceHash,
            Version = last + 1, CreatedBy = actor, CreatedAt = Now, ProposalId = proposalId, PreviousVersionId = previous?.Id,
            ApprovalStatus = RegulatoryApprovalStatus.PendingApproval,
            Confirmation = d.SourceHash is null ? "Без архивиран оригинал" : "Официален текст (архивиран, SHA-256)",
        };
        db.RegulatoryRules.Add(rule);
        await db.SaveChangesAsync(ct);

        var reasons = await ReviewReasonsAsync(rule, reviewerConfirmedSource: false, ct);
        if (reasons.Count > 0)
        {
            rule.ApprovalStatus = RegulatoryApprovalStatus.NeedsLegalReview;
            rule.StatusReason = string.Join(" ", reasons);
        }
        await RegulatoryJournal.AddAsync(db, actor, "RuleVersionProposed", nameof(RegulatoryRule), rule.Id,
            new { rule.RuleCode, rule.Version, rule.Value, rule.Unit, rule.ValidFrom, rule.ValidTo, rule.SourceUrl, rule.SourceHash, status = rule.ApprovalStatus.ToString(), reasons }, ct);
        await db.SaveChangesAsync(ct);
        return rule;
    }

    /// <summary>Everything that would stop activation, except the approval itself.</summary>
    public async Task<List<string>> ReviewReasonsAsync(RegulatoryRule rule, bool reviewerConfirmedSource, CancellationToken ct = default)
    {
        var context = await ContextAsync(rule, reviewerConfirmedSource, ct);
        return ActivationGuard.Check(context with { Rule = WithPretendApproval(rule) });
    }

    private static RegulatoryRule WithPretendApproval(RegulatoryRule r) => new()
    {
        RuleCode = r.RuleCode, Value = r.Value, Unit = r.Unit, ValidFrom = r.ValidFrom, ValidTo = r.ValidTo, LegalAct = r.LegalAct,
        LegalArticle = r.LegalArticle, SourceUrl = r.SourceUrl, SourceHash = r.SourceHash, CreatedBy = r.CreatedBy,
        ApprovedBy = "\u0000review", ApprovedAt = DateTime.UnixEpoch, Version = r.Version,
    };

    private async Task<ActivationContext> ContextAsync(RegulatoryRule rule, bool reviewerConfirmedSource, CancellationToken ct)
    {
        // Verified source: an archived original with the same SHA-256 that came from an official host, or a file added
        // by hand that another responsible person has compared with the official publication.
        var sourceOk = rule.SourceHash is not null && await db.RegulatoryDocuments.AnyAsync(d =>
            d.Sha256 == rule.SourceHash && (d.SourceKind != RegulatorySourceKind.Manual || d.SourceVerifiedAt != null) &&
            d.Status != RegulatoryDocumentStatus.Corrupt && d.Status != RegulatoryDocumentStatus.NeedsManualReview, ct);

        var findingOk = reviewerConfirmedSource;
        if (!findingOk && rule.ProposalId is int pid)
        {
            var analysisId = await db.RegulatoryChangeProposals.Where(p => p.Id == pid).Select(p => p.AnalysisId).FirstOrDefaultAsync(ct);
            findingOk = analysisId is not null && await db.RegulatoryFindings.AnyAsync(f =>
                f.AnalysisId == analysisId && f.RuleCode == rule.RuleCode && f.Value == rule.Value &&
                (f.Verification == FindingVerification.FoundInSource || f.Verification == FindingVerification.ConfirmedByReviewer), ct);
        }

        var end = rule.ValidTo ?? DateOnly.MaxValue;
        var conflicts = (await db.RegulatoryRules.AsNoTracking()
                .Where(r => r.RuleCode == rule.RuleCode && r.Id != rule.Id && Candidate.Contains(r.ApprovalStatus) && r.Value != rule.Value)
                .ToListAsync(ct))
            .Where(r => r.ValidFrom <= end && (r.ValidTo ?? DateOnly.MaxValue) >= rule.ValidFrom)
            .ToList();

        var previous = rule.PreviousVersionId is int prev ? await db.RegulatoryRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == prev, ct) : null;
        var failures = ActivationGuard.ParameterChecks(rule, previous);
        return new ActivationContext(rule, sourceOk, findingOk, conflicts, failures.Count == 0, failures);
    }

    /// <summary>
    /// Approves a version. When every check passes it becomes active now, or on <paramref name="activationDate"/>.
    /// When anything is uncertain it goes to NeedsLegalReview and the reasons are returned as an error.
    /// </summary>
    public async Task<RegulatoryRule> ApproveAsync(int ruleId, string approver, DateOnly? activationDate = null, bool reviewerConfirmedSource = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(approver)) throw new ValidationFailedException(["Посочете одобряващото лице."]);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rule = await db.RegulatoryRules.SingleAsync(r => r.Id == ruleId, ct);
        if (rule.ApprovalStatus is not (RegulatoryApprovalStatus.PendingApproval or RegulatoryApprovalStatus.NeedsLegalReview or RegulatoryApprovalStatus.Draft))
            throw new ValidationFailedException([$"Версията е в статус {rule.ApprovalStatus} и не може да бъде одобрена."]);

        if (reviewerConfirmedSource) await ConfirmFindingsAsync(rule, approver, ct);
        rule.ApprovedBy = approver;
        rule.ApprovedAt = Now;
        var reasons = ActivationGuard.Check(await ContextAsync(rule, reviewerConfirmedSource, ct));
        if (reasons.Count > 0)
        {
            rule.ApprovedBy = null;
            rule.ApprovedAt = null;
            rule.ApprovalStatus = RegulatoryApprovalStatus.NeedsLegalReview;
            rule.StatusReason = string.Join(" ", reasons);
            await RegulatoryJournal.AddAsync(db, approver, "ApprovalRefused", nameof(RegulatoryRule), rule.Id, new { rule.RuleCode, rule.Version, reasons }, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            throw new ValidationFailedException(reasons);
        }

        rule.ActivationDate = activationDate;
        rule.StatusReason = null;
        rule.ApprovalStatus = activationDate is DateOnly later && later > Today ? RegulatoryApprovalStatus.Scheduled : RegulatoryApprovalStatus.Approved;
        await RegulatoryJournal.AddAsync(db, approver, "RuleVersionApproved", nameof(RegulatoryRule), rule.Id,
            new { rule.RuleCode, rule.Version, rule.Value, rule.ValidFrom, activationDate, reviewerConfirmedSource }, ct);
        if (activationDate is null || activationDate <= Today) await ActivateAsync(rule, approver, ct);
        await SyncProposalAsync(rule, approver, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return rule;
    }

    private async Task ConfirmFindingsAsync(RegulatoryRule rule, string reviewer, CancellationToken ct)
    {
        if (rule.ProposalId is not int pid) return;
        var analysisId = await db.RegulatoryChangeProposals.Where(p => p.Id == pid).Select(p => p.AnalysisId).FirstOrDefaultAsync(ct);
        var findings = await db.RegulatoryFindings.Where(f => f.AnalysisId == analysisId && f.RuleCode == rule.RuleCode && f.Value == rule.Value &&
                                                              f.Verification != FindingVerification.NotFoundInSource).ToListAsync(ct);
        foreach (var f in findings) f.Verification = FindingVerification.ConfirmedByReviewer;
        if (findings.Count > 0)
            await RegulatoryJournal.AddAsync(db, reviewer, "FindingsConfirmed", nameof(RegulatoryFinding), string.Join(",", findings.Select(f => f.Id)), null, ct);
    }

    private async Task ActivateAsync(RegulatoryRule rule, string actor, CancellationToken ct)
    {
        rule.ApprovalStatus = RegulatoryApprovalStatus.Active;
        rule.ActivatedAt = Now;
        // A version for exactly the same period replaces the older one; versions for other periods stay untouched.
        var older = await db.RegulatoryRules.Where(r => r.RuleCode == rule.RuleCode && r.Id != rule.Id && r.Version < rule.Version &&
                                                        r.ApprovalStatus == RegulatoryApprovalStatus.Active && r.ValidFrom == rule.ValidFrom).ToListAsync(ct);
        foreach (var o in older)
        {
            o.ApprovalStatus = RegulatoryApprovalStatus.Superseded;
            o.StatusReason = $"Заменена от версия {rule.Version}.";
        }
        await RegulatoryJournal.AddAsync(db, actor, "RuleVersionActivated", nameof(RegulatoryRule), rule.Id,
            new { rule.RuleCode, rule.Version, rule.Value, rule.ValidFrom, rule.ValidTo, superseded = older.Select(o => o.Version) }, ct);
    }

    private async Task SyncProposalAsync(RegulatoryRule rule, string actor, CancellationToken ct)
    {
        if (rule.ProposalId is not int pid) return;
        var p = await db.RegulatoryChangeProposals.SingleAsync(x => x.Id == pid, ct);
        p.Status = rule.ApprovalStatus;
        p.DecidedBy = actor;
        p.DecidedAt = Now;
        p.ScheduledActivation = rule.ActivationDate;
    }

    public async Task RejectAsync(int ruleId, string actor, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationFailedException(["Посочете причина за отхвърлянето."]);
        var rule = await db.RegulatoryRules.SingleAsync(r => r.Id == ruleId, ct);
        if (rule.ApprovalStatus is RegulatoryApprovalStatus.Active or RegulatoryApprovalStatus.Superseded or RegulatoryApprovalStatus.RolledBack or RegulatoryApprovalStatus.Rejected)
            throw new ValidationFailedException([$"Версия в статус {rule.ApprovalStatus} не може да бъде отхвърлена. За активна версия използвайте връщане към предишна."]);
        rule.ApprovalStatus = RegulatoryApprovalStatus.Rejected;
        rule.StatusReason = reason.Trim();
        if (rule.ProposalId is int pid)
        {
            var p = await db.RegulatoryChangeProposals.SingleAsync(x => x.Id == pid, ct);
            p.Status = RegulatoryApprovalStatus.Rejected;
            p.DecidedBy = actor;
            p.DecidedAt = Now;
            p.DecisionNote = reason.Trim();
        }
        await RegulatoryJournal.AddAsync(db, actor, "RuleVersionRejected", nameof(RegulatoryRule), rule.Id, new { rule.RuleCode, rule.Version, reason }, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Sets or moves the activation date of an approved version (Насрочи активиране).</summary>
    public async Task ScheduleAsync(int ruleId, string actor, DateOnly activationDate, CancellationToken ct = default)
    {
        var rule = await db.RegulatoryRules.SingleAsync(r => r.Id == ruleId, ct);
        if (rule.ApprovalStatus is not (RegulatoryApprovalStatus.Approved or RegulatoryApprovalStatus.Scheduled))
            throw new ValidationFailedException(["Само одобрена и още неактивна версия може да бъде насрочена."]);
        rule.ActivationDate = activationDate;
        rule.ApprovalStatus = activationDate > Today ? RegulatoryApprovalStatus.Scheduled : RegulatoryApprovalStatus.Approved;
        await RegulatoryJournal.AddAsync(db, actor, "ActivationScheduled", nameof(RegulatoryRule), rule.Id, new { rule.RuleCode, rule.Version, activationDate }, ct);
        await SyncProposalAsync(rule, actor, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Phase 7: activates approved versions whose activation date has come. Each is checked again; one that no longer
    /// passes goes to legal review instead. Returns the activated versions.
    /// </summary>
    public async Task<List<RegulatoryRule>> ActivateDueAsync(DateOnly today, string actor = "system:scheduler", CancellationToken ct = default)
    {
        var due = await db.RegulatoryRules.Where(r => (r.ApprovalStatus == RegulatoryApprovalStatus.Approved || r.ApprovalStatus == RegulatoryApprovalStatus.Scheduled) &&
                        (r.ActivationDate == null || r.ActivationDate <= today))
            .OrderBy(r => r.RuleCode).ThenBy(r => r.Version).ToListAsync(ct);
        var done = new List<RegulatoryRule>();
        foreach (var rule in due)
        {
            var confirmed = rule.ProposalId is int pid && await db.RegulatoryFindings.AnyAsync(f =>
                f.Verification == FindingVerification.ConfirmedByReviewer && f.RuleCode == rule.RuleCode &&
                db.RegulatoryChangeProposals.Any(p => p.Id == pid && p.AnalysisId == f.AnalysisId), ct);
            var reasons = ActivationGuard.Check(await ContextAsync(rule, confirmed || rule.ProposalId is null, ct));
            if (reasons.Count > 0)
            {
                rule.ApprovalStatus = RegulatoryApprovalStatus.NeedsLegalReview;
                rule.StatusReason = string.Join(" ", reasons);
                await RegulatoryJournal.AddAsync(db, actor, "ScheduledActivationRefused", nameof(RegulatoryRule), rule.Id, new { rule.RuleCode, rule.Version, reasons }, ct);
            }
            else
            {
                await ActivateAsync(rule, actor, ct);
                done.Add(rule);
            }
            await SyncProposalAsync(rule, actor, ct);
        }
        await db.SaveChangesAsync(ct);
        return done;
    }

    /// <summary>
    /// Returns to the previous version: the active version is marked RolledBack, and the version it replaced is
    /// restored as a new version (history stays linear, nothing is deleted). Needs a person and a reason.
    /// </summary>
    public async Task<RegulatoryRule?> RollbackAsync(int ruleId, string actor, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(reason))
            throw new ValidationFailedException(["Връщането към предишна версия изисква отговорно лице и причина."]);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var current = await db.RegulatoryRules.SingleAsync(r => r.Id == ruleId, ct);
        if (current.ApprovalStatus != RegulatoryApprovalStatus.Active)
            throw new ValidationFailedException(["Само активна версия може да бъде върната."]);
        current.ApprovalStatus = RegulatoryApprovalStatus.RolledBack;
        current.StatusReason = reason.Trim();

        var previous = await db.RegulatoryRules
            .Where(r => r.RuleCode == current.RuleCode && r.Version < current.Version && r.ValidFrom == current.ValidFrom &&
                        (r.ApprovalStatus == RegulatoryApprovalStatus.Superseded || r.Id == current.PreviousVersionId))
            .OrderByDescending(r => r.Version).FirstOrDefaultAsync(ct);
        RegulatoryRule? restored = null;
        if (previous is not null)
        {
            var last = await db.RegulatoryRules.Where(r => r.RuleCode == current.RuleCode).MaxAsync(r => r.Version, ct);
            restored = new RegulatoryRule
            {
                RuleCode = previous.RuleCode, RuleName = previous.RuleName, Category = previous.Category, Value = previous.Value, Unit = previous.Unit,
                ValidFrom = previous.ValidFrom, ValidTo = previous.ValidTo, PublishedAt = previous.PublishedAt, GazetteIssue = previous.GazetteIssue,
                LegalAct = previous.LegalAct, LegalArticle = previous.LegalArticle, LegalParagraph = previous.LegalParagraph,
                SourceUrl = previous.SourceUrl, SourceHash = previous.SourceHash, Confirmation = previous.Confirmation,
                Version = last + 1, CreatedBy = actor, CreatedAt = Now, PreviousVersionId = previous.Id,
                ApprovalStatus = RegulatoryApprovalStatus.Active, ApprovedBy = actor, ApprovedAt = Now, ActivatedAt = Now,
                StatusReason = $"Възстановена версия {previous.Version} след връщане на версия {current.Version}: {reason.Trim()}",
            };
            db.RegulatoryRules.Add(restored);
        }
        await db.SaveChangesAsync(ct);
        await RegulatoryJournal.AddAsync(db, actor, "RuleVersionRolledBack", nameof(RegulatoryRule), current.Id,
            new { current.RuleCode, rolledBack = current.Version, restoredFrom = previous?.Version, restoredAs = restored?.Version, reason }, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return restored;
    }
}
