using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AccAI.Core.Regulatory;

namespace AccAI.Data.Regulatory;

/// <param name="PdfPostBack">For dv.parliament.bg: the JSF link that opens the "Изтегли броя" dialog (form|link|param=value).</param>
public sealed record GazetteIssueRef(int Year, int Number, DateOnly? Date, bool Extraordinary, string Url, string? ExternalId, string? PdfPostBack = null);

public sealed record GazetteMaterialRef(string Title, string Url, string? ExternalId, bool IsPdf);

public sealed record FetchedFile(byte[] Content, string ContentType, string Url);

/// <summary>Where new State Gazette issues and their materials come from. The real one reads dv.parliament.bg.</summary>
public interface IGazetteSource
{
    /// <summary>The newest issues, from the RSS feed when one is configured and works, else from the issue list page.</summary>
    Task<IReadOnlyList<GazetteIssueRef>> ListIssuesAsync(Action<string> log, CancellationToken ct);
    Task<IReadOnlyList<GazetteMaterialRef>> ListMaterialsAsync(GazetteIssueRef issue, CancellationToken ct);
    Task<FetchedFile> DownloadAsync(string url, CancellationToken ct);
}

/// <summary>Addresses of the official sources. Only addresses checked against the real sites belong here.</summary>
public sealed class RegulatorySourceOptions
{
    public string GazetteBaseUrl { get; set; } = "https://dv.parliament.bg/DVWeb/";
    /// <summary>The page that lists the issues of the State Gazette.</summary>
    public string GazetteIssueListUrl { get; set; } = "https://dv.parliament.bg/DVWeb/broeveList.faces";
    /// <summary>The start page, which shows the latest issue and its official section.</summary>
    public string GazetteHomeUrl { get; set; } = "https://dv.parliament.bg/DVWeb/index.faces";
    /// <summary>
    /// The official RSS feed (confirmed 19.12.2026: text/xml, one item per material of the newest issue, link materiali.faces?idObj=N;
    /// no issue number, and the channel title is mis-encoded). A second signal only; empty disables it.
    /// </summary>
    public string? GazetteRssUrl { get; set; } = "https://dv.parliament.bg/DVWeb/rss_newspaper.jsp";
    /// <summary>Pages of NRA, NSSI, MinFin and EUR-Lex watched for changes (hash of the page).</summary>
    public List<WatchedPage> WatchedPages { get; set; } = [];
    public string UserAgent { get; set; } = "AccAIWeB-RegulatoryMonitor/1.0 (+https://github.com/marinmanev/accaiweb)";
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Largest file downloaded (bytes).</summary>
    public long MaxDownloadBytes { get; set; } = 50 * 1024 * 1024;
}

public sealed class WatchedPage
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public RegulatorySourceKind Kind { get; set; } = RegulatorySourceKind.Nra;
    /// <summary>Content: archive the page and report changes. Reachability: only record whether the source answers.</summary>
    public WatchMode Mode { get; set; } = WatchMode.Content;
}

/// <summary>
/// Reads dv.parliament.bg as it works (checked 19.12.2026): the issue list broeveList.faces carries, for each issue,
/// the number, date and object id in JSF links (oamSubmitForm … ['broi_','114'],['idObj','12764'],['date_izd_','2026-12-18']);
/// materiali.faces?idObj=N lists the official section (30 per page, further pages by JSF postback); each material is
/// showMaterialDV.jsp?idMat=N; the issue PDF is fileUploadShowing.jsp?idFileAtt=N, offered after the "Изтегли броя" postback.
/// The RSS feed rss_newspaper.jsp lists the materials of the newest issue but carries no issue number, so it is only a
/// second signal; the issue list page is always read.
/// </summary>
public sealed partial class StateGazetteClient(HttpClient http, RegulatorySourceOptions options, RetryPolicy retry) : IGazetteSource
{
    private const int MaxMaterialPages = 10;

