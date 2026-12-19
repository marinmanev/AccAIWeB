using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AccAI.Core.Regulatory;

namespace AccAI.Data.Regulatory;

/// <summary>Text of a document, page by page, and how it was obtained.</summary>
public sealed record ExtractedText(IReadOnlyList<string> Pages, TextExtractionMethod Method, RegulatoryDocumentStatus Status, string? Error)
{
    public string Joined => string.Join("\f", Pages);
    public static IReadOnlyList<string> Split(string? joined) => string.IsNullOrEmpty(joined) ? [] : joined.Split('\f');
}

/// <summary>
/// Optional OCR, used only when a PDF has no text layer. No engine is bundled (none is registered in Program.cs); the
/// document is then marked NeedsManualReview. A free engine (e.g. Tesseract) can be added later by registering an
/// implementation of this interface; nothing else in the module changes.
/// </summary>
public interface IOcrEngine
{
    Task<IReadOnlyList<string>?> RecognizeAsync(byte[] pdf, CancellationToken ct);
}

/// <summary>Gets text out of HTML and PDF. PDF text extraction first (PdfPig); OCR only as a fallback.</summary>
public static partial class DocumentTextExtractor
{
    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex ScriptOrStyle();
    [GeneratedRegex(@"<br\s*/?>|</p>|</div>|</tr>|</h\d>|</li>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"[ \t\u00a0]+")] private static partial Regex Blanks();
    [GeneratedRegex(@"\n\s*\n+")] private static partial Regex BlankLines();

    /// <summary>Minimum share of letters for text to count as readable (a broken encoding gives mostly symbols).</summary>
    private const double MinLetterShare = 0.5;

    public static string HtmlToText(string html)
    {
        var s = ScriptOrStyle().Replace(html, " ");
        s = Breaks().Replace(s, "\n");
        s = Tags().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = Blanks().Replace(s, " ");
        s = BlankLines().Replace(s, "\n");
        return s.Trim();
    }

    public static async Task<ExtractedText> ExtractAsync(byte[] content, string contentType, IOcrEngine? ocr, CancellationToken ct = default)
    {
        if (content.Length == 0) return new([], TextExtractionMethod.None, RegulatoryDocumentStatus.Corrupt, "Празен файл.");
        if (IsPdf(content, contentType)) return await PdfAsync(content, ocr, ct);

        var html = DecodeHtml(content, contentType);
        var text = contentType.Contains("html", StringComparison.OrdinalIgnoreCase) || html.Contains("<html", StringComparison.OrdinalIgnoreCase)
            ? HtmlToText(html) : html;
        var method = contentType.Contains("html", StringComparison.OrdinalIgnoreCase) ? TextExtractionMethod.Html : TextExtractionMethod.PlainText;
        if (!IsReadable(text)) return new([text], method, RegulatoryDocumentStatus.Corrupt, "Невалиден или нечетим текст.");
        return new([text], method, RegulatoryDocumentStatus.TextExtracted, null);
    }

    public static bool IsPdf(byte[] content, string contentType) =>
        contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase) ||
        (content.Length >= 5 && content[0] == '%' && content[1] == 'P' && content[2] == 'D' && content[3] == 'F' && content[4] == '-');

    private static async Task<ExtractedText> PdfAsync(byte[] content, IOcrEngine? ocr, CancellationToken ct)
    {
        List<string> pages;
        try
        {
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(content);
            pages = pdf.GetPages().Select(p => UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(p)).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new([], TextExtractionMethod.None, RegulatoryDocumentStatus.Corrupt, "Повреден PDF: " + e.Message);
        }
        var all = string.Join("\n", pages);
        if (IsReadable(all)) return new(pages, TextExtractionMethod.PdfText, RegulatoryDocumentStatus.TextExtracted, null);

        // No usable text layer (a scan): OCR only as a fallback, and only when an engine is configured.
        if (ocr is not null && await ocr.RecognizeAsync(content, ct) is { Count: > 0 } recognized && IsReadable(string.Join("\n", recognized)))
            return new(recognized, TextExtractionMethod.Ocr, RegulatoryDocumentStatus.TextExtracted, null);
        return new(pages, TextExtractionMethod.None, RegulatoryDocumentStatus.NeedsManualReview,
            ocr is null
                ? "PDF файлът няма извличаем текст и OCR не е включен: нужен е ръчен преглед на оригинала. Не е направен извод за липса на изменения."
                : "PDF файлът няма извличаем текст и OCR не го разчете: нужен е ръчен преглед на оригинала. Не е направен извод за липса на изменения.");
    }

    public static bool IsReadable(string text)
    {
        var t = text.Trim();
        if (t.Length < 20) return false;
        var letters = t.Count(char.IsLetter);
        var replacement = t.Count(c => c == '\uFFFD');
        return replacement < t.Length / 50 + 1 && letters >= (t.Length - t.Count(char.IsWhiteSpace)) * MinLetterShare;
    }

    private static string DecodeHtml(byte[] content, string contentType)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var charset = Regex.Match(contentType, @"charset=([\w-]+)", RegexOptions.IgnoreCase);
        if (!charset.Success)
        {
            var head = Encoding.ASCII.GetString(content, 0, Math.Min(content.Length, 2048));
            charset = Regex.Match(head, @"charset=[""']?([\w-]+)", RegexOptions.IgnoreCase);
        }
        try { return (charset.Success ? Encoding.GetEncoding(charset.Groups[1].Value) : Encoding.UTF8).GetString(content); }
        catch (ArgumentException) { return Encoding.UTF8.GetString(content); }
    }
}
