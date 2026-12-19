using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace AccAI.Tests.Nomenclatures;

/// <summary>One record read from an original official document: code, name, level and parent.</summary>
public sealed record OriginalRecord(string Code, string Name, string Level, string? Parent);

/// <summary>
/// Readers of the original official files in docs/official-sources that share no code with tools/nomenclatures/*.py
/// (Python HTMLParser and pdftotext there; regular expressions over the HTML and PdfPig word positions here). The tests
/// compare every record they read with the shipped datasets, so an error of an importer cannot hide behind itself.
/// </summary>
public static class IndependentOriginalValidators
{
    private static string Spaces(string s) => Regex.Replace(s.Replace('\u00a0', ' '), @"\s+", " ").Trim();

    // ------------------------------------------------------------------ КИД-2025, State Gazette HTML

    /// <summary>
    /// Every row of the КИД-2025 tables of the Gazette page (ДВ, бр. 106/2024), after the heading
    /// "Класификация на икономическите дейности – структура". Codes are returned exactly as typed in the Gazette,
    /// including the section letters typed in Cyrillic; the caller decides how to compare them.
    /// </summary>
    public static List<(string Code, string Name)> KidRowsFromGazetteHtml(string path)
    {
        var html = File.ReadAllText(path, Encoding.UTF8);
        var at = html.IndexOf("структура", StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException("Заглавието на структурата на КИД-2025 не е намерено.");
        var rows = new List<(string, string)>();
        foreach (Match tr in Regex.Matches(html[at..], @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var cells = Regex.Matches(tr.Groups[1].Value, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                .Select(td => Spaces(WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(td.Groups[1].Value, @"<br\s*/?>", " ", RegexOptions.IgnoreCase), "<[^>]+>", ""))))
                .Where(c => c.Length > 0).ToList();
            if (cells.Count == 0) continue;
            if (cells[0].StartsWith("Код", StringComparison.Ordinal)) continue; // repeated header rows
            if (cells.Count != 2) throw new InvalidDataException("Неразпознат ред на КИД-2025: " + string.Join(" | ", cells));
            rows.Add((cells[0], cells[1]));
        }
        return rows;
    }

    /// <summary>Level and parent of a КИД code derived from its form and the order of the rows (sections contain the divisions that follow them).</summary>
    public static List<OriginalRecord> KidRecords(IEnumerable<(string Code, string Name)> rows, Func<string, string> latinSection)
    {
        var list = new List<OriginalRecord>();
        string? section = null;
        foreach (var (raw, name) in rows)
        {
            var code = raw.Length == 1 ? latinSection(raw) : raw;
            if (Regex.IsMatch(code, "^[A-Z]$")) { section = code; list.Add(new(code, name, "Сектор", null)); }
            else if (Regex.IsMatch(code, @"^\d\d$")) list.Add(new(code, name, "Раздел", section));
            else if (Regex.IsMatch(code, @"^\d\d\.\d$")) list.Add(new(code, name, "Група", code[..2]));
            else if (Regex.IsMatch(code, @"^\d\d\.\d\d$")) list.Add(new(code, name, "Клас", code[..4]));
            else throw new InvalidDataException($"Невалиден код на КИД-2025 „{raw}“ ({name}).");
        }
        return list;
    }

    // ------------------------------------------------------------------ PDF reading by word positions

    /// <summary>The text lines of a page: words grouped by baseline, left to right, optionally only words whose left edge is in [minX, maxX).</summary>
    public static List<(double Y, double X, string Text)> Lines(Page page, double minX = double.MinValue, double maxX = double.MaxValue)
    {
        var words = page.GetWords().Where(w => w.BoundingBox.Left >= minX && w.BoundingBox.Left < maxX && !string.IsNullOrWhiteSpace(w.Text)).ToList();
        var lines = new List<(double Y, List<Word> Words)>();
        foreach (var w in words.OrderByDescending(w => w.BoundingBox.Bottom))
        {
            var y = w.BoundingBox.Bottom;
            var line = lines.FirstOrDefault(l => Math.Abs(l.Y - y) < 2.0);
            if (line.Words is null) lines.Add((y, [w])); else line.Words.Add(w);
        }
        return lines.Select(l => (l.Y, l.Words.Min(w => w.BoundingBox.Left), Spaces(string.Join(" ", l.Words.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)))))
            .OrderByDescending(l => l.Y).ToList();
    }

    // ------------------------------------------------------------------ НКПД-2011, МТСП PDF