    public async Task<IReadOnlyList<GazetteIssueRef>> ListIssuesAsync(Action<string> log, CancellationToken ct)
    {
        List<GazetteParsers.RssItem> rss = [];
        if (!string.IsNullOrWhiteSpace(options.GazetteRssUrl))
        {
            try
            {
                rss = GazetteParsers.ParseRss(Decode(await DownloadAsync(options.GazetteRssUrl, ct)), options.GazetteBaseUrl);
                if (rss.Count > 0) log($"RSS: {rss.Count} материала, най-нов idObj {rss[0].IssueObjectId} от {rss[0].Date:dd.MM.yyyy}.");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Xml.XmlException or InvalidOperationException)
            {
                log($"RSS емисията е недостъпна ({e.Message}); използва се списъкът с броеве.");
            }
        }
        var issues = new List<GazetteIssueRef>();
        Exception? failure = null;
        foreach (var url in new[] { options.GazetteIssueListUrl, options.GazetteHomeUrl }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct())
        {
            try { issues.AddRange(GazetteParsers.ParseIssueList(Decode(await DownloadAsync(url, ct)), url)); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                failure ??= e;
                log($"{url}: {e.Message}");
            }
        }
        if (issues.Count == 0 && failure is not null) throw failure;
        foreach (var missing in rss.Select(r => r.IssueObjectId).Distinct().Where(id => id is not null && issues.All(i => i.ExternalId != id)))
            log($"RSS посочва брой с idObj {missing}, който още не е в списъка с броеве; ще бъде обработен при следващата проверка.");
        return issues.GroupBy(i => (i.Year, i.Number)).Select(g => g.OrderByDescending(i => i.PdfPostBack != null).ThenByDescending(i => i.ExternalId != null).First())
            .OrderByDescending(i => i.Year).ThenByDescending(i => i.Number).ToList();
    }

    public async Task<IReadOnlyList<GazetteMaterialRef>> ListMaterialsAsync(GazetteIssueRef issue, CancellationToken ct)
    {
        var html = Decode(await DownloadAsync(issue.Url, ct));
        var materials = GazetteParsers.ParseMaterials(html, issue.Url);
        // Further pages of the official section: JSF postback on the "next" link, in the same session.
        for (var page = 2; page <= MaxMaterialPages && GazetteParsers.HasNextPage(html, "material_form"); page++)
        {
            html = Decode(await PostBackAsync(issue.Url, html, "material_form", "material_form:next_", [], ct));
            var more = GazetteParsers.ParseMaterials(html, issue.Url).Where(m => materials.All(x => x.Url != m.Url)).ToList();
            if (more.Count == 0) break;
            materials.AddRange(more);
        }
        if (issue.PdfPostBack is { } pb)
        {
            var parts = pb.Split('|');
            var listUrl = options.GazetteIssueListUrl;
            var listPage = Decode(await DownloadAsync(listUrl, ct));
            var extra = parts.Skip(2).Select(p => p.Split('=', 2)).Where(p => p.Length == 2).Select(p => (p[0], p[1])).ToList();
            var dialog = Decode(await PostBackAsync(listUrl, listPage, parts[0], parts[1], extra, ct));
            materials.AddRange(GazetteParsers.ParseIssueFiles(dialog, listUrl).Where(m => materials.All(x => x.Url != m.Url)));
        }
        return materials;
    }

