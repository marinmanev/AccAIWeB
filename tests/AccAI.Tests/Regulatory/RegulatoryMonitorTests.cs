using System.Net;
using System.Text;
using AccAI.Core.Regulatory;
using AccAI.Data.Regulatory;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;

namespace AccAI.Tests.Regulatory;

/// <summary>Phases 1 and 2: detecting issues, downloading, hashing, duplicates, versions, broken files and outages.</summary>
public class RegulatoryMonitorTests
{
    [Fact]
    public async Task A_new_issue_is_detected_and_relevant_materials_are_archived_with_sha256_and_analysed()
    {
        await using var k = RegulatoryKit.Create();
        k.Gazette.AddIssue(100, new DateOnly(2026, 11, 3),
            ("Постановление № 235 за определяне на нов размер на минималната работна заплата за страната", Acts.MinimumWageDecree, "247238"),
            ("Указ за награждаване с орден", "УКАЗ № 1 за награждаване с орден „Стара планина“ на лице за заслуги.", "247239"));

        var run = await k.Monitor.RunOnceAsync("Manual", "admin@example.com", default);

        Assert.Equal(MonitorRunStatus.Succeeded, run.Status);
        Assert.Equal(1, run.IssuesFound);
        Assert.Equal(1, run.DocumentsDownloaded); // the decoration decree is not relevant and not downloaded
        Assert.Equal("бр. 100/2026", run.LastIssueSeen);
        await using var db = k.T.NewContext();
        var issue = await db.GazetteIssues.SingleAsync();
        Assert.NotNull(issue.ProcessedAt);
        var doc = await db.RegulatoryDocuments.SingleAsync();
        Assert.Equal(RegulatoryDocumentStore.Sha256(k.Gazette.Files[doc.SourceUrl].Content), doc.Sha256);
        Assert.Equal(RegulatoryDocumentStatus.Analyzed, doc.Status);
        Assert.Contains(((int)RegulatoryArea.MinimumWage).ToString(), doc.Areas);
        var stored = await k.Store.ReadVerifiedAsync(doc.StoragePath, doc.Sha256);
        Assert.Equal(k.Gazette.Files[doc.SourceUrl].Content, stored);
        Assert.True(await db.RegulatoryChangeProposals.AnyAsync(p => p.RuleCode == RuleCatalog.MinimumWageMonthly));
        Assert.Contains(await db.RegulatoryJournal.Select(j => j.Action).ToListAsync(), a => a == "GazetteIssueDetected");
        Assert.Contains("Нов брой: 100/2026", run.Log);
    }

    [Fact]
    public async Task Downloading_the_same_issue_again_creates_no_duplicates()
    {
        await using var k = RegulatoryKit.Create();
        k.Gazette.AddIssue(100, new DateOnly(2026, 11, 3), ("ПМС за минималната работна заплата", Acts.MinimumWageDecree, "247238"));
        await k.Monitor.RunOnceAsync("Scheduled", null, default);
        var second = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(0, second.IssuesFound);
        Assert.Equal(0, second.DocumentsDownloaded);

        // Even when the issue is processed again (e.g. after a failure), the same bytes are recognised by SHA-256.
        await using (var db = k.T.NewContext())
        {
            var issue = await db.GazetteIssues.SingleAsync();
            issue.ProcessedAt = null;
            await db.SaveChangesAsync();
        }
        var third = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(1, third.Duplicates);
        await using var check = k.T.NewContext();
        Assert.Equal(1, await check.RegulatoryDocuments.CountAsync());
        Assert.Equal(1, await check.RegulatoryAnalyses.CountAsync());
    }

