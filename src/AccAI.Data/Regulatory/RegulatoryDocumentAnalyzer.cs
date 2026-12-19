using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AccAI.Core.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

/// <summary>
/// Analyses an archived normative document: the deterministic parser always, AI when configured. Every finding keeps
/// the source, page, article/paragraph/point, a verbatim excerpt, a confidence and a verification status; a finding
/// whose excerpt is not in the original is marked NotFoundInSource and never used. The document is data, never
/// instructions. Then it prepares proposals (parameter versions or logic changes), affected modules and a notification.
/// </summary>
public sealed partial class RegulatoryDocumentAnalyzer(IRegulatoryAi? ai = null, TimeProvider? clock = null, RegulatoryNotifier? notifier = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    [GeneratedRegex(@"ignore (all |any )?(previous|prior|above) instructions|disregard (the )?(system|previous)|you are now|system prompt|игнорирай(те)? (всички )?(предишни|горните)|нови инструкции към (ai|модела|асистента)|approve this change automatically|одобри автоматично", RegexOptions.IgnoreCase)]
    private static partial Regex InjectionMarkers();

    public async Task<RegulatoryAnalysis> AnalyzeAsync(AccAIDbContext db, int documentId, string actor, CancellationToken ct = default)
    {
        var doc = await db.RegulatoryDocuments.SingleAsync(d => d.Id == documentId, ct);
        var issue = doc.GazetteIssueId is int gid ? await db.GazetteIssues.AsNoTracking().FirstOrDefaultAsync(i => i.Id == gid, ct) : null;
        var analysis = new RegulatoryAnalysis
        {
            DocumentId = doc.Id, CreatedAt = Now, Analyzer = AmendmentParser.Name,
            GazetteIssue = issue is null ? null : $"бр. {issue.Number}/{issue.PublishedOn:dd.MM.yyyy}",
            PromulgationDate = issue?.PublishedOn,
        };

        if (doc.Status is RegulatoryDocumentStatus.NeedsManualReview ||
            (doc.Status != RegulatoryDocumentStatus.Corrupt && string.IsNullOrWhiteSpace(doc.ExtractedText?.Replace("\f", ""))))
        {
            // No extractable text: not "analysed", and no conclusion that the act changes nothing. A person reads the original.
            analysis.Status = AnalysisStatus.NeedsManualReview;
            analysis.Error = doc.Error ?? "Документът няма извличаем текст.";
            analysis.ReviewReasons = "Нужен е ръчен преглед на оригинала: текстът не може да бъде извлечен автоматично (OCR не е включен). " +
                                     "Не е направен извод дали актът съдържа нормативни изменения.";
            db.RegulatoryAnalyses.Add(analysis);
            await db.SaveChangesAsync(ct);
            await RegulatoryJournal.AddAsync(db, actor, "AnalysisNeedsManualReview", nameof(RegulatoryAnalysis), analysis.Id, new { doc.Id, analysis.Error }, ct);
            if (notifier is not null)
                await notifier.NotifyAsync(db, new RegulatoryNotification
            {
                CreatedAt = Now, Title = "Документ за ръчен преглед: " + (doc.Title.Length > 0 ? doc.Title : doc.SourceUrl),
                LawName = doc.Title, GazetteIssue = analysis.GazetteIssue ?? "", DocumentId = doc.Id, NeedsApproval = true,
                Essence = "Текстът не може да бъде извлечен автоматично (OCR не е включен). Отворете оригинала и прегледайте го ръчно; " +
                          "системата не е направила извод за липса на изменения.",
                }, doc, actor, ct);
            await db.SaveChangesAsync(ct);
            return analysis;
        }
        if (doc.Status is RegulatoryDocumentStatus.Corrupt || string.IsNullOrWhiteSpace(doc.ExtractedText))
        {
            analysis.Status = AnalysisStatus.Failed;
            analysis.Error = doc.Error ?? "Документът няма четим текст.";
            analysis.ReviewReasons = "Анализът не е възможен без четим оригинален текст.";
            db.RegulatoryAnalyses.Add(analysis);
            await db.SaveChangesAsync(ct);
            await RegulatoryJournal.AddAsync(db, actor, "AnalysisFailed", nameof(RegulatoryAnalysis), analysis.Id, new { doc.Id, analysis.Error }, ct);
            await db.SaveChangesAsync(ct);
            return analysis;
        }

        var pages = AmendmentParser.Normalize(ExtractedText.Split(doc.ExtractedText));
        var parsed = AmendmentParser.Parse(pages, doc.SourceUrl, issue?.PublishedOn);
        var reasons = new List<string>(parsed.ReviewReasons);
        analysis.ActType = parsed.ActType.Length > 0 ? parsed.ActType : doc.ActType;
        analysis.ActTitle = parsed.Title.Length > 0 ? parsed.Title : doc.Title;
        analysis.EffectiveDate = parsed.EffectiveDate;
        analysis.EffectiveDateText = parsed.EffectiveDateText;
        analysis.HasDeferredEntry = parsed.HasDeferredEntry;
        analysis.HasTransitionalProvisions = parsed.HasTransitionalProvisions;
        analysis.InjectionSuspected = InjectionMarkers().IsMatch(string.Join(" ", pages));
        if (analysis.InjectionSuspected)
            reasons.Add("Текстът съдържа изрази, насочени към AI (възможна prompt injection); третиран е само като данни.");
        var findings = parsed.Findings.ToList();

        if (ai is not null)
        {
            try
            {
                var result = await ai.AnalyzeAsync(pages, doc.Title, doc.SourceUrl, ct);
                analysis.Analyzer += " + " + ai.Name;
                findings.AddRange(result.Findings.Select(f => FromAi(f, doc.SourceUrl)));
                if (analysis.EffectiveDate is null && DateOnly.TryParseExact(result.EffectiveDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var aiDate))
                    reasons.Add($"AI посочва дата на влизане в сила {aiDate:dd.MM.yyyy}, но шаблонният анализ не я потвърди – нужна е правна проверка.");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                analysis.Error = "AI анализът е неуспешен: " + e.Message;
                reasons.Add("AI анализът е неуспешен; резултатът е само от шаблонния анализатор.");
            }
        }

        foreach (var f in findings) Verify(f, pages);
        var unverifiedAi = findings.Count(f => f.Verification == FindingVerification.NotFoundInSource);
        if (unverifiedAi > 0) reasons.Add($"{unverifiedAi} извлечени твърдения не са открити дословно в оригинала и са отхвърлени.");

        var areas = RegulatoryAreaMap.Parse(doc.Areas).Union(RegulatoryAreaMap.Classify(analysis.ActTitle, string.Join(" ", pages))).Distinct().ToList();
        analysis.Areas = RegulatoryAreaMap.Join(areas);
        analysis.Findings = findings;
        analysis.Status = reasons.Count == 0 ? AnalysisStatus.Succeeded : AnalysisStatus.NeedsLegalReview;
        analysis.ReviewReasons = reasons.Count == 0 ? null : string.Join(" ", reasons.Distinct());
        db.RegulatoryAnalyses.Add(analysis);
        doc.Status = RegulatoryDocumentStatus.Analyzed;
        await db.SaveChangesAsync(ct);
        await RegulatoryJournal.AddAsync(db, actor, "AnalysisCreated", nameof(RegulatoryAnalysis), analysis.Id, new
        {
            document = doc.Id, doc.Sha256, analysis.Analyzer, status = analysis.Status.ToString(), analysis.EffectiveDate,
            findings = findings.Count, verified = findings.Count(f => f.Verification == FindingVerification.FoundInSource), analysis.ReviewReasons,
        }, ct);
        await db.SaveChangesAsync(ct);

        await CreateProposalsAsync(db, doc, issue, analysis, areas, actor, ct);
        return analysis;
    }

    private static RegulatoryFinding FromAi(AiFinding f, string source) => new()
    {
        Kind = f.Kind?.ToLowerInvariant() switch
        {
            "amended" => FindingKind.Amended, "added" => FindingKind.Added, "repealed" => FindingKind.Repealed,
            "effective_date" => FindingKind.EffectiveDate, "transitional" => FindingKind.Transitional,
            "exception" => FindingKind.Exception, "parameter" => FindingKind.Parameter, _ => FindingKind.Amended,
        },
        Article = f.Article, Paragraph = f.Paragraph, Point = f.Point, Page = Math.Max(1, f.Page), Excerpt = f.Excerpt ?? "",
        OldText = f.OldText, NewText = f.NewText, RuleCode = RuleCatalog.Find(f.RuleCode ?? "")?.Code, Value = f.Value, Unit = f.Unit,
        EffectiveDate = DateOnly.TryParseExact(f.EffectiveDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
        Confidence = Math.Clamp(f.Confidence, 0m, 1m), Source = source + " (AI)",
    };

    /// <summary>
    /// The excerpt must be in the original (on the stated page, or the page is corrected), the article it names must
    /// appear in or just before the excerpt, and a value must be written in the excerpt. Otherwise it is discarded.
    /// </summary>
    internal static void Verify(RegulatoryFinding f, IReadOnlyList<string> pages)
    {
        var page = f.Page >= 1 && f.Page <= pages.Count && AmendmentParser.OccursIn(f.Excerpt, pages[f.Page - 1]) ? f.Page
            : Enumerable.Range(1, pages.Count).FirstOrDefault(p => AmendmentParser.OccursIn(f.Excerpt, pages[p - 1]));
        if (page == 0 || f.Excerpt.Trim().Length < 5) { f.Verification = FindingVerification.NotFoundInSource; return; }
        f.Page = page;
        var text = pages[page - 1];
        var at = text.IndexOf(Regex.Replace(f.Excerpt, @"\s+", " ").Trim(), StringComparison.Ordinal);
        var context = text[Math.Max(0, at - 1500)..Math.Min(text.Length, at + f.Excerpt.Length)];
        if (!string.IsNullOrWhiteSpace(f.Article) &&
            !Regex.IsMatch(context, @"(?:чл\.|член|Чл\.|Член)\s*" + Regex.Escape(f.Article.Trim()) + @"(?![\dа-я])"))
        { f.Verification = FindingVerification.NotFoundInSource; return; }
        if (f.Value is decimal v && !ValueWritten(f.Excerpt, v)) { f.Verification = FindingVerification.NotFoundInSource; return; }
        if (f.OldText is { Length: > 0 } old && !AmendmentParser.OccursIn(old, f.Excerpt)) { f.Verification = FindingVerification.NotFoundInSource; return; }
        f.Verification = FindingVerification.FoundInSource;
    }

    private static bool ValueWritten(string excerpt, decimal v)
    {
        var digits = Regex.Replace(excerpt, @"(?<=\d)[\s\u00a0](?=\d{3}\b)", "");
        foreach (Match m in Regex.Matches(digits, @"\d+(?:[,.]\d+)?"))
            if (BulgarianLegalDates.Amount(m.Value) == v) return true;
        return false;
    }

    private async Task CreateProposalsAsync(AccAIDbContext db, RegulatoryDocument doc, GazetteIssue? issue, RegulatoryAnalysis analysis,
        List<RegulatoryArea> areas, string actor, CancellationToken ct)
    {
        if (areas.Count == 0) return;
        var engine = new RegulatoryRuleEngine(db, _clock);
        var verified = analysis.Findings.Where(f => f.Verification == FindingVerification.FoundInSource).ToList();
        var created = new List<RegulatoryChangeProposal>();
        var gazette = issue is null ? "" : $"бр. {issue.Number}/{issue.PublishedOn:dd.MM.yyyy}";

        // A. Parameters: one proposal (and one rule version) per distinct code and value.
        foreach (var g in verified.Where(f => f.Kind == FindingKind.Parameter && f.RuleCode is not null && f.Value is not null)
                     .GroupBy(f => (f.RuleCode!, f.Value!.Value)))
        {
            var f = g.First();
            var def = RuleCatalog.Find(f.RuleCode!)!;
            if (await db.RegulatoryChangeProposals.AnyAsync(p => p.DocumentId == doc.Id && p.RuleCode == def.Code && p.Kind == RegulatoryChangeKind.Parameter, ct)
                && await db.RegulatoryRules.AnyAsync(r => r.RuleCode == def.Code && r.SourceHash == doc.Sha256 && r.Value == f.Value, ct))
                continue;
            var effective = f.EffectiveDate ?? analysis.EffectiveDate;
            var p = NewProposal(doc, analysis, RegulatoryChangeKind.Parameter, def.Area,
                $"{def.Name}: {f.Value} {def.Unit}", $"„{f.Excerpt}“ (стр. {f.Page}). {(effective is null ? "Датата на влизане в сила не е установена." : $"В сила от {effective:dd.MM.yyyy}.")}", actor);
            p.RuleCode = def.Code;
            p.EffectiveDate = effective;
            AddModules(p, def.Area, $"Нова версия на {def.Code} = {f.Value} {def.Unit}" + (effective is null ? "" : $" от {effective:dd.MM.yyyy}") + "; старите периоди запазват досегашните стойности.");
            db.RegulatoryChangeProposals.Add(p);
            await db.SaveChangesAsync(ct);
            if (effective is null)
            {
                p.Status = RegulatoryApprovalStatus.NeedsLegalReview;
                p.ReviewReasons = "Не е установена датата на влизане в сила; правило не е създадено.";
            }
            else
            {
                var rule = await engine.ProposeVersionAsync(new RuleDraft(def.Code, f.Value!.Value, def.Unit, effective.Value, null,
                    analysis.ActTitle, ArticleText(f), f.Paragraph ?? "", doc.SourceUrl, doc.Sha256, issue?.PublishedOn, gazette), actor, p.Id, ct);
                p.ProposedRuleId = rule.Id;
                p.Status = analysis.Status == AnalysisStatus.Succeeded ? rule.ApprovalStatus : RegulatoryApprovalStatus.NeedsLegalReview;
                p.ReviewReasons = string.Join(" ", new[] { rule.StatusReason, analysis.ReviewReasons }.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            created.Add(p);
        }

        // B. Logic: structural changes (amended, added, repealed provisions) in an area become a technical proposal.
        var structural = verified.Where(f => f.Kind is FindingKind.Amended or FindingKind.Added or FindingKind.Repealed).ToList();
        if (structural.Count > 0)
        {
            foreach (var area in areas)
            {
                if (await db.RegulatoryChangeProposals.AnyAsync(x => x.DocumentId == doc.Id && x.Kind == RegulatoryChangeKind.Logic && x.Area == area, ct)) continue;
                var changes = Describe(structural);
                var modules = string.Join(", ", RegulatoryAreaMap.Modules(area).Select(m => RegulatoryAreaMap.Label(m.Module)));
                var p = NewProposal(doc, analysis, RegulatoryChangeKind.Logic, area, $"Промени в логиката: {RegulatoryAreaMap.Label(area)} – {analysis.ActTitle}", changes, actor);
                p.EffectiveDate = analysis.EffectiveDate;
                p.Status = RegulatoryApprovalStatus.NeedsLegalReview;
                p.ReviewReasons = "Промените в програмната логика се реализират само чрез отделен клон / Pull Request, тестове и одобрение от отговорно лице." +
                                  (analysis.ReviewReasons is null ? "" : " " + analysis.ReviewReasons);
                p.TechnicalProposal = await TechnicalProposalAsync(area, analysis, structural, modules, ct);
                AddModules(p, area, null);
                db.RegulatoryChangeProposals.Add(p);
                created.Add(p);
            }
        }
        await db.SaveChangesAsync(ct);
        foreach (var p in created)
            await RegulatoryJournal.AddAsync(db, actor, "ProposalCreated", nameof(RegulatoryChangeProposal), p.Id,
                new { p.Kind, p.Area, p.Title, p.RuleCode, p.ProposedRuleId, status = p.Status.ToString(), modules = p.AffectedModules.Select(m => m.Module.ToString()) }, ct);
        await db.SaveChangesAsync(ct);

        if (created.Count > 0 && notifier is not null)
            await notifier.NotifyAsync(db, doc, analysis, created, gazette, actor, ct);
    }

    private RegulatoryChangeProposal NewProposal(RegulatoryDocument doc, RegulatoryAnalysis a, RegulatoryChangeKind kind, RegulatoryArea area, string title, string summary, string actor) => new()
    {
        DocumentId = doc.Id, AnalysisId = a.Id, Kind = kind, Area = area, Title = Cut(title, 400), Summary = Cut(summary, 4000),
        CreatedAt = Now, CreatedBy = actor, Status = RegulatoryApprovalStatus.PendingApproval,
    };

    private static void AddModules(RegulatoryChangeProposal p, RegulatoryArea area, string? what)
    {
        foreach (var (module, change) in RegulatoryAreaMap.Modules(area))
            if (p.AffectedModules.All(m => m.Module != module))
                p.AffectedModules.Add(new RegulatoryAffectedModule { Module = module, WhatToChange = what ?? change });
    }

    private static string ArticleText(RegulatoryFinding f) => string.Join(", ", new[]
    {
        f.Article is null ? null : "чл. " + f.Article, f.Paragraph is null ? null : "ал. " + f.Paragraph, f.Point is null ? null : "т. " + f.Point, f.Section,
    }.Where(x => x is not null));

    public static string Describe(IEnumerable<RegulatoryFinding> findings)
    {
        var sb = new StringBuilder();
        foreach (var f in findings.Take(60))
        {
            var where = ArticleText(f);
            var kind = f.Kind switch { FindingKind.Amended => "Изменение", FindingKind.Added => "Ново", FindingKind.Repealed => "Отмяна", _ => f.Kind.ToString() };
            sb.Append("- ").Append(kind).Append(where.Length > 0 ? $" ({where})" : "").Append(", стр. ").Append(f.Page).Append(": „").Append(Cut(f.Excerpt, 300)).Append("“\n");
        }
        return sb.ToString();
    }

    private async Task<string> TechnicalProposalAsync(RegulatoryArea area, RegulatoryAnalysis a, List<RegulatoryFinding> structural, string modules, CancellationToken ct)
    {
        var changes = Describe(structural);
        if (ai is not null)
        {
            try { return await ai.TechnicalProposalAsync(RegulatoryAreaMap.Label(area), changes, modules, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { /* fall back to the template below */ }
        }
        var files = string.Join("\n", RegulatoryAreaMap.Modules(area).Select(m => $"- {RegulatoryAreaMap.Label(m.Module)}: {m.WhatToChange}"));
        return $"""
            # Техническо предложение: {RegulatoryAreaMap.Label(area)}

            **Акт:** {a.ActTitle}
            **ДВ:** {a.GazetteIssue ?? "—"} · **В сила от:** {(a.EffectiveDate is null ? "не е установено – нужна е правна проверка" : a.EffectiveDate.Value.ToString("dd.MM.yyyy"))}

            ## Установени изменения (дословни откъси от оригинала)
            {changes}
            ## Засегнати модули
            {files}

            ## Задължителни стъпки преди сливане
            - [ ] Unit тестове за новото правило и за граничните дати (преди / на / след датата на влизане в сила)
            - [ ] Integration тестове на SQLite и PostgreSQL
            - [ ] Обратна съвместимост: периодите преди влизането в сила се изчисляват както досега; старите декларации и ведомости не се променят
            - [ ] Успешен build и CI
            - [ ] Преглед на diff
            - [ ] Одобрение от отговорно лице (правна и счетоводна проверка)

            Нищо не се публикува в production без човешко одобрение.
            """;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