    public Task<FetchedFile> DownloadAsync(string url, CancellationToken ct) => SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), url, ct);

    /// <summary>Submits a JSF (MyFaces) form the way the site's oamSubmitForm script does.</summary>
    private Task<FetchedFile> PostBackAsync(string pageUrl, string html, string formId, string linkId, IEnumerable<(string, string)> extra, CancellationToken ct)
    {
        var (action, fields) = GazetteParsers.Form(html, formId) ?? throw new InvalidOperationException($"Формата {formId} не е намерена на {pageUrl}.");
        fields[formId + ":_idcl"] = linkId;
        foreach (var (k, v) in extra) fields[k] = v;
        var target = GazetteParsers.Absolute(pageUrl, action);
        return SendAsync(() => new HttpRequestMessage(HttpMethod.Post, target) { Content = new FormUrlEncodedContent(fields) }, target, ct);
    }

    private Task<FetchedFile> SendAsync(Func<HttpRequestMessage> make, string url, CancellationToken ct) => retry.ExecuteAsync(async t =>
    {
        using var request = make();
        request.Headers.UserAgent.ParseAdd(options.UserAgent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, t);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} от {url}", null, response.StatusCode);
        // EUR-Lex answers automated clients with 202 and a challenge page instead of the content: that is not a successful check.
        if (response.StatusCode == System.Net.HttpStatusCode.Accepted)
            throw new HttpRequestException($"HTTP 202 от {url}: съдържанието не е върнато (вероятно защита срещу автоматизирани заявки).", null, response.StatusCode);
        if (response.Content.Headers.ContentLength > options.MaxDownloadBytes)
            throw new InvalidOperationException($"Файлът {url} е по-голям от позволените {options.MaxDownloadBytes} байта.");
        var bytes = await response.Content.ReadAsByteArrayAsync(t);
        if (bytes.Length > options.MaxDownloadBytes)
            throw new InvalidOperationException($"Файлът {url} е по-голям от позволените {options.MaxDownloadBytes} байта.");
        return new FetchedFile(bytes, response.Content.Headers.ContentType?.ToString() ?? "", response.RequestMessage?.RequestUri?.ToString() ?? url);
    }, ct);

    private static string Decode(FetchedFile f)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var charset = Regex.Match(f.ContentType, @"charset=([\w-]+)", RegexOptions.IgnoreCase);
        if (!charset.Success)
        {
            var head = System.Text.Encoding.ASCII.GetString(f.Content, 0, Math.Min(f.Content.Length, 2048));
            charset = Regex.Match(head, @"(?:charset|encoding)=[""']?([\w-]+)", RegexOptions.IgnoreCase);
        }
        try { return (charset.Success ? System.Text.Encoding.GetEncoding(charset.Groups[1].Value) : System.Text.Encoding.UTF8).GetString(f.Content); }
        catch (ArgumentException) { return System.Text.Encoding.UTF8.GetString(f.Content); }
    }
}

