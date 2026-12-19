using System.Text;
using AccAI.Core.Regulatory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AccAI.Data.Regulatory;

public sealed class RegulatoryMonitorOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 360;
    public int InitialDelaySeconds { get; set; } = 60;
    /// <summary>On the very first run only the newest issues are processed; older ones are recorded as seen.</summary>
    public int InitialIssuesToProcess { get; set; } = 3;
    /// <summary>Download every material of an issue, not only those that match a followed area.</summary>
    public bool DownloadAllMaterials { get; set; }
    /// <summary>Analyse relevant documents right after download.</summary>
    public bool AnalyzeAutomatically { get; set; } = true;
    public string StoragePath { get; set; } = "regulatory-archive";
    /// <summary>
    /// After a source fails, scheduled checks wait before contacting it again: this many minutes after the first failure,
    /// doubling with each further failure, up to <see cref="MaxSourceBackoffHours"/>. A manual check ignores the wait.
    /// Each contact itself makes at most a few attempts (RetryPolicy), so there are never endless requests.
    /// </summary>
    public int SourceBackoffMinutes { get; set; } = 30;
    public int MaxSourceBackoffHours { get; set; } = 24;
}

/// <summary>
/// One monitoring pass: new State Gazette issues (RSS if configured, the issue list page always as fallback), their
/// materials and PDF files, SHA-256, duplicates, new versions, archive, analysis; then the watched official pages.
/// A failing source is logged and the pass continues; an issue with errors is retried on the next pass.
/// </summary>
public sealed class RegulatoryMonitor(
    Func<AccAIDbContext> createDb,
    IGazetteSource gazette,
    RegulatoryDocumentStore store,
    RegulatoryDocumentAnalyzer analyzer,
    RegulatoryMonitorOptions options,
    RegulatorySourceOptions sources,
    IOcrEngine? ocr = null,
    ILogger? logger = null,
    TimeProvider? clock = null)
{
    private readonly ILogger _log = logger ?? NullLogger.Instance;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<RegulatoryMonitorRun> RunOnceAsync(string trigger, string? triggeredBy, CancellationToken ct)
    {
        await OneAtATime.WaitAsync(ct);
        try { return await RunAsync(trigger, triggeredBy, ct); }
        finally { OneAtATime.Release(); }
    }

    private async Task<RegulatoryMonitorRun> RunAsync(string trigger, string? triggeredBy, CancellationToken ct)
    {
        var actor = triggeredBy ?? "system:monitor";
        var log = new StringBuilder();
        var errors = 0;
        void Log(string line)
        {
            log.Append(Now.ToString("HH:mm:ss")).Append(' ').AppendLine(line);
            _log.LogInformation("Regulatory monitor: {Line}", line);
        }

        await using var db = createDb();
        var run = new RegulatoryMonitorRun { StartedAt = Now, Trigger = trigger, TriggeredBy = triggeredBy, Status = MonitorRunStatus.Running };
        db.RegulatoryMonitorRuns.Add(run);
        await RegulatoryJournal.AddAsync(db, actor, "MonitorRunStarted", nameof(RegulatoryMonitorRun), "new", new { trigger }, ct);
        await db.SaveChangesAsync(ct);

        try
        {
            var manual = string.Equals(trigger, "Manual", StringComparison.OrdinalIgnoreCase);
            IReadOnlyList<GazetteIssueRef> issues = [];
            var listed = await TrackAsync(db, "dv:issues", "Държавен вестник – списък с броеве", sources.GazetteIssueListUrl, RegulatorySourceKind.StateGazetteMaterial,
                manual, actor, Log, async () => issues = await gazette.ListIssuesAsync(Log, ct), ct);
            if (!listed)
            {
                errors++;
                Log("Държавен вестник не е проверен. Това не означава, че няма нови изменения; проверката ще бъде повторена.");
            }
            Log($"Открити броеве в списъка: {issues.Count}.");
            run.LastIssueSeen = issues.Count > 0 ? $"бр. {issues[0].Number}/{issues[0].Year}" : run.LastIssueSeen;

            var firstRun = !await db.GazetteIssues.AnyAsync(ct);
            var newest = issues.OrderByDescending(i => i.Year).ThenByDescending(i => i.Number).ToList();
            for (var index = 0; index < newest.Count; index++)
            {
                var r = newest[index];
                var issue = await db.GazetteIssues.FirstOrDefaultAsync(i => i.Year == r.Year && i.Number == r.Number, ct);
                if (issue?.ProcessedAt is not null) continue;
                if (issue is null)
                {
                    issue = new GazetteIssue
                    {
                        Year = r.Year, Number = r.Number, PublishedOn = r.Date, IsExtraordinary = r.Extraordinary, ExternalId = r.ExternalId,
                        SourceUrl = r.Url, DetectedAt = Now,
                    };
                    db.GazetteIssues.Add(issue);
                    run.IssuesFound++;
                    await db.SaveChangesAsync(ct);
                    await RegulatoryJournal.AddAsync(db, actor, "GazetteIssueDetected", nameof(GazetteIssue), issue.Id,
                        new { r.Year, r.Number, r.Date, r.Extraordinary, r.Url }, ct);
                    await db.SaveChangesAsync(ct);
                    Log($"Нов брой: {r.Number}/{r.Year}{(r.Extraordinary ? " (извънреден)" : "")}.");
                }
                if (firstRun && index >= options.InitialIssuesToProcess)
                {
                    issue.ProcessedAt = Now;
                    issue.Error = "Брой отпреди началото на наблюдението – не е изтеглян.";
                    await db.SaveChangesAsync(ct);
                    continue;
                }
                var issueErrors = await ProcessIssueAsync(db, issue, r, run, actor, Log, ct);
                errors += issueErrors;
                if (issueErrors == 0) { issue.ProcessedAt = Now; issue.Error = null; }
                await db.SaveChangesAsync(ct);
            }

            foreach (var page in sources.WatchedPages.Where(p => !string.IsNullOrWhiteSpace(p.Url)))
            {
                var ok = await TrackAsync(db, page.Url, page.Name, page.Url, page.Kind, manual, actor, Log, async () =>
                {
                    var file = await gazette.DownloadAsync(page.Url, ct);
                    if (page.Mode == WatchMode.Content) await WatchPageAsync(db, page, file, run, actor, Log, ct);
                    return true;
                }, ct);
                if (!ok) errors++;
            }

            run.Status = errors == 0 ? MonitorRunStatus.Succeeded : (listed || run.IssuesFound + run.DocumentsDownloaded > 0 ? MonitorRunStatus.PartiallyFailed : MonitorRunStatus.Failed);
        }
        catch (OperationCanceledException)
        {
            run.Status = MonitorRunStatus.Failed;
            Log("Проверката е прекъсната.");
            throw;
        }
        catch (Exception e)
        {
            run.Status = MonitorRunStatus.Failed;
            Log("Неочаквана грешка: " + e.Message);
            _log.LogError(e, "Regulatory monitor run failed");
        }
        finally
        {
            run.FinishedAt = Now;
            run.Log = log.ToString();
            await RegulatoryJournal.AddAsync(db, actor, "MonitorRunFinished", nameof(RegulatoryMonitorRun), run.Id,
                new { status = run.Status.ToString(), run.IssuesFound, run.DocumentsDownloaded, run.Duplicates, run.LastIssueSeen }, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        return run;
    }

    private async Task<int> ProcessIssueAsync(AccAIDbContext db, GazetteIssue issue, GazetteIssueRef r, RegulatoryMonitorRun run, string actor, Action<string> log, CancellationToken ct)
    {
        IReadOnlyList<GazetteMaterialRef> materials;
        try { materials = await gazette.ListMaterialsAsync(r, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            issue.Error = e.Message;
            log($"Брой {r.Number}/{r.Year}: съдържанието не е прочетено ({e.Message}).");
            return 1;
        }
        issue.MaterialCount = materials.Count;
        var errors = 0;
        foreach (var m in materials)
        {
            var areas = RegulatoryAreaMap.Classify(m.Title);
            if (!m.IsPdf && areas.Count == 0 && !options.DownloadAllMaterials) continue;
            try
            {
                var kind = m.IsPdf ? RegulatorySourceKind.StateGazetteIssuePdf : RegulatorySourceKind.StateGazetteMaterial;
                var file = await gazette.DownloadAsync(m.Url, ct);
                var doc = await ArchiveAsync(db, file, kind, m.Title, m.ExternalId, issue.Id, run, actor, log, ct);
                if (doc is not null && options.AnalyzeAutomatically && doc.Status == RegulatoryDocumentStatus.TextExtracted && RegulatoryAreaMap.Parse(doc.Areas).Count > 0)
                    await analyzer.AnalyzeAsync(db, doc.Id, actor, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                errors++;
                log($"{m.Title} ({m.Url}): {e.Message}");
            }
        }
        log($"Брой {r.Number}/{r.Year}: {materials.Count} материала, грешки: {errors}.");
        return errors;
    }

    /// <summary>
    /// Stores a downloaded original: same bytes → duplicate (nothing new); same material id with other bytes → a new
    /// version; the same act archived from another material of the issue → a duplicate act. Text is extracted and checked.
    /// </summary>
    public async Task<RegulatoryDocument?> ArchiveAsync(AccAIDbContext db, FetchedFile file, RegulatorySourceKind kind, string title, string? externalId,
        int? issueId, RegulatoryMonitorRun? run, string actor, Action<string> log, CancellationToken ct)
    {
        var hash = RegulatoryDocumentStore.Sha256(file.Content);
        if (await db.RegulatoryDocuments.AnyAsync(d => d.Sha256 == hash, ct))
        {
            if (run is not null) run.Duplicates++;
            log($"Дубликат (същият SHA-256 {hash[..12]}…): {title}.");
            return null;
        }

        var isPdf = DocumentTextExtractor.IsPdf(file.Content, file.ContentType);
        var (_, path, _) = await store.SaveAsync(file.Content, isPdf ? "pdf" : file.ContentType.Contains("xml") ? "xml" : "html", ct);
        var text = await DocumentTextExtractor.ExtractAsync(file.Content, file.ContentType, ocr, ct);
        var plain = string.Join("\n", text.Pages);
        var previous = externalId is null ? null : await db.RegulatoryDocuments.Where(d => d.ExternalId == externalId && d.SourceKind == kind)
            .OrderByDescending(d => d.Version).FirstOrDefaultAsync(ct);
        var parsedTitle = text.Status == RegulatoryDocumentStatus.TextExtracted ? AmendmentParser.Parse(text.Pages, file.Url, null) : null;
        var doc = new RegulatoryDocument
        {
            GazetteIssueId = issueId, SourceKind = kind, Title = Cut(string.IsNullOrWhiteSpace(title) ? parsedTitle?.Title ?? "" : title, 1000),
            ActType = parsedTitle?.ActType ?? "", SourceUrl = file.Url, ExternalId = externalId, Sha256 = hash, ContentType = Cut(file.ContentType, 200),
            SizeBytes = file.Content.Length, StoragePath = path, DownloadedAt = Now, Version = (previous?.Version ?? 0) + 1, PreviousVersionId = previous?.Id,
            ExtractionMethod = text.Method, ExtractedText = text.Pages.Count > 0 ? text.Joined : null, PageCount = text.Pages.Count,
            Status = text.Status, Error = text.Error,
            Areas = RegulatoryAreaMap.Join(RegulatoryAreaMap.Classify(title, plain)),
        };

        if (doc.Status == RegulatoryDocumentStatus.TextExtracted && issueId is not null && previous is null && doc.Title.Length > 0)
        {
            var normalized = Normalize(doc.Title);
            var sameIssue = await db.RegulatoryDocuments.Where(d => d.GazetteIssueId == issueId && d.SourceKind == kind && d.ExternalId != externalId)
                .Select(d => new { d.Id, d.Title }).ToListAsync(ct);
            var dup = sameIssue.FirstOrDefault(d => Normalize(d.Title) == normalized);
            if (dup is not null)
            {
                doc.Status = RegulatoryDocumentStatus.DuplicateAct;
                doc.DuplicateOfId = dup.Id;
            }
        }
        if (doc.Status == RegulatoryDocumentStatus.TextExtracted && doc.Areas.Length == 0 && kind == RegulatorySourceKind.StateGazetteMaterial)
            doc.Status = RegulatoryDocumentStatus.NotRelevant;

        db.RegulatoryDocuments.Add(doc);
        if (run is not null) run.DocumentsDownloaded++;
        await db.SaveChangesAsync(ct);
        await RegulatoryJournal.AddAsync(db, actor, previous is null ? "DocumentArchived" : "DocumentNewVersion", nameof(RegulatoryDocument), doc.Id,
            new { doc.Title, doc.SourceUrl, doc.Sha256, doc.Version, previous = previous?.Id, status = doc.Status.ToString(), doc.Error }, ct);
        await db.SaveChangesAsync(ct);
        log($"Архивиран: {doc.Title} (v{doc.Version}, {doc.Status}, SHA-256 {hash[..12]}…).");
        return doc;
    }

    /// <summary>
    /// Contacts one official source and records the outcome: Available with the time of the last successful contact, or
    /// SourceUnavailable with the time and reason of the failure and the time of the next scheduled attempt (growing
    /// backoff). Returns false when the source was not checked; that is never read as "nothing new".
    /// </summary>
    private async Task<bool> TrackAsync<T>(AccAIDbContext db, string key, string name, string url, RegulatorySourceKind kind, bool manual,
        string actor, Action<string> log, Func<Task<T>> contact, CancellationToken ct)
    {
        var state = await db.RegulatorySourceStates.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (state is null)
        {
            state = new RegulatorySourceState { Key = Cut(key, 500), Name = Cut(name, 300), Url = Cut(url, 1000), Kind = kind };
            db.RegulatorySourceStates.Add(state);
        }
        state.Name = Cut(name, 300);
        state.Url = Cut(url, 1000);
        if (!manual && state.Status == RegulatorySourceStatus.SourceUnavailable && state.NextAttemptAt > Now)
        {
            log($"{name}: недостъпен от {state.LastFailureAt:dd.MM.yyyy HH:mm} UTC; следващ опит след {state.NextAttemptAt:dd.MM.yyyy HH:mm} UTC (ръчната проверка не чака).");
            await db.SaveChangesAsync(ct);
            return false;
        }

        state.LastCheckedAt = Now;
        try
        {
            await contact();
            var recovered = state.Status == RegulatorySourceStatus.SourceUnavailable;
            state.Status = RegulatorySourceStatus.Available;
            state.LastSuccessAt = Now;
            state.ConsecutiveFailures = 0;
            state.NextAttemptAt = null;
            state.LastError = null;
            await db.SaveChangesAsync(ct);
            if (recovered)
            {
                await RegulatoryJournal.AddAsync(db, actor, "SourceAvailableAgain", nameof(RegulatorySourceState), state.Id, new { key, url }, ct);
                await db.SaveChangesAsync(ct);
                log($"{name}: отново достъпен.");
            }
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var wasAvailable = state.Status != RegulatorySourceStatus.SourceUnavailable;
            state.Status = RegulatorySourceStatus.SourceUnavailable;
            state.LastFailureAt = Now;
            state.LastError = Cut(e.Message, 2000);
            state.ConsecutiveFailures++;
            var minutes = Math.Min(Math.Max(1, options.SourceBackoffMinutes) * Math.Pow(2, Math.Min(state.ConsecutiveFailures - 1, 16)),
                Math.Max(1, options.MaxSourceBackoffHours) * 60.0);
            state.NextAttemptAt = Now.AddMinutes(minutes);
            await db.SaveChangesAsync(ct);
            await RegulatoryJournal.AddAsync(db, actor, "SourceUnavailable", nameof(RegulatorySourceState), state.Id,
                new { key, url, error = state.LastError, state.ConsecutiveFailures, state.LastSuccessAt, state.NextAttemptAt }, ct);
            if (wasAvailable)
            {
                db.RegulatoryNotifications.Add(new RegulatoryNotification
                {
                    CreatedAt = Now, Title = $"Източникът е недостъпен: {Cut(name, 200)}", LawName = Cut(name, 500), NeedsApproval = false,
                    Essence = Cut($"Автоматичната проверка не получи отговор ({e.Message}). Последен успешен контакт: " +
                                  (state.LastSuccessAt is DateTime ok ? ok.ToString("dd.MM.yyyy HH:mm") + " UTC" : "няма") +
                                  ". Недостъпността не означава, че няма нови изменения. Официални документи могат да се добавят ръчно.", 2000),
                });
            }
            await db.SaveChangesAsync(ct);
            log($"{name} ({url}) е недостъпен: {e.Message}. Следващ автоматичен опит: {state.NextAttemptAt:dd.MM.yyyy HH:mm} UTC.");
            return false;
        }
    }

    /// <summary>
    /// Extracts the text of a stored original again (for example after an OCR engine was configured). Only for documents
    /// waiting for manual review; the original and its SHA-256 never change.
    /// </summary>
    public async Task<bool> ReextractAsync(AccAIDbContext db, RegulatoryDocument doc, string actor, CancellationToken ct)
    {
        if (doc.Status != RegulatoryDocumentStatus.NeedsManualReview) return false;
        var bytes = await store.ReadVerifiedAsync(doc.StoragePath, doc.Sha256, ct);
        var text = await DocumentTextExtractor.ExtractAsync(bytes, doc.ContentType, ocr, ct);
        if (text.Status != RegulatoryDocumentStatus.TextExtracted) return false;
        doc.ExtractedText = text.Joined;
        doc.ExtractionMethod = text.Method;
        doc.PageCount = text.Pages.Count;
        doc.Status = RegulatoryDocumentStatus.TextExtracted;
        doc.Error = null;
        doc.Areas = RegulatoryAreaMap.Join(RegulatoryAreaMap.Classify(doc.Title, string.Join("\n", text.Pages)));
        await RegulatoryJournal.AddAsync(db, actor, "DocumentTextReextracted", nameof(RegulatoryDocument), doc.Id, new { doc.Sha256, method = text.Method.ToString() }, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task WatchPageAsync(AccAIDbContext db, WatchedPage page, FetchedFile file, RegulatoryMonitorRun run, string actor, Action<string> log, CancellationToken ct)
    {
        var doc = await ArchiveAsync(db, file, page.Kind, page.Name, page.Url, null, run, actor, log, ct);
        if (doc is { Version: > 1 })
        {
            db.RegulatoryNotifications.Add(new RegulatoryNotification
            {
                CreatedAt = Now, Title = $"Промяна на страница: {page.Name}", LawName = page.Name, Essence = "Съдържанието на официалната страница е променено; прегледайте сравнението на редакциите.",
                DocumentId = doc.Id, NeedsApproval = false,
            });
            await db.SaveChangesAsync(ct);
        }
    }

    private static string Normalize(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
