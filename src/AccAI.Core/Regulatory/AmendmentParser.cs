using System.Text.RegularExpressions;

namespace AccAI.Core.Regulatory;

/// <summary>What the deterministic parser read from a normative act. Every finding quotes the original.</summary>
public sealed class ParsedAct
{
    public string ActType { get; set; } = "";
    public string Title { get; set; } = "";
    public DateOnly? PromulgationDate { get; set; }
    /// <summary>The act's general date of entry into force, or null when the text does not say.</summary>
    public DateOnly? EffectiveDate { get; set; }
    public string? EffectiveDateText { get; set; }
    public bool EntersIntoForceOnPromulgation { get; set; }
    /// <summary>Some provisions enter into force on a different date than the rest.</summary>
    public bool HasDeferredEntry { get; set; }
    public bool HasTransitionalProvisions { get; set; }
    public List<RegulatoryFinding> Findings { get; } = [];
    public List<string> ReviewReasons { get; } = [];
}

/// <summary>
/// Reads the structure of a Bulgarian normative act by the fixed wording that the drafting rules prescribe
/// (Указ № 883 за прилагане на ЗНА): "думите „…“ се заменят с „…“", "се отменя", "Създава се ал. 3", "влиза в
/// сила от …". It never fills in missing text: what it cannot read is left out and sent to legal review.
/// </summary>
public static partial class AmendmentParser
{
    public const string Name = "AccAI правен анализатор (шаблони по ЗНА) v1";
    private const string Q = "[„\"“”]";
    private const string NotQ = "[^„\"“”]";

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?=§\s*\d+[а-я]?\.\s)")] private static partial Regex SectionSplit();
    [GeneratedRegex(@"^§\s*(\d+[а-я]?)\.")] private static partial Regex SectionHead();
    [GeneratedRegex(@"\b[Чч]л\.\s*(\d+[а-я]?)")] private static partial Regex ArticleRef();
    [GeneratedRegex(@"\bал\.\s*(\d+)")] private static partial Regex ParagraphRef();
    [GeneratedRegex(@"\bт\.\s*(\d+[а-я]?)")] private static partial Regex PointRef();

    [GeneratedRegex(@"(?:думите|думата|числото|цифрата|текстът|изразът|абревиатурата)\s+" + Q + "(?<old>" + NotQ + "{1,400})" + Q +
                    @"\s+се\s+замен(?:ят|я)\s+с\s+" + Q + "(?<new>" + NotQ + "{0,400})" + Q)]
    private static partial Regex Replace();

    [GeneratedRegex(@"(?<what>Член|Чл\.|Алинея|Ал\.|ал\.|Точка|т\.|Т\.)\s*(?<num>\d+[а-я]?)\s+се\s+отменя")]
    private static partial Regex Repeal();

    [GeneratedRegex(@"(?:[Вв]\s+)?(?<what>[Чч]лен|[Чч]л\.|[Аа]линея|ал\.|[Тт]очка|т\.)\s*(?<num>\d+[а-я]?)\s+се\s+изменя\s+така:\s*" + Q + "(?<new>" + NotQ + "{1,3000})" + Q)]
    private static partial Regex AmendWhole();

    [GeneratedRegex(@"[Сс]ъздава(?:т)?\s+се\s+(?:нов[аио]?\s+)?(?<what>чл\.|член|ал\.|алинея|т\.|точка)\s*(?<num>\d+[а-я]?)(?:[^:„]{0,80}):?\s*(?:" + Q + "(?<new>" + NotQ + "{1,3000})" + Q + ")?")]
    private static partial Regex Add();

    [GeneratedRegex(@"(?<subject>[^.]{0,200}?)влиза(?:т)?\s+в\s+сила\s+(?:от\s+)?(?<when>деня\s+на\s+обнародването[^.]{0,60}|" + BulgarianLegalDates.Pattern + ")")]
    private static partial Regex Effective();

    [GeneratedRegex(@"[^.]{0,250}(?:не\s+се\s+прилага|с\s+изключение\s+на)[^.]{0,250}\.")]
    private static partial Regex ExceptionSentence();

    [GeneratedRegex(@"(?:п\s?р\s?е\s?х\s?о\s?д\s?н\s?и|з\s?а\s?к\s?л\s?ю\s?ч\s?и\s?т\s?е\s?л\s?н\s?[аи])\s+(?:и\s+з\s?а\s?к\s?л\s?ю\s?ч\s?и\s?т\s?е\s?л\s?н\s?и\s+)?р\s?а\s?з\s?п\s?о\s?р\s?е\s?д\s?б\s?[аи]", RegexOptions.IgnoreCase)]
    private static partial Regex TransitionalHeader();

    /// <summary>Statutory parameters the parser recognises, with the wording that introduces them.</summary>
    private static readonly (string Code, string Unit, Regex Pattern)[] Parameters =
    [
        (RuleCatalog.MinimumWageHourly, "EUR/h", new Regex(@"минимална\s+часова\s+работна\s+заплата[^;]{0,200}?(?<v>\d[\d\s\u00a0]*(?:,\d{1,2})?)\s*евро", RegexOptions.IgnoreCase)),
        (RuleCatalog.MinimumWageMonthly, "EUR", new Regex(@"минимална(?:та)?\s+месечна\s+работна\s+заплата[^;]{0,200}?(?<v>\d[\d\s\u00a0]*(?:,\d{1,2})?)\s*евро", RegexOptions.IgnoreCase)),
        (RuleCatalog.MaxInsurableIncome, "EUR", new Regex(@"максималн(?:ият|ия)\s+месечен\s+размер\s+на\s+осигурителния\s+доход[^;]{0,250}?(?<v>\d[\d\s\u00a0]*(?:,\d{1,2})?)\s*евро", RegexOptions.IgnoreCase)),
    ];

    /// <summary>Collapses whitespace inside each page, so matching and quoting do not depend on line breaks.</summary>
    public static List<string> Normalize(IEnumerable<string> pages) => pages.Select(p => Spaces().Replace(p, " ").Trim()).ToList();

    public static ParsedAct Parse(IReadOnlyList<string> rawPages, string sourceUrl, DateOnly? gazetteDate)
    {
        var pages = Normalize(rawPages);
        var act = new ParsedAct { PromulgationDate = gazetteDate };
        var text = string.Join(" ", pages);
        var pageStarts = new List<int>();
        var pos = 0;
        foreach (var p in pages) { pageStarts.Add(pos); pos += p.Length + 1; }
        int PageOf(int offset) { var i = pageStarts.FindLastIndex(s => s <= offset); return i < 0 ? 1 : i + 1; }

        RegulatoryFinding F(FindingKind kind, int offset, string excerpt, decimal confidence) => new()
        {
            Kind = kind, Page = PageOf(offset), Excerpt = excerpt.Trim(), Confidence = confidence,
            Verification = FindingVerification.Unverified, Source = sourceUrl,
        };

        ReadIdentity(text, act);
        if (act.Title.Length > 0)
            act.Findings.Add(F(FindingKind.ActIdentity, text.IndexOf(act.Title, StringComparison.Ordinal), act.Title, 0.9m));

        var transitionalAt = TransitionalHeader().Match(text) is { Success: true } th ? th.Index : int.MaxValue;
        act.HasTransitionalProvisions = transitionalAt != int.MaxValue;

        // Sections of an amending act (§ N.). An act without sections (a decree with "Член единствен") is one section.
        var sections = new List<(int Start, string Text)>();
        var offset = 0;
        foreach (var part in SectionSplit().Split(text))
        {
            sections.Add((offset, part));
            offset += part.Length;
        }

        foreach (var (start, s) in sections)
        {
            var sectionId = SectionHead().Match(s) is { Success: true } h ? "§ " + h.Groups[1].Value : null;
            var inTransitional = start >= transitionalAt;
            var before = act.Findings.Count;

            foreach (Match m in Replace().Matches(s))
            {
                var f = F(FindingKind.Amended, start + m.Index, Sentence(s, m), 0.9m);
                f.OldText = m.Groups["old"].Value.Trim();
                f.NewText = m.Groups["new"].Value.Trim();
                Locate(f, s, m.Index, sectionId);
                act.Findings.Add(f);
            }
            foreach (Match m in AmendWhole().Matches(s))
            {
                var f = F(FindingKind.Amended, start + m.Index, m.Value, 0.85m);
                f.NewText = m.Groups["new"].Value.Trim();
                Locate(f, s, m.Index, sectionId);
                SetUnit(f, m.Groups["what"].Value, m.Groups["num"].Value);
                act.Findings.Add(f);
            }
            foreach (Match m in Add().Matches(s))
            {
                var f = F(FindingKind.Added, start + m.Index, m.Value, m.Groups["new"].Success ? 0.85m : 0.6m);
                f.NewText = m.Groups["new"].Success ? m.Groups["new"].Value.Trim() : null;
                Locate(f, s, m.Index, sectionId);
                SetUnit(f, m.Groups["what"].Value, m.Groups["num"].Value);
                act.Findings.Add(f);
            }
            foreach (Match m in Repeal().Matches(s))
            {
                var f = F(FindingKind.Repealed, start + m.Index, Sentence(s, m), 0.9m);
                Locate(f, s, m.Index, sectionId);
                SetUnit(f, m.Groups["what"].Value, m.Groups["num"].Value);
                act.Findings.Add(f);
            }
            foreach (Match m in ExceptionSentence().Matches(s))
            {
                var f = F(FindingKind.Exception, start + m.Index, m.Value, 0.6m);
                Locate(f, s, m.Index, sectionId);
                act.Findings.Add(f);
            }
            if (inTransitional && sectionId is not null)
            {
                var excerpt = s.Length > 300 ? s[..300] : s;
                var f = F(FindingKind.Transitional, start, excerpt, 0.8m);
                f.Section = sectionId;
                act.Findings.Add(f);
            }
            if (inTransitional)
                for (var i = before; i < act.Findings.Count; i++)
                    act.Findings[i].Section ??= sectionId;
        }

        ReadEffectiveDates(text, act, F);
        ReadParameters(text, act, F);

        if (act.ActType.Length == 0) act.ReviewReasons.Add("Видът на нормативния акт не е разпознат.");
        if (act.EffectiveDate is null) act.ReviewReasons.Add("Датата на влизане в сила не е установена от текста.");
        if (act.HasDeferredEntry) act.ReviewReasons.Add("Част от разпоредбите влизат в сила на различна дата (отложено влизане в сила).");
        return act;
    }

    private static void ReadIdentity(string text, ParsedAct act)
    {
        // A law in the Gazette opens with the President's decree ("УКАЗ № N … Да се обнародва … Законът за …, приет от …
        // Народно събрание …"); the act itself starts at the next "ЗАКОН" in capitals, which is where its identity is read.
        var from = 0;
        var decree = Regex.Match(text.Length > 3000 ? text[..3000] : text, @"Да\s+се\s+обнародва");
        if (decree.Success && Regex.Match(text[decree.Index..], @"\b(ЗАКОН|КОДЕКС|РЕШЕНИЕ|ДЕКЛАРАЦИЯ|РАТИФИКАЦИЯ)\b") is { Success: true } act0)
            from = decree.Index + act0.Index;
        var rest0 = text[from..];
        var head = rest0.Length > 600 ? rest0[..600] : rest0;
        // The list of earlier amendments "(обн., ДВ, бр. …)" follows the title and can be longer than the title window.
        var cut = head.IndexOf("(обн.", StringComparison.Ordinal);
        if (cut > 0) head = head[..cut];
        var m = Regex.Match(head, @"(?<type>ЗАКОН|КОДЕКС|ПОСТАНОВЛЕНИЕ|НАРЕДБА|УКАЗ|РЕШЕНИЕ|ПРАВИЛНИК|ИНСТРУКЦИЯ|Закон|Постановление|Наредба|Указ|Решение|Правилник)\b(?<rest>[^§]{0,400}?)(?=(?:Министерският съвет|МИНИСТЕРСКИЯТ СЪВЕТ|Член|Чл\.|§|Глава|\bРАЗДЕЛ|$))");
        if (!m.Success) return;
        var type = m.Groups["type"].Value;
        act.ActType = char.ToUpper(type[0]) + type[1..].ToLowerInvariant();
        var title = Regex.Replace(type + m.Groups["rest"].Value, @"\s+", " ");
        var promulgated = title.IndexOf("(обн.", StringComparison.Ordinal);
        if (promulgated > 0) title = title[..promulgated];
        title = title.Trim().TrimEnd('.', ',', ';');
        act.Title = title.Length > 300 ? title[..300] : title;
    }

    private static void ReadEffectiveDates(string text, ParsedAct act, Func<FindingKind, int, string, decimal, RegulatoryFinding> f)
    {
        var dates = new List<(DateOnly? Date, bool General, Match M)>();
        foreach (Match m in Effective().Matches(text))
        {
            var subject = m.Groups["subject"].Value;
            var onPromulgation = m.Groups["when"].Value.StartsWith("деня", StringComparison.Ordinal);
            var date = onPromulgation ? act.PromulgationDate : BulgarianLegalDates.FromMatch(m);
            // "Законът/Постановлението/Наредбата влиза в сила" is the general rule; "§ 5 влиза в сила" is a deferred part.
            var general = Regex.IsMatch(subject, @"(Законът|Постановлението|Наредбата|Указът|Правилникът|Решението)\s*$|(Законът|Постановлението|Наредбата)\s+влиза", RegexOptions.None) ||
                          Regex.IsMatch(subject, @"(Законът|Постановлението|Наредбата|Указът|Правилникът)[^§]{0,80}$");
            var finding = f(FindingKind.EffectiveDate, m.Index, m.Value, onPromulgation && date is null ? 0.5m : 0.9m);
            finding.EffectiveDate = date;
            var sec = Regex.Match(subject, @"§\s*(\d+[а-я]?)");
            if (sec.Success) finding.Section = "§ " + sec.Groups[1].Value;
            act.Findings.Add(finding);
            if (onPromulgation) act.EntersIntoForceOnPromulgation = general || act.EntersIntoForceOnPromulgation;
            dates.Add((date, general, m));
        }

        var generalDate = dates.FirstOrDefault(d => d.General);
        if (generalDate.M is not null)
        {
            act.EffectiveDate = generalDate.Date;
            act.EffectiveDateText = generalDate.M.Value.Trim();
        }
        else if (dates.Count == 1)
        {
            act.EffectiveDate = dates[0].Date;
            act.EffectiveDateText = dates[0].M.Value.Trim();
        }
        // With "с изключение на § N, който влиза в сила от …" or several dates, some provisions are deferred.
        var distinct = dates.Where(d => d.Date is not null).Select(d => d.Date).Distinct().Count();
        act.HasDeferredEntry = distinct > 1 || (dates.Count > 1 && dates.Any(d => !d.General));
        if (act.EffectiveDate is null && act.ActType == "Закон" && dates.Count == 0)
            act.ReviewReasons.Add("Законът не посочва дата на влизане в сила; по чл. 5, ал. 5 от Конституцията той влиза в сила три дни след обнародването – да се потвърди от юрист.");
    }

    private static void ReadParameters(string text, ParsedAct act, Func<FindingKind, int, string, decimal, RegulatoryFinding> f)
    {
        foreach (var (code, unit, pattern) in Parameters)
        {
            foreach (Match m in pattern.Matches(text))
            {
                if (BulgarianLegalDates.Amount(m.Groups["v"].Value) is not decimal value || value <= 0) continue;
                var finding = f(FindingKind.Parameter, m.Index, m.Value, 0.7m);
                finding.RuleCode = code;
                finding.Value = value;
                finding.Unit = unit;
                finding.EffectiveDate = act.EffectiveDate;
                // The provision that states the value: "Член единствен", "Чл. 1" or the § of an amending act.
                var head = text[..m.Index];
                var art = Regex.Matches(head, @"(?:Член|Чл\.)\s+(единствен|\d+[а-я]?)").LastOrDefault();
                if (art is not null) finding.Article = art.Groups[1].Value;
                var sec = Regex.Matches(head, @"§\s*(\d+[а-я]?)\.\s").LastOrDefault();
                if (sec is not null && (art is null || sec.Index > art.Index)) finding.Section = "§ " + sec.Groups[1].Value;
                act.Findings.Add(finding);
            }
        }
    }

    /// <summary>The sentence (up to the next full stop) that contains the match, quoted verbatim.</summary>
    private static string Sentence(string s, Match m)
    {
        var end = s.IndexOf('.', m.Index + m.Length);
        var stop = end < 0 ? s.Length : Math.Min(end + 1, m.Index + m.Length + 300);
        return s[m.Index..stop];
    }

    private static void Locate(RegulatoryFinding f, string section, int at, string? sectionId)
    {
        f.Section = sectionId;
        var upTo = section[..Math.Min(section.Length, at + 1)];
        var art = ArticleRef().Matches(section[..Math.Min(section.Length, at + 60)]);
        if (art.Count > 0) f.Article = art[^1].Groups[1].Value;
        // Paragraph and point: only within the current sub-item ("1. В ал. 2 …"), so they do not leak from an earlier item.
        var itemStart = Regex.Matches(upTo, @"(?:^|\s)\d+\.\s").LastOrDefault()?.Index ?? 0;
        var window = section[itemStart..Math.Min(section.Length, at + 60)];
        var para = ParagraphRef().Matches(window);
        if (para.Count > 0) f.Paragraph = para[^1].Groups[1].Value;
        var point = PointRef().Matches(window);
        if (point.Count > 0) f.Point = point[^1].Groups[1].Value;
    }

    private static void SetUnit(RegulatoryFinding f, string what, string num)
    {
        switch (what.ToLowerInvariant().TrimEnd('.'))
        {
            case "член" or "чл": f.Article = num; f.Paragraph = null; f.Point = null; break;
            case "алинея" or "ал": f.Paragraph = num; f.Point = null; break;
            case "точка" or "т": f.Point = num; break;
        }
    }

    /// <summary>True when the excerpt occurs in the page text (whitespace-insensitive). Used to verify every finding.</summary>
    public static bool OccursIn(string excerpt, string pageText)
    {
        if (string.IsNullOrWhiteSpace(excerpt)) return false;
        var e = Spaces().Replace(excerpt, " ").Trim();
        var p = Spaces().Replace(pageText, " ");
        return p.Contains(e, StringComparison.Ordinal);
    }
}
