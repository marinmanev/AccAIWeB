using System.Text;
using AccAI.Core.Regulatory;
using AccAI.Data.Regulatory;
using AccAI.Data.Services;
using AccAI.Web.Regulatory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuestPDF.Fluent;

namespace AccAI.Tests.Regulatory;

/// <summary>
/// The limits of the environment: who may open the center, documents without extractable text (no OCR), official
/// sources that do not answer, and official documents added by hand.
/// </summary>
public class RegulatoryEnvironmentTests
{
    private const string Uploader = "uploader@example.com";
    private const string Reviewer = "legal.reviewer@example.com";

    private static RegulatoryAccess Access(params (string Key, string? Value)[] settings) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build());

    [Fact]
    public void Empty_administrator_list_lets_nobody_in_and_explains_why()
    {
        foreach (var access in new[] { Access(), Access(("Regulatory:Administrators", "")), Access(("Regulatory:Administrators:0", "  ")) })
        {
            Assert.False(access.IsConfigured);
            Assert.Equal(RegulatoryAccessResult.NotConfigured, access.Check("owner@example.com"));
            Assert.False(access.IsAdministrator("owner@example.com"));
            Assert.False(access.IsAdministrator(null));
        }
        Assert.Contains("Regulatory:Administrators", RegulatoryAccess.Explain(RegulatoryAccessResult.NotConfigured));
        Assert.Contains("Regulatory__Administrators", RegulatoryAccess.Explain(RegulatoryAccessResult.NotConfigured));
    }

    [Fact]
    public void A_user_who_is_not_listed_is_refused()
    {
        var access = Access(("Regulatory:Administrators:0", "admin@example.com"));
        Assert.Equal(RegulatoryAccessResult.NotListed, access.Check("accountant@example.com"));
        Assert.Equal(RegulatoryAccessResult.NotSignedIn, access.Check(null));
        Assert.Equal(RegulatoryAccessResult.NotSignedIn, access.Check(" "));
        Assert.False(access.IsAdministrator("admin@example.com.evil"));
    }

    [Fact]
    public void A_listed_user_is_allowed_from_an_array_or_a_separated_value_and_bad_entries_are_ignored()
    {
        var fromArray = Access(("Regulatory:Administrators:0", "Admin@Example.com"), ("Regulatory:Administrators:1", "not-an-email"));
        Assert.True(fromArray.IsAdministrator("admin@example.com"));
        Assert.Equal(["not-an-email"], fromArray.InvalidEntries);
        Assert.False(fromArray.IsAdministrator("not-an-email"));

        var fromEnvironment = Access(("Regulatory:Administrators", "a@example.com; b@example.com,c@example.com"));
        Assert.Equal(3, fromEnvironment.Count);
        Assert.Equal(RegulatoryAccessResult.Allowed, fromEnvironment.Check("b@example.com"));
    }

    [Fact]
    public async Task Pdf_without_text_needs_manual_review_and_is_not_analysed_or_concluded()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        await using var k = RegulatoryKit.Create();
        await using var db = k.T.NewContext();
        var scan = Document.Create(c => c.Page(p => p.Content().Text(""))).GeneratePdf();
        var doc = await k.Monitor.ArchiveAsync(db, new FetchedFile(scan, "application/pdf", "https://dv.parliament.bg/DVWeb/fileUploadShowing.jsp?idFileAtt=1"),
            RegulatorySourceKind.StateGazetteIssuePdf, "PDF на броя: 120_26.pdf", "1", null, null, "t", _ => { }, default);

        Assert.Equal(RegulatoryDocumentStatus.NeedsManualReview, doc!.Status);
        Assert.Contains("ръчен преглед", doc.Error);
        var analysis = await k.Analyzer.AnalyzeAsync(db, doc.Id, "t", default);
        Assert.Equal(AnalysisStatus.NeedsManualReview, analysis.Status);
        Assert.Contains("Не е направен извод", analysis.ReviewReasons);
        Assert.Empty(analysis.Findings);
        Assert.False(await db.RegulatoryChangeProposals.AnyAsync());
        Assert.Equal(RegulatoryDocumentStatus.NeedsManualReview, (await k.T.NewContext().RegulatoryDocuments.SingleAsync()).Status);
        var note = await db.RegulatoryNotifications.SingleAsync();
        Assert.Equal(doc.Id, note.DocumentId);
        Assert.True(note.NeedsApproval);

        // The original is kept unchanged for the reviewer and for later processing (OCR).
        Assert.Equal(scan, await k.Store.ReadVerifiedAsync(doc.StoragePath, doc.Sha256));
        Assert.False(await k.Center.ReextractAsync(doc.Id, "t"));
        var dashboard = await k.Center.DashboardAsync();
        Assert.Equal(doc.Id, Assert.Single(dashboard.ManualReview).Id);
    }

    [Fact]
    public async Task Pdf_with_extractable_text_is_read_and_analysed()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        await using var k = RegulatoryKit.Create();
        await using var db = k.T.NewContext();
        var pdf = Document.Create(c => c.Page(p => p.Content().Text(Acts.ImmediateLabourAmendment.Replace("\n", " ")))).GeneratePdf();
        var doc = await k.Monitor.ArchiveAsync(db, new FetchedFile(pdf, "application/pdf", "https://dv.parliament.bg/DVWeb/fileUploadShowing.jsp?idFileAtt=2"),
            RegulatorySourceKind.StateGazetteIssuePdf, "PDF на броя: 121_26.pdf", "2", null, null, "t", _ => { }, default);

        Assert.Equal(RegulatoryDocumentStatus.TextExtracted, doc!.Status);
        Assert.Equal(TextExtractionMethod.PdfText, doc.ExtractionMethod);
        var analysis = await k.Analyzer.AnalyzeAsync(db, doc.Id, "t", default);
        Assert.NotEqual(AnalysisStatus.NeedsManualReview, analysis.Status);
        Assert.Contains(analysis.Findings, f => f.Kind == FindingKind.Amended && f.Article == "155");
    }

    [Fact]
    public async Task An_unreachable_source_is_marked_unavailable_and_never_read_as_no_changes()
    {
        await using var k = RegulatoryKit.Create();
        k.Sources.WatchedPages.Add(new WatchedPage { Name = "НАП", Url = "https://nra.bg/", Kind = RegulatorySourceKind.Nra, Mode = WatchMode.Reachability });
        var before = k.Clock.Now.UtcDateTime;

        var run = await k.Monitor.RunOnceAsync("Scheduled", null, default);

        Assert.Equal(MonitorRunStatus.PartiallyFailed, run.Status);
        Assert.Contains("недостъпен", run.Log);
        await using var db = k.T.NewContext();
        var nra = await db.RegulatorySourceStates.SingleAsync(x => x.Key == "https://nra.bg/");
        Assert.Equal(RegulatorySourceStatus.SourceUnavailable, nra.Status);
        Assert.Null(nra.LastSuccessAt);
        Assert.Equal(before, nra.LastFailureAt);
        Assert.Equal(1, nra.ConsecutiveFailures);
        Assert.Equal(before.AddMinutes(30), nra.NextAttemptAt);
        Assert.NotNull(nra.LastError);
        var dv = await db.RegulatorySourceStates.SingleAsync(x => x.Key == "dv:issues");
        Assert.Equal(RegulatorySourceStatus.Available, dv.Status);
        Assert.Equal(before, dv.LastSuccessAt);

        var note = await db.RegulatoryNotifications.SingleAsync();
        Assert.Contains("не означава, че няма нови изменения", note.Essence);
        Assert.Contains(await db.RegulatoryJournal.Select(j => j.Action).ToListAsync(), a => a == "SourceUnavailable");
        Assert.False(await db.RegulatoryDocuments.AnyAsync());
    }

    [Fact]
    public async Task A_source_is_checked_again_after_the_backoff_and_marked_available_after_a_temporary_error()
    {
        await using var k = RegulatoryKit.Create();
        k.Sources.WatchedPages.Add(new WatchedPage { Name = "НОИ", Url = "https://www.nssi.bg/", Kind = RegulatorySourceKind.Nssi, Mode = WatchMode.Reachability });
        await k.Monitor.RunOnceAsync("Scheduled", null, default);
        var attempts = k.Gazette.Downloads;

        // Within the backoff a scheduled run does not contact the source again (no endless requests).
        k.Clock.Advance(TimeSpan.FromMinutes(10));
        var waiting = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(attempts, k.Gazette.Downloads);
        Assert.Contains("следващ опит", waiting.Log);

        // A second failure doubles the wait.
        k.Clock.Advance(TimeSpan.FromMinutes(25));
        await k.Monitor.RunOnceAsync("Scheduled", null, default);
        await using (var db = k.T.NewContext())
        {
            var state = await db.RegulatorySourceStates.SingleAsync(x => x.Key == "https://www.nssi.bg/");
            Assert.Equal(2, state.ConsecutiveFailures);
            Assert.Equal(k.Clock.Now.UtcDateTime.AddMinutes(60), state.NextAttemptAt);
        }

        // The site answers again: a manual check does not wait for the backoff.
        k.Gazette.Files["https://www.nssi.bg/"] = Acts.Html("Национален осигурителен институт", "https://www.nssi.bg/");
        k.Clock.Advance(TimeSpan.FromMinutes(5));
        var manual = await k.Monitor.RunOnceAsync("Manual", Reviewer, default);
        Assert.Equal(MonitorRunStatus.Succeeded, manual.Status);
        await using (var db = k.T.NewContext())
        {
            var state = await db.RegulatorySourceStates.SingleAsync(x => x.Key == "https://www.nssi.bg/");
            Assert.Equal(RegulatorySourceStatus.Available, state.Status);
            Assert.Equal(k.Clock.Now.UtcDateTime, state.LastSuccessAt);
            Assert.Equal(0, state.ConsecutiveFailures);
            Assert.Null(state.NextAttemptAt);
            Assert.NotNull(state.LastFailureAt);
            Assert.False(await db.RegulatoryDocuments.AnyAsync()); // reachability only: the home page is not archived
        }
    }

    [Fact]
    public async Task A_manually_uploaded_official_document_keeps_source_date_and_hash_and_needs_a_second_person()
    {
        await using var k = RegulatoryKit.Create();
        var bytes = Encoding.UTF8.GetBytes($"<html><head><meta charset=\"utf-8\"></head><body>{System.Net.WebUtility.HtmlEncode(Acts.MinimumWageDecree)}</body></html>");

        await Assert.ThrowsAsync<ValidationFailedException>(() => k.Center.UploadOfficialDocumentAsync(bytes, "pms.html", "text/html",
            "https://example.com/pms.html", new DateOnly(2026, 11, 3), null, null, Uploader));
        await Assert.ThrowsAsync<ValidationFailedException>(() => k.Center.UploadOfficialDocumentAsync(bytes, "pms.html", "text/html",
            "https://www.minfin.bg/bg/1", null, null, null, Uploader));

        var doc = await k.Center.UploadOfficialDocumentAsync(bytes, "pms.html", "text/html", "https://www.minfin.bg/bg/1",
            new DateOnly(2026, 11, 3), "ПМС № 235/2026", "Копие от сайта на МФ", Uploader);

        await using var db = k.T.NewContext();
        var stored = await db.RegulatoryDocuments.SingleAsync();
        Assert.Equal(RegulatorySourceKind.Manual, stored.SourceKind);
        Assert.Equal("https://www.minfin.bg/bg/1", stored.SourceUrl);
        Assert.Equal(new DateOnly(2026, 11, 3), stored.StatedPublishedOn);
        Assert.Equal(RegulatoryDocumentStore.Sha256(bytes), stored.Sha256);
        Assert.Equal(Uploader, stored.UploadedBy);
        Assert.Equal("pms.html", stored.OriginalFileName);
        Assert.Null(stored.SourceVerifiedAt);
        Assert.Equal(bytes, await k.Store.ReadVerifiedAsync(stored.StoragePath, stored.Sha256));
        Assert.Contains(await db.RegulatoryJournal.Select(j => j.Action).ToListAsync(), a => a == "ManualDocumentUploaded");

        // Analysed like any document, but nothing from it can be activated while the source is unconfirmed.
        var rule = await db.RegulatoryRules.SingleAsync(r => r.RuleCode == RuleCatalog.MinimumWageMonthly);
        var refused = await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().ApproveAsync(rule.Id, Reviewer, reviewerConfirmedSource: true));
        Assert.Contains(refused.Errors, e => e.Contains("оригинален източник"));
        Assert.Equal(RegulatoryApprovalStatus.NeedsLegalReview, (await k.T.NewContext().RegulatoryRules.SingleAsync(r => r.Id == rule.Id)).ApprovalStatus);
        Assert.Null(await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1)));

        // The person who added the file cannot confirm it; another responsible person can.
        await Assert.ThrowsAsync<ValidationFailedException>(() => k.Center.ConfirmDocumentSourceAsync(doc.Id, Uploader));
        await k.Center.ConfirmDocumentSourceAsync(doc.Id, Reviewer);
        Assert.Equal(Reviewer, (await k.T.NewContext().RegulatoryDocuments.SingleAsync()).SourceVerifiedBy);

        var approved = await k.Engine().ApproveAsync(rule.Id, Reviewer, reviewerConfirmedSource: true);
        Assert.Equal(RegulatoryApprovalStatus.Active, approved.ApprovalStatus);
        Assert.Equal(660m, (await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1)))!.Value);
    }

    [Fact]
    public async Task Unconfirmed_rules_are_never_activated_by_the_scheduler()
    {
        await using var k = RegulatoryKit.Create();
        await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecree, "247238");
        await using var db = k.T.NewContext();
        var pending = await db.RegulatoryRules.Where(r => r.ApprovalStatus != RegulatoryApprovalStatus.Active).ToListAsync();
        Assert.NotEmpty(pending);
        Assert.All(pending, r => Assert.True(r.ApprovalStatus is RegulatoryApprovalStatus.PendingApproval or RegulatoryApprovalStatus.NeedsLegalReview));

        Assert.Empty(await k.Engine().ActivateDueAsync(new DateOnly(2099, 1, 1)));
        Assert.Null(await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1)));
        await using var after = k.T.NewContext();
        Assert.False(await after.RegulatoryRules.AnyAsync(r => r.ApprovalStatus == RegulatoryApprovalStatus.Active));
    }
}