    [Fact]
    public async Task A_changed_material_is_archived_as_a_new_version_and_can_be_compared()
    {
        await using var k = RegulatoryKit.Create();
        await using var db = k.T.NewContext();
        var url = "https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=7";
        var v1 = await k.Monitor.ArchiveAsync(db, Acts.Html(Acts.NoDateCorporateTax, url), RegulatorySourceKind.StateGazetteMaterial, "", "7", null, null, "t", _ => { }, default);
        var v2 = await k.Monitor.ArchiveAsync(db, Acts.Html(Acts.NoDateCorporateTax.Replace("1000 евро", "1200 евро"), url), RegulatorySourceKind.StateGazetteMaterial, "", "7", null, null, "t", _ => { }, default);
        Assert.Equal(2, v2!.Version);
        Assert.Equal(v1!.Id, v2.PreviousVersionId);
        Assert.NotEqual(v1.Sha256, v2.Sha256);
        var diff = RedactionComparer.Compare(v1.ExtractedText, v2.ExtractedText);
        Assert.Contains(diff, d => d.Op == DiffOp.Removed && d.Text.Contains("1000"));
        Assert.Contains(diff, d => d.Op == DiffOp.Added && d.Text.Contains("1200"));
    }

    [Fact]
    public async Task The_same_act_published_twice_in_an_issue_is_marked_as_a_duplicate_act()
    {
        await using var k = RegulatoryKit.Create();
        var (first, _) = await k.PublishAndAnalyzeAsync(Acts.VatAmendment, "600", 110);
        await using var db = k.T.NewContext();
        var issueId = first.GazetteIssueId;
        var copy = Acts.Html(Acts.VatAmendment + "\n(Поправка на техническа грешка в оформлението.)", "https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=601");
        var dup = await k.Monitor.ArchiveAsync(db, copy, RegulatorySourceKind.StateGazetteMaterial, first.Title, "601", issueId, null, "t", _ => { }, default);
        Assert.Equal(RegulatoryDocumentStatus.DuplicateAct, dup!.Status);
        Assert.Equal(first.Id, dup.DuplicateOfId);
    }

    [Fact]
    public async Task A_corrupt_pdf_is_archived_as_corrupt_and_its_analysis_fails_without_proposals()
    {
        await using var k = RegulatoryKit.Create();
        await using var db = k.T.NewContext();
        var broken = new FetchedFile(Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj <<garbage"), "application/pdf", "https://dv.parliament.bg/DVPics/broken.pdf");
        var doc = await k.Monitor.ArchiveAsync(db, broken, RegulatorySourceKind.StateGazetteIssuePdf, "Брой 120", null, null, null, "t", _ => { }, default);
        Assert.Equal(RegulatoryDocumentStatus.Corrupt, doc!.Status);
        Assert.Contains("PDF", doc.Error);
        var analysis = await k.Analyzer.AnalyzeAsync(db, doc.Id, "t", default);
        Assert.Equal(AnalysisStatus.Failed, analysis.Status);
        Assert.False(await db.RegulatoryChangeProposals.AnyAsync());
    }

    [Fact]
    public async Task Invalid_text_is_not_treated_as_a_readable_document()
    {
        await using var k = RegulatoryKit.Create();
        await using var db = k.T.NewContext();
        var garbage = new FetchedFile(Encoding.UTF8.GetBytes("<html><body>�� ## %% ** 123 456 789 ¤¤ ~~ ^^ ++ == ## %% ** 123</body></html>"), "text/html", "https://dv.parliament.bg/x");
        var doc = await k.Monitor.ArchiveAsync(db, garbage, RegulatorySourceKind.StateGazetteMaterial, "x", "8", null, null, "t", _ => { }, default);
        Assert.Equal(RegulatoryDocumentStatus.Corrupt, doc!.Status);
        var empty = await DocumentTextExtractor.ExtractAsync([], "text/html", null);
        Assert.Equal(RegulatoryDocumentStatus.Corrupt, empty.Status);
    }

    [Fact]
    public async Task Pdf_text_is_extracted_page_by_page_and_a_scan_without_text_needs_ocr()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var pdf = Document.Create(c =>
        {
            c.Page(p => p.Content().Text("Закон за изменение на Закона за счетоводството. Законът влиза в сила от 1 януари 2027 г."));
            c.Page(p => p.Content().Text("§ 2. В чл. 12, ал. 1 думите „10 години“ се заменят с „12 години“."));
        }).GeneratePdf();
        var text = await DocumentTextExtractor.ExtractAsync(pdf, "application/pdf", null);
        Assert.Equal(TextExtractionMethod.PdfText, text.Method);
        Assert.Equal(2, text.Pages.Count);
        Assert.Contains("12 години", text.Pages[1]);

        var blank = Document.Create(c => c.Page(p => p.Content().Text(""))).GeneratePdf();
        var scan = await DocumentTextExtractor.ExtractAsync(blank, "application/pdf", null);
        Assert.Equal(RegulatoryDocumentStatus.NeedsManualReview, scan.Status);
        var ocr = await DocumentTextExtractor.ExtractAsync(blank, "application/pdf", new FakeOcr());
        Assert.Equal(TextExtractionMethod.Ocr, ocr.Method);
    }

