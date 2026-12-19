using AccAI.Core.Regulatory;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

public sealed record RegulatoryDashboard(
    GazetteIssue? LastIssue,
    RegulatoryMonitorRun? LastRun,
    List<RegulatoryDocument> NewDocuments,
    List<RegulatoryAnalysis> Analyses,
    List<RegulatoryChangeProposal> OpenProposals,
    List<RegulatoryChangeProposal> DecidedProposals,
    List<RegulatoryRule> ActiveRules,
    List<RegulatoryRule> FutureRules,
    List<RegulatoryRule> PendingRules,
    List<RegulatoryJournalEntry> History,
    List<RegulatoryNotification> Notifications,
    List<RegulatoryMonitorRun> Runs,
    long? BrokenJournalEntry,
    List<RegulatorySourceState> Sources,
    List<RegulatoryDocument> ManualReview);

/// <summary>Everything the /admin/regulatory-center page reads and does. Each call uses its own short-lived context.</summary>
public sealed class RegulatoryCenterService(
    Func<string, AccAIDbContext> createDb,
    RegulatoryMonitor monitor,
    RegulatoryDocumentAnalyzer analyzer,
    RegulatoryDocumentStore store,
    IGazetteSource gazette,
    RegulatorySourceOptions sources,
    LogicChangePublisher? publisher = null,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    public async Task<RegulatoryDashboard> DashboardAsync(CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        var today = Today;
        var all = await db.RegulatoryRules.AsNoTracking().OrderBy(r => r.RuleCode).ThenBy(r => r.Version).ToListAsync(ct);
        var proposals = await db.RegulatoryChangeProposals.AsNoTracking().Include(p => p.AffectedModules).OrderByDescending(p => p.CreatedAt).Take(300).ToListAsync(ct);
        return new RegulatoryDashboard(
            await db.GazetteIssues.AsNoTracking().OrderByDescending(i => i.Year).ThenByDescending(i => i.Number).FirstOrDefaultAsync(ct),
            await db.RegulatoryMonitorRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct),
            await db.RegulatoryDocuments.AsNoTracking().OrderByDescending(d => d.DownloadedAt).Take(50)
                .Select(d => new RegulatoryDocument
                {
                    Id = d.Id, Title = d.Title, ActType = d.ActType, SourceUrl = d.SourceUrl, Sha256 = d.Sha256, Version = d.Version, Status = d.Status,
                    DownloadedAt = d.DownloadedAt, Areas = d.Areas, SourceKind = d.SourceKind, PreviousVersionId = d.PreviousVersionId, Error = d.Error,
                    GazetteIssueId = d.GazetteIssueId, PageCount = d.PageCount, ContentType = d.ContentType, ExtractionMethod = d.ExtractionMethod,
                    UploadedBy = d.UploadedBy, OriginalFileName = d.OriginalFileName, StatedPublishedOn = d.StatedPublishedOn, UploadNote = d.UploadNote,
                    SourceVerifiedBy = d.SourceVerifiedBy, SourceVerifiedAt = d.SourceVerifiedAt,
                }).ToListAsync(ct),
            await db.RegulatoryAnalyses.AsNoTracking().Include(a => a.Findings).OrderByDescending(a => a.CreatedAt).Take(30).ToListAsync(ct),
            proposals.Where(p => p.Status is RegulatoryApprovalStatus.Draft or RegulatoryApprovalStatus.PendingApproval or RegulatoryApprovalStatus.NeedsLegalReview).ToList(),
            proposals.Where(p => p.Status is RegulatoryApprovalStatus.Approved or RegulatoryApprovalStatus.Scheduled or RegulatoryApprovalStatus.Active or RegulatoryApprovalStatus.Rejected).ToList(),
            all.Where(r => r.ApprovalStatus == RegulatoryApprovalStatus.Active && r.ValidFrom <= today && (r.ValidTo == null || r.ValidTo >= today)).ToList(),
            all.Where(r => r.ApprovalStatus is RegulatoryApprovalStatus.Approved or RegulatoryApprovalStatus.Scheduled ||
                           (r.ApprovalStatus == RegulatoryApprovalStatus.Active && r.ValidFrom > today)).ToList(),
            all.Where(r => r.ApprovalStatus is RegulatoryApprovalStatus.PendingApproval or RegulatoryApprovalStatus.NeedsLegalReview or RegulatoryApprovalStatus.Draft).ToList(),
            await db.RegulatoryJournal.AsNoTracking().OrderByDescending(j => j.Id).Take(200).ToListAsync(ct),
            await db.RegulatoryNotifications.AsNoTracking().OrderByDescending(n => n.CreatedAt).Take(50).ToListAsync(ct),
            await db.RegulatoryMonitorRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).Take(20).ToListAsync(ct),
            await RegulatoryJournal.FirstBrokenEntryAsync(db, ct),
            await db.RegulatorySourceStates.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct),
            await db.RegulatoryDocuments.AsNoTracking().Where(d => d.Status == RegulatoryDocumentStatus.NeedsManualReview)
                .OrderByDescending(d => d.DownloadedAt).Take(100)
                .Select(d => new RegulatoryDocument
                {
                    Id = d.Id, Title = d.Title, SourceUrl = d.SourceUrl, Sha256 = d.Sha256, Status = d.Status, DownloadedAt = d.DownloadedAt,
                    SourceKind = d.SourceKind, Error = d.Error, PageCount = d.PageCount, UploadedBy = d.UploadedBy, OriginalFileName = d.OriginalFileName,
                }).ToListAsync(ct));
    }

    public async Task<List<RegulatoryRule>> RuleHistoryAsync(string code, CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        return await db.RegulatoryRules.AsNoTracking().Where(r => r.RuleCode == code).OrderByDescending(r => r.Version).ToListAsync(ct);
    }

    public Task<RegulatoryMonitorRun> CheckNowAsync(string actor, CancellationToken ct = default) => monitor.RunOnceAsync("Manual", actor, ct);

    public async Task<RegulatoryAnalysis> AnalyzeAsync(int documentId, string actor, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        return await analyzer.AnalyzeAsync(db, documentId, actor, ct);
    }

    /// <summary>Word diff between a document and its previous version (same material on the official site).</summary>
    public async Task<(RegulatoryDocument? Previous, RegulatoryDocument Current, List<DiffSegment> Diff)> CompareVersionsAsync(int documentId, int? otherId = null, CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        var current = await db.RegulatoryDocuments.AsNoTracking().SingleAsync(d => d.Id == documentId, ct);
        var previousId = otherId ?? current.PreviousVersionId;
        var previous = previousId is int pid ? await db.RegulatoryDocuments.AsNoTracking().SingleAsync(d => d.Id == pid, ct) : null;
        var diff = RedactionComparer.Compare(previous?.ExtractedText?.Replace('\f', '\n'), current.ExtractedText?.Replace('\f', '\n'));
        return (previous, current, diff);
    }

    public async Task<(byte[] Content, string ContentType, string FileName)> OriginalAsync(int documentId, CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        var d = await db.RegulatoryDocuments.AsNoTracking().SingleAsync(x => x.Id == documentId, ct);
        var bytes = await store.ReadVerifiedAsync(d.StoragePath, d.Sha256, ct);
        var pdf = DocumentTextExtractor.IsPdf(bytes, d.ContentType);
        return (bytes, pdf ? "application/pdf" : "text/plain; charset=utf-8", $"regulatory-{d.Id}-{d.Sha256[..12]}.{(pdf ? "pdf" : "html.txt")}");
    }

    public async Task<RegulatoryChangeProposal> ProposalAsync(int id, CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        return await db.RegulatoryChangeProposals.AsNoTracking().Include(p => p.AffectedModules).SingleAsync(p => p.Id == id, ct);
    }

    /// <summary>
    /// Approves a proposal. A parameter version is activated only through the rule engine's checks. A logic change is
    /// approved only with its PR and all checks done; merging and deployment stay with people.
    /// </summary>
    public async Task ApproveAsync(int proposalId, string approver, DateOnly? activationDate, bool reviewerConfirmedSource, CancellationToken ct = default)
    {
        await using var db = createDb(approver);
        var p = await db.RegulatoryChangeProposals.SingleAsync(x => x.Id == proposalId, ct);
        if (p.Kind == RegulatoryChangeKind.Parameter)
        {
            if (p.ProposedRuleId is not int ruleId)
                throw new ValidationFailedException(["Няма подготвена версия на правило (датата на влизане в сила не е установена). Създайте версията ръчно след правна проверка."]);
            await new RegulatoryRuleEngine(db, _clock).ApproveAsync(ruleId, approver, activationDate, reviewerConfirmedSource, ct);
            return;
        }
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(p.PullRequestUrl)) missing.Add("няма отделен клон / Pull Request");
        if (!p.UnitTestsPassed) missing.Add("unit тестовете не са потвърдени");
        if (!p.IntegrationTestsPassed) missing.Add("integration тестовете не са потвърдени");
        if (!p.BackwardCompatibilityChecked) missing.Add("обратната съвместимост не е проверена");
        if (!p.BuildPassed) missing.Add("build не е потвърден");
        if (!p.DiffReviewed) missing.Add("diff не е прегледан");
        if (string.Equals(p.CreatedBy, approver, StringComparison.OrdinalIgnoreCase)) missing.Add("одобряващият е подготвил промяната");
        if (missing.Count > 0) throw new ValidationFailedException(["Промяната в логиката не може да бъде одобрена: " + string.Join(", ", missing) + "."]);
        p.Status = RegulatoryApprovalStatus.Approved;
        p.DecidedBy = approver;
        p.DecidedAt = _clock.GetUtcNow().UtcDateTime;
        await RegulatoryJournal.AddAsync(db, approver, "LogicChangeApproved", nameof(RegulatoryChangeProposal), p.Id,
            new { p.PullRequestUrl, p.TestResults, note = "Одобрено за сливане от отговорно лице; публикуването в production остава ръчно." }, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task RejectAsync(int proposalId, string actor, string reason, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var p = await db.RegulatoryChangeProposals.SingleAsync(x => x.Id == proposalId, ct);
        if (p.Kind == RegulatoryChangeKind.Parameter && p.ProposedRuleId is int ruleId)
        {
            await new RegulatoryRuleEngine(db, _clock).RejectAsync(ruleId, actor, reason, ct);
            return;
        }
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationFailedException(["Посочете причина за отхвърлянето."]);
        p.Status = RegulatoryApprovalStatus.Rejected;
        p.DecidedBy = actor;
        p.DecidedAt = _clock.GetUtcNow().UtcDateTime;
        p.DecisionNote = reason.Trim();
        await RegulatoryJournal.AddAsync(db, actor, "ProposalRejected", nameof(RegulatoryChangeProposal), p.Id, new { reason }, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task ScheduleAsync(int proposalId, string actor, DateOnly date, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var p = await db.RegulatoryChangeProposals.SingleAsync(x => x.Id == proposalId, ct);
        if (p.ProposedRuleId is not int ruleId) throw new ValidationFailedException(["Само одобрена версия на параметър може да бъде насрочена."]);
        await new RegulatoryRuleEngine(db, _clock).ScheduleAsync(ruleId, actor, date, ct);
    }

    public async Task UpdateLogicChecksAsync(int proposalId, string actor, bool unit, bool integration, bool compatibility, bool build, bool diff, string? testResults, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var p = await db.RegulatoryChangeProposals.SingleAsync(x => x.Id == proposalId, ct);
        if (p.Kind != RegulatoryChangeKind.Logic) throw new ValidationFailedException(["Проверките се отбелязват само за промени в логиката."]);
        (p.UnitTestsPassed, p.IntegrationTestsPassed, p.BackwardCompatibilityChecked, p.BuildPassed, p.DiffReviewed) = (unit, integration, compatibility, build, diff);
        p.TestResults = testResults;
        await RegulatoryJournal.AddAsync(db, actor, "LogicChecksUpdated", nameof(RegulatoryChangeProposal), p.Id, new { unit, integration, compatibility, build, diff, testResults }, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<string> PublishLogicProposalAsync(int proposalId, string actor, CancellationToken ct = default)
    {
        if (publisher is null) throw new ValidationFailedException(["Публикуването в GitHub не е настроено."]);
        await using var db = createDb(actor);
        var p = await db.RegulatoryChangeProposals.Include(x => x.AffectedModules).SingleAsync(x => x.Id == proposalId, ct);
        if (!string.IsNullOrWhiteSpace(p.PullRequestUrl)) return p.PullRequestUrl;
        var doc = await db.RegulatoryDocuments.AsNoTracking().SingleAsync(d => d.Id == p.DocumentId, ct);
        var (branch, url) = await publisher.PublishAsync(p, doc, ct);
        p.BranchName = branch;
        p.PullRequestUrl = url;
        await RegulatoryJournal.AddAsync(db, actor, "LogicProposalPublished", nameof(RegulatoryChangeProposal), p.Id, new { branch, url }, ct);
        await db.SaveChangesAsync(ct);
        return url;
    }

    public async Task<RegulatoryRule?> RollbackAsync(int ruleId, string actor, string reason, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        return await new RegulatoryRuleEngine(db, _clock).RollbackAsync(ruleId, actor, reason, ct);
    }

    public async Task<RegulatoryRule> ApproveRuleAsync(int ruleId, string approver, DateOnly? activationDate, bool reviewerConfirmedSource, CancellationToken ct = default)
    {
        await using var db = createDb(approver);
        return await new RegulatoryRuleEngine(db, _clock).ApproveAsync(ruleId, approver, activationDate, reviewerConfirmedSource, ct);
    }

    /// <summary>Shipped nomenclature and normative-table datasets with their approval (registers new files first).</summary>
    public async Task<List<AccAI.Core.Nomenclatures.NomenclatureDataset>> NomenclaturesAsync(string actor, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var service = new NomenclatureService(db, _clock);
        await service.SyncAsync(ct);
        return await service.ListAsync(ct);
    }

    public async Task ApproveNomenclatureAsync(int id, string approver, bool confirmedOriginalHash, CancellationToken ct = default)
    {
        await using var db = createDb(approver);
        await new NomenclatureService(db, _clock).ApproveAsync(id, approver, confirmedOriginalHash, ct);
    }

    public async Task RejectNomenclatureAsync(int id, string actor, string reason, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        await new NomenclatureService(db, _clock).RejectAsync(id, actor, reason, ct);
    }

    public async Task RejectRuleAsync(int ruleId, string actor, string reason, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        await new RegulatoryRuleEngine(db, _clock).RejectAsync(ruleId, actor, reason, ct);
    }

    /// <summary>A version entered by a person (e.g. after reading the act). It still needs an archived official source and another person's approval.</summary>
    public async Task<RegulatoryRule> ProposeManualVersionAsync(RuleDraft draft, string actor, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        return await new RegulatoryRuleEngine(db, _clock).ProposeVersionAsync(draft, actor, null, ct);
    }

    /// <summary>Archives an original from one of the official sites by its address (for a manually entered version).</summary>
    public async Task<RegulatoryDocument> ArchiveOfficialUrlAsync(string url, string actor, CancellationToken ct = default)
    {
        var (uri, kind) = OfficialSource(url);
        var file = await gazette.DownloadAsync(uri.ToString(), ct);
        await using var db = createDb(actor);
        var hash = RegulatoryDocumentStore.Sha256(file.Content);
        var existing = await db.RegulatoryDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Sha256 == hash, ct);
        if (existing is not null) return existing;
        var idMat = System.Text.RegularExpressions.Regex.Match(uri.Query, @"idMat=(\d+)");
        return (await monitor.ArchiveAsync(db, file, kind, "", idMat.Success ? idMat.Groups[1].Value : null, null, null, actor, _ => { }, ct))!;
    }

    /// <summary>The official sources a document may come from; anything else is refused.</summary>
    public static (Uri Uri, RegulatorySourceKind Kind) OfficialSource(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ValidationFailedException(["Въведете пълен https адрес на официалния източник."]);
        var kind = uri.Host.ToLowerInvariant() switch
        {
            "dv.parliament.bg" => RegulatorySourceKind.StateGazetteMaterial,
            "nra.bg" or "www.nra.bg" => RegulatorySourceKind.Nra,
            "nssi.bg" or "www.nssi.bg" or "www.noi.bg" => RegulatorySourceKind.Nssi,
            "minfin.bg" or "www.minfin.bg" => RegulatorySourceKind.Minfin,
            "eur-lex.europa.eu" => RegulatorySourceKind.EurLex,
            _ => throw new ValidationFailedException(["Адресът не е от официален източник (dv.parliament.bg, nra.bg, nssi.bg, minfin.bg, eur-lex.europa.eu)."]),
        };
        return (uri, kind);
    }

    /// <summary>
    /// Adds an official document by hand (for a source the monitor cannot reach). The file is stored write-once with its
    /// SHA-256, together with the official address and publication date the person states. It is analysed like any other
    /// document, but its source counts as verified only after another responsible person confirms it
    /// (<see cref="ConfirmDocumentSourceAsync"/>); until then no rule from it can be activated.
    /// </summary>
    public async Task<RegulatoryDocument> UploadOfficialDocumentAsync(byte[] content, string fileName, string? contentType, string officialUrl,
        DateOnly? publishedOn, string? title, string? note, string actor, CancellationToken ct = default)
    {
        var errors = new List<string>();
        if (content.Length == 0) errors.Add("Файлът е празен.");
        if (content.Length > sources.MaxDownloadBytes) errors.Add($"Файлът е по-голям от позволените {sources.MaxDownloadBytes / 1024 / 1024} MB.");
        if (publishedOn is null) errors.Add("Посочете датата на публикуване в официалния източник.");
        (Uri Uri, RegulatorySourceKind Kind)? source = null;
        try { source = OfficialSource(officialUrl); }
        catch (ValidationFailedException e) { errors.AddRange(e.Errors); }
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var type = string.IsNullOrWhiteSpace(contentType) || contentType == "application/octet-stream"
            ? (DocumentTextExtractor.IsPdf(content, "") ? "application/pdf" : fileName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? "text/html" : "text/plain")
            : contentType;
        await using var db = createDb(actor);
        var hash = RegulatoryDocumentStore.Sha256(content);
        var existing = await db.RegulatoryDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Sha256 == hash, ct);
        if (existing is not null) return existing;

        var doc = (await monitor.ArchiveAsync(db, new FetchedFile(content, type, source!.Value.Uri.ToString()), RegulatorySourceKind.Manual,
            title?.Trim() ?? "", null, null, null, actor, _ => { }, ct))!;
        doc.UploadedBy = actor;
        doc.OriginalFileName = Path.GetFileName(fileName).Length > 300 ? Path.GetFileName(fileName)[..300] : Path.GetFileName(fileName);
        doc.StatedPublishedOn = publishedOn;
        doc.UploadNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        await db.SaveChangesAsync(ct);
        await RegulatoryJournal.AddAsync(db, actor, "ManualDocumentUploaded", nameof(RegulatoryDocument), doc.Id,
            new { doc.OriginalFileName, doc.SourceUrl, officialSource = source.Value.Kind.ToString(), publishedOn, doc.Sha256, status = doc.Status.ToString() }, ct);
        await db.SaveChangesAsync(ct);
        if (doc.Status is RegulatoryDocumentStatus.TextExtracted or RegulatoryDocumentStatus.NeedsManualReview)
            await analyzer.AnalyzeAsync(db, doc.Id, actor, ct);
        return doc;
    }

    /// <summary>A second responsible person confirms that a file added by hand matches the official publication.</summary>
    public async Task ConfirmDocumentSourceAsync(int documentId, string actor, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var doc = await db.RegulatoryDocuments.SingleAsync(d => d.Id == documentId, ct);
        if (doc.SourceKind != RegulatorySourceKind.Manual)
            throw new ValidationFailedException(["Документът е изтеглен автоматично от официалния източник; не се нуждае от ръчно потвърждение."]);
        if (doc.SourceVerifiedAt is not null) return;
        if (string.Equals(doc.UploadedBy, actor, StringComparison.OrdinalIgnoreCase))
            throw new ValidationFailedException(["Източникът трябва да бъде потвърден от друго отговорно лице, не от качилия файла."]);
        doc.SourceVerifiedBy = actor;
        doc.SourceVerifiedAt = _clock.GetUtcNow().UtcDateTime;
        await RegulatoryJournal.AddAsync(db, actor, "DocumentSourceVerified", nameof(RegulatoryDocument), doc.Id, new { doc.SourceUrl, doc.Sha256, doc.StatedPublishedOn }, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Tries the text extraction again for a document waiting for manual review (after OCR was configured).</summary>
    public async Task<bool> ReextractAsync(int documentId, string actor, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var doc = await db.RegulatoryDocuments.SingleAsync(d => d.Id == documentId, ct);
        if (!await monitor.ReextractAsync(db, doc, actor, ct)) return false;
        await analyzer.AnalyzeAsync(db, doc.Id, actor, ct);
        return true;
    }

    public async Task MarkNotificationsReadAsync(string actor, CancellationToken ct = default)
    {
        await using var db = createDb(actor);
        var unread = await db.RegulatoryNotifications.Where(n => n.ReadAt == null).ToListAsync(ct);
        foreach (var n in unread) { n.ReadAt = _clock.GetUtcNow().UtcDateTime; n.ReadBy = actor; }
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> UnreadNotificationsAsync(CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        return await db.RegulatoryNotifications.CountAsync(n => n.ReadAt == null, ct);
    }

    public async Task<List<RegulatoryFinding>> FindingsAsync(int analysisId, CancellationToken ct = default)
    {
        await using var db = createDb("system:dashboard");
        return await db.RegulatoryFindings.AsNoTracking().Where(f => f.AnalysisId == analysisId).OrderBy(f => f.Page).ThenBy(f => f.Id).ToListAsync(ct);
    }
}
