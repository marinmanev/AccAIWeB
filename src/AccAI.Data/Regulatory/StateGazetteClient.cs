using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AccAI.Core.Regulatory;

namespace AccAI.Data.Regulatory;

public sealed record GazetteIssueRef(int Year, int Number, DateOnly? Date, bool Extraordinary, string Url, string? ExternalId);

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
    /// <summary>An official RSS feed, only when one is confirmed to exist. Empty: the issue list page is used.</summary>
    public string? GazetteRssUrl { get; set; }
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
}

/// <summary>Reads the State Gazette's own pages: the issue list, each issue's materials and the PDF files.</summary>
public sealed partial class StateGazetteClient(HttpClient http, RegulatorySourceOptions options, RetryPolicy retry) : IGazetteSource
{
    public async Task<IReadOnlyList<GazetteIssueRef>> ListIssuesAsync(Action<string> log, CancellationToken ct)
    {
        // RSS only when a feed was configured; the issue list page is always the fallback.
        if (!string.IsNullOrWhiteSpace(options.GazetteRssUrl))
        {
            try
            {
                var rss = await DownloadAsync(options.GazetteRssUrl, ct);
                var fromRss = GazetteParsers.ParseRss(DocumentTextDecode(rss), options.GazetteBaseUrl);
                if (fromRss.Count > 0) return fromRss;
                log("RSS емисията не съдържа броеве; използва се списъкът с броеве.");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Xml.XmlException)
            {
                log($"RSS емисията е недостъпна ({e.Message}); използва се списъкът с броеве.");
            }
        }
        var issues = new List<GazetteIssueRef>();
        foreach (var url in new[] { options.GazetteIssueListUrl, options.GazetteHomeUrl }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct())
        {
            try
            {
                var page = await DownloadAsync(url, ct);
                issues.AddRange(GazetteParsers.ParseIssueList(DocumentTextDecode(page), url));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                log($"{url}: {e.Message}");
                if (url == options.GazetteHomeUrl && issues.Count == 0) throw;
            }
        }
        return issues.GroupBy(i => (i.Year, i.Number)).Select(g => g.OrderByDescending(i => i.ExternalId != null).First())
            .OrderByDescending(i => i.Year).ThenByDescending(i => i.Number).ToList();
    }

    public async Task<IReadOnlyList<GazetteMaterialRef>> ListMaterialsAsync(GazetteIssueRef issue, CancellationToken ct)
    {
        var page = await DownloadAsync(issue.Url, ct);
        return GazetteParsers.ParseMaterials(DocumentTextDecode(page), issue.Url);
    }

    public Task<FetchedFile> DownloadAsync(string url, CancellationToken ct) => retry.ExecuteAsync(async t =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(options.UserAgent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, t);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} от {url}", null, response.StatusCode);
        if (response.Content.Headers.ContentLength > options.MaxDownloadBytes)
            throw new InvalidOperationException($"Файлът {url} е по-голям от позволените {options.MaxDownloadBytes} байта.");
        var bytes = await response.Content.ReadAsByteArrayAsync(t);
        if (bytes.Length > options.MaxDownloadBytes)
            throw new InvalidOperationException($"Файлът {url} е по-голям от позволените {options.MaxDownloadBytes} байта.");
        return new FetchedFile(bytes, response.Content.Headers.ContentType?.ToString() ?? "", response.RequestMessage?.RequestUri?.ToString() ?? url);
    }, ct);

    private static string DocumentTextDecode(FetchedFile f)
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

    public static List<GazetteIssueRef> ParseIssueList(string html, string pageUrl)
    {
        var result = new List<GazetteIssueRef>();
        foreach (Match a in Anchor().Matches(html))
        {
            var href = WebUtility.HtmlDecode(a.Groups["href"].Value);
            var text = DocumentTextExtractor.HtmlToText(a.Groups["text"].Value);
            var id = IssueId().Match(href);
            // Context around the link: the issue number and date are sometimes next to it, not inside it.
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

    public static List<GazetteMaterialRef> ParseMaterials(string html, string pageUrl)
    {
        var result = new List<GazetteMaterialRef>();
        foreach (Match a in Anchor().Matches(html))
        {
            var href = WebUtility.HtmlDecode(a.Groups["href"].Value);
            var text = DocumentTextExtractor.HtmlToText(a.Groups["text"].Value);
            var mat = MaterialId().Match(href);
            var isPdf = href.Contains(".pdf", StringComparison.OrdinalIgnoreCase);
            if (!mat.Success && !isPdf) continue;
            if (text.Length == 0) text = isPdf ? "PDF на броя" : "Материал " + mat.Groups["id"].Value;
            result.Add(new GazetteMaterialRef(text, Absolute(pageUrl, href), mat.Success ? mat.Groups["id"].Value : null, isPdf));
        }
        return result.GroupBy(m => m.Url).Select(g => g.First()).ToList();
    }

    /// <summary>Items of an RSS 2.0 or Atom feed that name an issue ("брой N от dd.mm.yyyy").</summary>
    public static List<GazetteIssueRef> ParseRss(string xml, string baseUrl)
    {
        var doc = XDocument.Parse(xml, LoadOptions.None);
        var items = doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry");
        var result = new List<GazetteIssueRef>();
        foreach (var item in items)
        {
            var title = item.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value ?? "";
            var linkEl = item.Elements().FirstOrDefault(e => e.Name.LocalName == "link");
            var link = linkEl?.Attribute("href")?.Value ?? linkEl?.Value ?? "";
            var m = IssueText().Match(title);
            if (!m.Success || !m.Groups["y"].Success) continue;
            var date = BulgarianLegalDates.FromMatch(m);
            if (date is null) continue;
            var id = IssueId().Match(link);
            result.Add(new GazetteIssueRef(date.Value.Year, int.Parse(m.Groups["n"].Value), date,
                title.Contains("извънреден", StringComparison.OrdinalIgnoreCase), Absolute(baseUrl, link), id.Success ? id.Groups["id"].Value : null));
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