    private sealed class FakeOcr : IOcrEngine
    {
        public Task<IReadOnlyList<string>?> RecognizeAsync(byte[] pdf, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>?>(["Разпознат текст от сканиран документ на Държавен вестник."]);
    }

    [Fact]
    public async Task Monitoring_continues_after_the_site_was_temporarily_unavailable()
    {
        await using var k = RegulatoryKit.Create();
        k.Gazette.AddIssue(100, new DateOnly(2026, 11, 3), ("ПМС за минималната работна заплата", Acts.MinimumWageDecree, "247238"));
        k.Gazette.Down = true;
        var failed = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(MonitorRunStatus.Failed, failed.Status);
        Assert.Contains("недостъпен", failed.Log);
        Assert.NotNull(failed.FinishedAt);

        k.Gazette.Down = false;
        k.Clock.Advance(TimeSpan.FromHours(1)); // past the backoff after the first failure
        var ok = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(MonitorRunStatus.Succeeded, ok.Status);
        Assert.Equal(1, ok.DocumentsDownloaded);
        await using var db = k.T.NewContext();
        Assert.Equal(2, await db.RegulatoryMonitorRuns.CountAsync());
    }

    [Fact]
    public async Task A_failed_material_leaves_the_issue_for_the_next_run()
    {
        await using var k = RegulatoryKit.Create();
        var issue = k.Gazette.AddIssue(100, new DateOnly(2026, 11, 3), ("ПМС за минималната работна заплата", Acts.MinimumWageDecree, "247238"));
        var url = k.Gazette.Materials[issue.Url][0].Url;
        var file = k.Gazette.Files[url];
        k.Gazette.Files.Remove(url);
        var run = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(MonitorRunStatus.PartiallyFailed, run.Status);
        await using (var db = k.T.NewContext()) Assert.Null((await db.GazetteIssues.SingleAsync()).ProcessedAt);
        k.Gazette.Files[url] = file;
        var retry = await k.Monitor.RunOnceAsync("Scheduled", null, default);
        Assert.Equal(MonitorRunStatus.Succeeded, retry.Status);
        Assert.Equal(1, retry.DocumentsDownloaded);
    }

    [Fact]
    public async Task Temporary_http_errors_are_retried_with_backoff()
    {
        var handler = new FlakyHandler(failures: 2);
        var delays = new List<TimeSpan>();
        var retry = new RetryPolicy(4, TimeSpan.FromMilliseconds(10), (d, _) => { delays.Add(d); return Task.CompletedTask; });
        var client = new StateGazetteClient(new HttpClient(handler), new RegulatorySourceOptions(), retry);
        var file = await client.DownloadAsync("https://dv.parliament.bg/DVWeb/index.faces", default);
        Assert.Equal(3, handler.Calls);
        Assert.Equal(2, delays.Count);
        Assert.True(delays[1] > delays[0]);
        Assert.Equal("ok", Encoding.UTF8.GetString(file.Content));

        var notFound = new FlakyHandler(failures: 10, status: HttpStatusCode.NotFound);
        var client404 = new StateGazetteClient(new HttpClient(notFound), new RegulatorySourceOptions(), retry);
        await Assert.ThrowsAsync<HttpRequestException>(() => client404.DownloadAsync("https://dv.parliament.bg/x", default));
        Assert.Equal(1, notFound.Calls); // 404 is not temporary
    }