/// <summary>
/// Parsers for the State Gazette pages. They look for the stable parts of the site's links (idBroi / idMat ids,
/// ".pdf") and for the wording "брой N от dd.mm.yyyy", not for page layout, so a redesign of the markup is less likely
/// to break them. Anything that does not match is skipped, never guessed.
/// </summary>
public static partial class GazetteParsers
{
    [GeneratedRegex(@"<a\b[^>]*?href\s*=\s*[""'](?<href>[^""']+)[""'][^>]*>(?<text>.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"(?:брой|бр\.)\s*(?<n>\d{1,3})(?:[^\d<]{0,40}?(?:от|/)\s*" + BulgarianLegalDates.Pattern + ")?", RegexOptions.IgnoreCase)]
    private static partial Regex IssueText();

    [GeneratedRegex(@"[?&](?:idBroi|broi_id|idbroi)=(?<id>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex IssueId();

    [GeneratedRegex(@"[?&](?:idMat|idmat)=(?<id>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MaterialId();

    [GeneratedRegex(@"oamSubmitForm\('(?<form>[\w:]+)','(?<link>[\w:]+)',null,\[\['broi_','(?<n>\d+)'\],\['idObj','(?<obj>\d+)'\],\['date_izd_','(?<date>\d{4}-\d{2}-\d{2})'\]")]
    private static partial Regex JsfIssue();

    [GeneratedRegex(@"oamSubmitForm\('(?<form>[\w:]+)','(?<link>[\w:]+)',null,\[\['id_','(?<obj>\d+)'\]\]\)")]
    private static partial Regex JsfIssueDownload();

    /// <summary>Issues on the list page: the JSF links of dv.parliament.bg, else plain links with "брой N от dd.mm.yyyy".</summary>
    public static List<GazetteIssueRef> ParseIssueList(string html, string pageUrl)
    {
        var result = new List<GazetteIssueRef>();
        var downloads = JsfIssueDownload().Matches(html).ToDictionary(m => m.Groups["obj"].Value, m => m, StringComparer.Ordinal);
        var jsf = JsfIssue().Matches(html).ToList();
        for (var i = 0; i < jsf.Count; i++)
        {
            var m = jsf[i];
            if (!DateOnly.TryParseExact(m.Groups["date"].Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) continue;
            var obj = m.Groups["obj"].Value;
            // The row text ("Брой 113, 16.12.2026 г. (извънреден)") is just before the link.
            var rowStart = Math.Max(0, html.LastIndexOf("<tr", m.Index, StringComparison.OrdinalIgnoreCase));
            var row = DocumentTextExtractor.HtmlToText(html[rowStart..m.Index]);
            string? pdf = downloads.TryGetValue(obj, out var d) ? $"{d.Groups["form"].Value}|{d.Groups["link"].Value}|id_={obj}" : null;
            result.Add(new GazetteIssueRef(date.Year, int.Parse(m.Groups["n"].Value), date, row.Contains("извънреден", StringComparison.OrdinalIgnoreCase),
                Absolute(pageUrl, "materiali.faces?idObj=" + obj), obj, pdf));
        }
        if (result.Count > 0) return result.GroupBy(x => (x.Year, x.Number)).Select(g => g.First()).ToList();

        foreach (Match a in Anchor().Matches(html))
        {
            var href = WebUtility.HtmlDecode(a.Groups["href"].Value);
            var text = DocumentTextExtractor.HtmlToText(a.Groups["text"].Value);
            var id = IssueId().Match(href);
            var around = DocumentTextExtractor.HtmlToText(html.Substring(Math.Max(0, a.Index - 200), Math.Min(html.Length - Math.Max(0, a.Index - 200), a.Length + 400)));
            var m = IssueText().Match(text);
            if (!m.Success && id.Success) m = IssueText().Match(around);
            if (!m.Success || (!id.Success && !href.Contains("broi", StringComparison.OrdinalIgnoreCase))) continue;
            var number = int.Parse(m.Groups["n"].Value);
            var date = m.Groups["y"].Success ? BulgarianLegalDates.FromMatch(m) : null;
            var year = date?.Year ?? YearFrom(around) ?? 0;
            if (year == 0 || number <= 0) continue;
            var extraordinary = (text + around).Contains("извънреден", StringComparison.OrdinalIgnoreCase);
            result.Add(new GazetteIssueRef(year, number, date, extraordinary, Absolute(pageUrl, href), id.Success ? id.Groups["id"].Value : null));
        }
        return result.GroupBy(i => (i.Year, i.Number)).Select(g => g.First()).ToList();
    }

    /// <summary>
    /// Materials of the official section. On dv.parliament.bg the link text is "Преглед на материала" and the title
    /// (issuer in bold, then the act) is in the same table cell before the link.
    /// </summary>
    public static List<GazetteMaterialRef> ParseMaterials(string html, string pageUrl)
    {
        var result = new List<GazetteMaterialRef>();
        foreach (Match a in Anchor().Matches(html))
        {
            var href = WebUtility.HtmlDecode(a.Groups["href"].Value);
            var text = DocumentTextExtractor.HtmlToText(a.Groups["text"].Value).Trim();
            var mat = MaterialId().Match(href);
            var isPdf = href.Contains(".pdf", StringComparison.OrdinalIgnoreCase);
            if (!mat.Success && !isPdf) continue;
            if (mat.Success && (text.Length == 0 || text.Contains("Преглед на материала", StringComparison.OrdinalIgnoreCase)))
            {
                // The issuer is in <strong>, then the title; the page number sits in a nested table just before the link.
                var previous = result.Count > 0 ? html.LastIndexOf("idMat=" + result[^1].ExternalId, a.Index, StringComparison.Ordinal) : -1;
                var strong = html.LastIndexOf("<strong", a.Index, StringComparison.OrdinalIgnoreCase);
                var cell = strong > previous ? strong : Math.Max(html.LastIndexOf("<td", a.Index, StringComparison.OrdinalIgnoreCase), 0);
                var cellText = DocumentTextExtractor.HtmlToText(html[cell..a.Index]);
                cellText = Regex.Replace(cellText, @"\bстр\.\s*\d+", " ");
                cellText = Regex.Replace(cellText, @"\bстр\.\s*\d+\s*$", "").Trim();
                text = Regex.Replace(cellText, @"\s+", " ");
            }
            if (text.Length == 0) text = isPdf ? "PDF на броя" : "Материал " + mat.Groups["id"].Value;
            result.Add(new GazetteMaterialRef(text, Absolute(pageUrl, href), mat.Success ? mat.Groups["id"].Value : null, isPdf));
        }
        return result.GroupBy(m => m.Url).Select(g => g.First()).ToList();
    }

    /// <summary>PDF files of an issue in the "Изтегли броя" dialog (fileUploadShowing.jsp?idFileAtt=N … NNN_YY.pdf).</summary>
    public static List<GazetteMaterialRef> ParseIssueFiles(string html, string pageUrl) =>
        Anchor().Matches(html)
            .Where(a => a.Groups["href"].Value.Contains("fileUploadShowing.jsp", StringComparison.OrdinalIgnoreCase))
            .Select(a => (Href: WebUtility.HtmlDecode(a.Groups["href"].Value), Text: DocumentTextExtractor.HtmlToText(a.Groups["text"].Value).Trim()))
            .Where(a => a.Text.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(a => new GazetteMaterialRef("PDF на броя: " + a.Text, Absolute(pageUrl, a.Href), Regex.Match(a.Href, @"idFileAtt=(\d+)").Groups[1].Value, true))
            .ToList();

    public static bool HasNextPage(string html, string formId)
    {
        var select = Regex.Match(html, "<select[^>]*id=\"" + Regex.Escape(formId) + @":selectPageTop""[^>]*>(?<o>.*?)</select>", RegexOptions.Singleline);
        if (!select.Success) return false;
        var options = Regex.Matches(select.Groups["o"].Value, @"<option[^>]*value=""(\d+)""(?<sel>[^>]*selected)?").ToList();
        var current = options.FindIndex(o => o.Groups["sel"].Success);
        return current >= 0 && current < options.Count - 1;
    }

    /// <summary>A form's action and hidden fields (including javax.faces.ViewState), for a JSF postback.</summary>
    public static (string Action, Dictionary<string, string> Fields)? Form(string html, string formId)
    {
        var m = Regex.Match(html, "<form[^>]*id=\"" + Regex.Escape(formId) + "\"[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline);
        if (!m.Success) return null;
        var action = Regex.Match(m.Value, @"action=""(?<a>[^""]*)""").Groups["a"].Value;
        var fields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(m.Groups["body"].Value, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
        {
            if (!Regex.IsMatch(input.Value, @"type=""hidden""", RegexOptions.IgnoreCase)) continue;
            var name = Regex.Match(input.Value, @"name=""(?<n>[^""]*)""").Groups["n"].Value;
            if (name.Length == 0) continue;
            fields[name] = WebUtility.HtmlDecode(Regex.Match(input.Value, @"value=""(?<v>[^""]*)""").Groups["v"].Value);
        }
        return (WebUtility.HtmlDecode(action), fields);
    }

    public sealed record RssItem(string Title, string Description, string Link, string? IssueObjectId, DateOnly? Date);

    /// <summary>Items of the RSS feed (rss_newspaper.jsp): one per material, linking to materiali.faces?idObj=N.</summary>
    public static List<RssItem> ParseRss(string xml, string baseUrl)
    {
        var doc = XDocument.Parse(xml, LoadOptions.None);
        var result = new List<RssItem>();
        foreach (var item in doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry"))
        {
            string V(string n) => item.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value.Trim() ?? "";
            var linkEl = item.Elements().FirstOrDefault(e => e.Name.LocalName == "link");
            var link = linkEl?.Attribute("href")?.Value ?? linkEl?.Value ?? "";
            var obj = Regex.Match(link, @"idObj=(\d+)");
            var pub = Regex.Match(V("pubDate"), @"(\d{4})-(\d{2})-(\d{2})");
            DateOnly? date = pub.Success ? new DateOnly(int.Parse(pub.Groups[1].Value), int.Parse(pub.Groups[2].Value), int.Parse(pub.Groups[3].Value)) : null;
            result.Add(new RssItem(V("title"), V("description"), Absolute(baseUrl, link), obj.Success ? obj.Groups[1].Value : null, date));
        }
        return result;
    }

    private static int? YearFrom(string text)
    {
        var m = Regex.Match(text, @"\b(20\d{2})\b");
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    public static string Absolute(string pageUrl, string href) =>
        Uri.TryCreate(new Uri(pageUrl), href.Trim(), out var u) ? u.ToString() : href;
}