    /// <summary>
    /// Every code line of the МТСП list of occupations in force from 01.01.2026: class (1 digit), subclass (2),
    /// group (3), unit group (4) and occupation ("NNNN NNNN"). Lines before the column header and page numbers are
    /// skipped; any other line that is not a code line is returned in <paramref name="unparsed"/>.
    /// </summary>
    public static List<(string Code, string Name)> NkpdRowsFromPdf(string path, List<string> unparsed)
    {
        var rows = new List<(string, string)>();
        using var pdf = PdfDocument.Open(path);
        var started = false;
        foreach (var page in pdf.GetPages())
        {
            foreach (var (_, _, text) in Lines(page))
            {
                if (!started) { started = text.StartsWith("Код", StringComparison.Ordinal) && text.Contains("Наименование"); continue; }
                if (Regex.IsMatch(text, @"^\d{1,3}$")) continue; // page number
                var m = Regex.Match(text, @"^(\d{4}) (\d{4}) (\S.*)$");
                if (m.Success) { rows.Add((m.Groups[1].Value + m.Groups[2].Value, m.Groups[3].Value)); continue; }
                m = Regex.Match(text, @"^(\d{1,4}) (\D.*)$");
                if (m.Success) { rows.Add((m.Groups[1].Value, m.Groups[2].Value)); continue; }
                unparsed.Add($"стр. {page.Number}: {text}");
            }
        }
        return rows;
    }

    public static List<OriginalRecord> NkpdRecords(IEnumerable<(string Code, string Name)> rows)
    {
        var list = rows.ToList();
        var codes = list.Select(r => r.Code).ToHashSet();
        return list.Select(r =>
        {
            var level = r.Code.Length switch { 1 => "Клас", 2 => "Подклас", 3 => "Група", 4 => "Единична група", 8 => "Длъжност", _ => "?" };
            string? parent = r.Code.Length switch
            {
                1 => null,
                8 => r.Code[..4],
                // The nearest existing higher level (the official list omits a few intermediate levels).
                _ => Enumerable.Range(1, r.Code.Length - 1).Reverse().Select(n => r.Code[..n]).FirstOrDefault(codes.Contains),
            };
            return new OriginalRecord(r.Code, r.Name, level, parent);
        }).ToList();
    }

    // ------------------------------------------------------------------ КИД-2025, printed Gazette PDF (two columns)

    /// <summary>
    /// The КИД codes of the printed pages 54–72 of ДВ, бр. 106/2024, read column by column, with the name text that
    /// follows each code up to the next code (hyphenated line breaks included as printed). Only the КИД part of each
    /// page is read: from the heading "структура" on page 54 to the last class 99.00.
    /// </summary>
    public static List<(string Code, string Name)> KidRowsFromPrintedPdf(string path)
    {
        var rows = new List<(string Code, List<string> Name)>();
        using var pdf = PdfDocument.Open(path);
        var started = false; var done = false; var afterLast = false;
        var codeRx = new Regex(@"^([A-ZА-Я]|\d\d|\d\d\.\d|\d\d\.\d\d)(?: (.*))?$");
        foreach (var page in pdf.GetPages())
        {
            var mid = page.Width / 2;
            foreach (var (minX, maxX) in new[] { (double.MinValue, mid), (mid, double.MaxValue) })
            {
                foreach (var (_, _, text) in Lines(page, minX, maxX))
                {
                    if (done) break;
                    if (!started) { started = text.Contains("структура"); continue; }
                    if (text.StartsWith("Код по", StringComparison.Ordinal) || text is "КИД-" or "2025" || text.StartsWith("Наименование на позицията", StringComparison.Ordinal) ||
                        text.StartsWith("КИД- Наименование", StringComparison.Ordinal) || PageHeader.IsMatch(text))
                        continue;
                    if (afterLast)
                    {
                        // After 99.00 only the continuation of its own name (a word broken at the line end) belongs to КИД.
                        if (text.Length > 0 && char.IsLower(text[0])) rows[^1].Name.Add(text);
                        done = true;
                        continue;
                    }
                    var m = codeRx.Match(text);
                    // A single capital letter is a section only when its name is in capitals (a line may start with "В").
                    if (m.Success && m.Groups[1].Value.Length == 1 && !(m.Groups[2].Value is { Length: > 0 } n && n == n.ToUpperInvariant())) m = Match.Empty;
                    if (m.Success) rows.Add((m.Groups[1].Value, [m.Groups[2].Value]));
                    else if (rows.Count > 0) rows[^1].Name.Add(text);
                    if (rows.Count > 0 && rows[^1].Code == "99.00") afterLast = true;
                }
            }
        }
        return rows.Select(r => (r.Code, Spaces(string.Join(" ", r.Name)))).ToList();
    }

    /// <summary>Running head of a Gazette page, also when the two columns cut it in parts ("ДЪРЖАВЕН", "ВЕСТНИК", "БРОЙ 106", "С Т Р. 5 5").</summary>
    private static readonly Regex PageHeader = new(@"^(?:(?:ДЪРЖАВЕН|ВЕСТНИК|НЕОФИЦИАЛЕН|РАЗДЕЛ|БРОЙ \d+|С ?Т ?Р\.(?: ?\d)+|СТР\. ?\d+)\s*)+$");

    /// <summary>Letters and digits only, upper case: equal for the printed text with its hyphenated breaks and the electronic text.</summary>
    public static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