    private sealed class FlakyHandler(int failures, HttpStatusCode status = HttpStatusCode.ServiceUnavailable) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Calls <= failures
                ? new HttpResponseMessage(status)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }
    }

    [Fact]
    public void Issue_list_materials_issue_pdf_and_rss_are_parsed_in_the_real_dv_format()
    {
        // Shortened from the real pages of dv.parliament.bg (19.12.2026).
        const string list = """
            <form id="broi_form" name="broi_form" method="post" action="/DVWeb/broeveList.faces" enctype="application/x-www-form-urlencoded">
            <table><tbody id="broi_form:dataTable1:tbody_element">
            <tr><td class="td_tabResult0">&#160;&#160;Брой 114, 18.12.2026 г.<br>&#160;<a href="#" onclick="return oamSubmitForm('broi_form','broi_form:dataTable1:0:_idJsp101',null,[['broi_','114'],['idObj','12764'],['date_izd_','2026-12-18'],['razdel_','1']]);" id="broi_form:dataTable1:0:_idJsp101">Съдържание на официалния раздел</a>
            <a href="#" onclick="return oamSubmitForm('broi_form','broi_form:dataTable1:0:_idJsp109',null,[['id_','12764']]);" id="broi_form:dataTable1:0:_idJsp109"> Изтегли броя</a></td></tr>
            <tr><td class="td_tabResult1">&#160;&#160;Брой 113, 16.12.2026 г. (извънреден)<br>&#160;<a href="#" onclick="return oamSubmitForm('broi_form','broi_form:dataTable1:1:_idJsp101',null,[['broi_','113'],['idObj','12761'],['date_izd_','2026-12-16'],['razdel_','1']]);" id="broi_form:dataTable1:1:_idJsp101">Съдържание на официалния раздел</a></td></tr>
            </tbody></table>
            <input type="hidden" name="broi_form_SUBMIT" value="1" /><input type="hidden" name="javax.faces.ViewState" id="javax.faces.ViewState" value="rO0AB&amp;x" />
            </form>
            """;
        var issues = GazetteParsers.ParseIssueList(list, "https://dv.parliament.bg/DVWeb/broeveList.faces");
        Assert.Equal(2, issues.Count);
        Assert.Equal((2026, 114, "12764", false), (issues[0].Year, issues[0].Number, issues[0].ExternalId, issues[0].Extraordinary));
        Assert.Equal(new DateOnly(2026, 12, 18), issues[0].Date);
        Assert.Equal("https://dv.parliament.bg/DVWeb/materiali.faces?idObj=12764", issues[0].Url);
        Assert.Equal("broi_form|broi_form:dataTable1:0:_idJsp109|id_=12764", issues[0].PdfPostBack);
        Assert.True(issues[1].Extraordinary);
        Assert.Null(issues[1].PdfPostBack);

        var form = GazetteParsers.Form(list, "broi_form");
        Assert.NotNull(form);
        Assert.Equal("/DVWeb/broeveList.faces", form.Value.Action);
        Assert.Equal("rO0AB&x", form.Value.Fields["javax.faces.ViewState"]);
        Assert.Equal("1", form.Value.Fields["broi_form_SUBMIT"]);

        const string issue = """
            <form id="material_form" name="material_form" method="post" action="/DVWeb/materiali.faces?idObj=12764">
            <table><tr><td><strong>НАРОДНО СЪБРАНИЕ</strong><br>Закон за изменение и допълнение на Закона за данъка върху добавената стойност<br>&#160;&#160;стр. 2<br><a href="showMaterialDV.jsp?idMat=248036">Преглед на материала</a></td></tr>
            <tr><td><strong>МИНИСТЕРСКИ СЪВЕТ</strong><br>Постановление № 300 от 15 декември 2026 г.<br>стр. 40<br><a href="showMaterialDV.jsp?idMat=248040">Преглед на материала</a></td></tr></table>
            <select id="material_form:selectPageTop" name="material_form:selectPageTop"><option value="1" selected="selected">1</option><option value="2">2</option></select>
            </form>
            """;
        var materials = GazetteParsers.ParseMaterials(issue, "https://dv.parliament.bg/DVWeb/materiali.faces?idObj=12764");
        Assert.Equal(2, materials.Count);
        Assert.Equal("248036", materials[0].ExternalId);
        Assert.Equal("НАРОДНО СЪБРАНИЕ Закон за изменение и допълнение на Закона за данъка върху добавената стойност", materials[0].Title);
        Assert.Equal("https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=248036", materials[0].Url);
        Assert.True(GazetteParsers.HasNextPage(issue, "material_form"));
        Assert.False(GazetteParsers.HasNextPage(issue.Replace("value=\"1\" selected=\"selected\"", "value=\"1\"").Replace("value=\"2\"", "value=\"2\" selected=\"selected\""), "material_form"));

        const string dialog = """
            <a href="fileUploadShowing.jsp?idFileAtt=883844&amp;allowCache=true&amp;openDirectly=false" target="_blank">114_26.pdf</a>
            <a href="fileUploadShowing.jsp?idFileAtt=883845&amp;allowCache=true&amp;openDirectly=false" target="_blank">114_26.rtf</a>
            """;
        var pdf = Assert.Single(GazetteParsers.ParseIssueFiles(dialog, "https://dv.parliament.bg/DVWeb/broeveList.faces"));
        Assert.True(pdf.IsPdf);
        Assert.Equal("883844", pdf.ExternalId);
        Assert.Equal("https://dv.parliament.bg/DVWeb/fileUploadShowing.jsp?idFileAtt=883844&allowCache=true&openDirectly=false", pdf.Url);

        const string rss = """<?xml version="1.0" encoding="UTF-8"?><rss version="2.0"><channel><title>br.getNomer()</title><item><title>НАРОДНО СЪБРАНИЕ</title><description>Закон за изменение и допълнение на Закона за данъка върху добавената стойност</description><link>https://dv.parliament.bg/DVWeb/materiali.faces?idObj=12764</link><pubDate>2026-12-18</pubDate></item></channel></rss>""";
        var item = Assert.Single(GazetteParsers.ParseRss(rss, "https://dv.parliament.bg/DVWeb/"));
        Assert.Equal(("12764", new DateOnly(2026, 12, 18)), (item.IssueObjectId, item.Date));
    }

    [Fact]
    public async Task Rss_failure_falls_back_to_the_issue_list_page()
    {
        var handler = new RoutingHandler(new()
        {
            ["https://dv.parliament.bg/rss-unconfirmed"] = (HttpStatusCode.NotFound, ""),
            ["https://dv.parliament.bg/DVWeb/broeveList.faces"] = (HttpStatusCode.OK, "<a href=\"broeveList.faces?idBroi=9\">брой 5 от 16.01.2027</a>"),
            ["https://dv.parliament.bg/DVWeb/index.faces"] = (HttpStatusCode.OK, "<p>начало</p>"),
        });
        var options = new RegulatorySourceOptions { GazetteRssUrl = "https://dv.parliament.bg/rss-unconfirmed" };
        var client = new StateGazetteClient(new HttpClient(handler), options, new RetryPolicy(1));
        var log = new List<string>();
        var issues = await client.ListIssuesAsync(log.Add, default);
        Assert.Equal(5, Assert.Single(issues).Number);
        Assert.Contains(log, l => l.Contains("RSS"));
    }

    private sealed class RoutingHandler(Dictionary<string, (HttpStatusCode, string)> routes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (code, body) = routes.TryGetValue(request.RequestUri!.ToString(), out var r) ? r : (HttpStatusCode.NotFound, "");
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "text/html"), RequestMessage = request });
        }
    }
}
