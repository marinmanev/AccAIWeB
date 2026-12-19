using AccAI.Core.Regulatory;
using AccAI.Data.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests.Regulatory;

/// <summary>Phase 3: what the analyzer extracts, how it is verified against the original, and when it goes to legal review.</summary>
public class RegulatoryAnalysisTests
{
    private static ParsedAct Parse(string text, DateOnly? gazette = null) =>
        AmendmentParser.Parse([text], "https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=1", gazette ?? new DateOnly(2026, 12, 8));

    [Fact]
    public void Amendment_of_a_single_paragraph_names_article_paragraph_old_and_new_text()
    {
        var act = Parse(Acts.VatAmendment);
        var f = Assert.Single(act.Findings, x => x.Kind == FindingKind.Amended);
        Assert.Equal("96", f.Article);
        Assert.Equal("1", f.Paragraph);
        Assert.Equal("51 130 евро", f.OldText);
        Assert.Equal("60 000 евро", f.NewText);
        Assert.Equal("§ 1", f.Section);
        Assert.Contains("думите „51 130 евро“ се заменят с „60 000 евро“", f.Excerpt);
        Assert.Equal(1, f.Page);
    }

    [Fact]
    public void Repeal_of_an_article_and_of_a_paragraph_are_recognised()
    {
        var act = Parse(Acts.VatAmendment);
        var repealed = act.Findings.Where(x => x.Kind == FindingKind.Repealed).ToList();
        Assert.Contains(repealed, x => x.Article == "15" && x.Paragraph is null && x.Section == "§ 3");
        Assert.Contains(repealed, x => x.Article == "96" && x.Paragraph == "3");
    }

    [Fact]
    public void New_article_carries_its_new_text()
    {
        var act = Parse(Acts.VatAmendment);
        var added = Assert.Single(act.Findings, x => x.Kind == FindingKind.Added);
        Assert.Equal("97г", added.Article);
        Assert.StartsWith("Чл. 97г. (1) Всяко лице", added.NewText);
    }

    [Fact]
    public void Transitional_provisions_and_deferred_entry_into_force_are_recognised()
    {
        var act = Parse(Acts.VatAmendment);
        Assert.Equal("Закон", act.ActType);
        Assert.StartsWith("ЗАКОН за изменение и допълнение на Закона за данъка върху добавената стойност", act.Title);
        Assert.True(act.HasTransitionalProvisions);
        Assert.Contains(act.Findings, x => x.Kind == FindingKind.Transitional && x.Section == "§ 4");
        Assert.Equal(new DateOnly(2027, 1, 1), act.EffectiveDate);
        Assert.True(act.HasDeferredEntry);
        // § 3 enters into force on promulgation: the gazette date, not a guess.
        Assert.Contains(act.Findings, x => x.Kind == FindingKind.EffectiveDate && x.Section == "§ 3" && x.EffectiveDate == new DateOnly(2026, 12, 8));
        Assert.Contains(act.Findings, x => x.Kind == FindingKind.Exception);
    }

    [Fact]
    public void Amendment_entering_into_force_immediately_uses_the_promulgation_date()
    {
        var act = Parse(Acts.ImmediateLabourAmendment, new DateOnly(2026, 12, 15));
        Assert.True(act.EntersIntoForceOnPromulgation);
        Assert.Equal(new DateOnly(2026, 12, 15), act.EffectiveDate);
        Assert.False(act.HasDeferredEntry);
        Assert.Empty(act.ReviewReasons);
    }

    [Fact]
    public void Immediate_entry_without_a_known_gazette_date_is_not_guessed()
    {
        var act = AmendmentParser.Parse([Acts.ImmediateLabourAmendment], "x", null);
        Assert.Null(act.EffectiveDate);
        Assert.Contains(act.ReviewReasons, r => r.Contains("Датата на влизане в сила"));
    }

    [Fact]
    public void A_law_without_an_effective_date_goes_to_legal_review_instead_of_a_computed_date()
    {
        var act = Parse(Acts.NoDateCorporateTax);
        Assert.Null(act.EffectiveDate);
        Assert.Contains(act.ReviewReasons, r => r.Contains("три дни след обнародването"));
    }

    [Fact]
    public void Minimum_wage_decree_gives_monthly_and_hourly_parameters_with_the_future_date()
    {
        var act = Parse(Acts.MinimumWageDecree, new DateOnly(2026, 11, 3));
        Assert.Equal("Постановление", act.ActType);
        Assert.Equal(new DateOnly(2027, 1, 1), act.EffectiveDate);
        var monthly = Assert.Single(act.Findings, f => f.RuleCode == RuleCatalog.MinimumWageMonthly);
        Assert.Equal(660m, monthly.Value);
        Assert.Equal("EUR", monthly.Unit);
        var hourly = Assert.Single(act.Findings, f => f.RuleCode == RuleCatalog.MinimumWageHourly);
        Assert.Equal(3.98m, hourly.Value);
    }

    [Fact]
    public void Areas_and_affected_modules_follow_the_title()
    {
        Assert.Contains(RegulatoryArea.Vat, RegulatoryAreaMap.Classify("Закон за изменение на Закона за данъка върху добавената стойност"));
        Assert.Contains(RegulatoryArea.CorporateIncomeTax, RegulatoryAreaMap.Classify("ЗИД на Закона за корпоративното подоходно облагане"));
        Assert.Contains(RegulatoryArea.SocialSecurityCode, RegulatoryAreaMap.Classify("Закон за изменение на Кодекса за социалното осигуряване"));
        Assert.Contains(RegulatoryArea.LabourCode, RegulatoryAreaMap.Classify("Закон за изменение на Кодекса на труда"));
        Assert.Contains(RegulatoryArea.Accounting, RegulatoryAreaMap.Classify("Закон за изменение на Закона за счетоводството"));
        Assert.Contains(RegulatoryArea.SaftAndNra, RegulatoryAreaMap.Classify("Заповед за стандартен одиторски файл за данъчни цели SAF-T"));
        Assert.Empty(RegulatoryAreaMap.Classify("Указ за награждаване с орден „Стара планина“"));

        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.Vat), m => m.Module == AppModule.Vat);
        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.CorporateIncomeTax), m => m.Module == AppModule.CorporateTax);
        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.SocialSecurityCode), m => m.Module == AppModule.Payroll);
        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.LabourCode), m => m.Module == AppModule.Hr);
        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.Accounting), m => m.Module == AppModule.Accounting);
        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.Depreciation), m => m.Module == AppModule.FixedAssets);
        Assert.Contains(RegulatoryAreaMap.Modules(RegulatoryArea.SaftAndNra), m => m.Module == AppModule.Saft);
    }

    [Fact]
    public void Redactions_are_compared_word_by_word_and_a_replacement_is_applied_only_when_unambiguous()
    {
        var diff = RedactionComparer.Compare("Прагът е 51 130 евро за годината.", "Прагът е 60 000 евро за годината.");
        Assert.Contains(diff, d => d.Op == DiffOp.Removed && d.Text == "51 130");
        Assert.Contains(diff, d => d.Op == DiffOp.Added && d.Text == "60 000");
        Assert.Equal("Прагът е 60 000 евро.", RedactionComparer.ApplyReplacement("Прагът е 51 130 евро.", "51 130 евро", "60 000 евро"));
        Assert.Null(RedactionComparer.ApplyReplacement("5 евро и 5 евро", "5 евро", "6 евро"));
    }

    [Fact]
    public async Task Every_finding_quotes_the_original_with_page_and_verification()
    {
        await using var k = RegulatoryKit.Create();
        var (doc, analysis) = await k.PublishAndAnalyzeAsync(Acts.VatAmendment, "500");
        Assert.NotEmpty(analysis.Findings);
        foreach (var f in analysis.Findings)
        {
            Assert.Equal(FindingVerification.FoundInSource, f.Verification);
            Assert.True(f.Page >= 1);
            Assert.False(string.IsNullOrWhiteSpace(f.Excerpt));
            Assert.Equal(doc.SourceUrl, f.Source);
            Assert.InRange(f.Confidence, 0m, 1m);
        }
    }

    [Fact]
    public async Task Ai_findings_with_invented_articles_or_text_are_discarded()
    {
        var ai = new FakeAi(_ => new AiResult("Закон", "x", "2027-01-01", "x",
        [
            // Real quote: kept.
            new("amended", "96", "1", null, 1, "думите „51 130 евро“ се заменят с „60 000 евро“", "51 130 евро", "60 000 евро", null, null, null, null, 0.95m),
            // Invented quote: not in the document.
            new("amended", "96", "2", null, 1, "думите „7 дни“ се заменят с „14 дни“", null, null, null, null, null, null, 0.99m),
            // Real quote, invented article number.
            new("repealed", "199", null, null, 1, "Член 15 се отменя", null, null, null, null, null, null, 0.9m),
            // Invented value.
            new("parameter", null, null, null, 1, "думите „51 130 евро“ се заменят с „60 000 евро“", null, null, "2027-01-01", "VAT_REGISTRATION_THRESHOLD", 65000m, "EUR", 0.9m),
        ]));
        await using var k = RegulatoryKit.Create(ai);
        var (_, analysis) = await k.PublishAndAnalyzeAsync(Acts.VatAmendment, "501");
        var fromAi = analysis.Findings.Where(f => f.Source.EndsWith("(AI)")).ToList();
        Assert.Equal(4, fromAi.Count);
        Assert.Single(fromAi, f => f.Verification == FindingVerification.FoundInSource);
        Assert.Equal(3, fromAi.Count(f => f.Verification == FindingVerification.NotFoundInSource));
        Assert.Equal(AnalysisStatus.NeedsLegalReview, analysis.Status);
        Assert.Contains("не са открити дословно", analysis.ReviewReasons);
        // A discarded value never becomes a rule version.
        Assert.False(await k.Db.RegulatoryRules.AnyAsync(r => r.Value == 65000m));
    }

    [Fact]
    public async Task Failed_ai_analysis_keeps_the_parser_results_and_goes_to_legal_review()
    {
        await using var k = RegulatoryKit.Create(new FakeAi(fail: true));
        var (_, analysis) = await k.PublishAndAnalyzeAsync(Acts.VatAmendment, "502");
        Assert.Equal(AnalysisStatus.NeedsLegalReview, analysis.Status);
        Assert.Contains("AI анализът е неуспешен", analysis.Error);
        Assert.Contains(analysis.Findings, f => f.Kind == FindingKind.Amended && f.Verification == FindingVerification.FoundInSource);
        // The logic proposal falls back to the template.
        var logic = await k.Db.RegulatoryChangeProposals.SingleAsync(p => p.Kind == RegulatoryChangeKind.Logic);
        Assert.Contains("Задължителни стъпки преди сливане", logic.TechnicalProposal);
    }

    [Fact]
    public async Task Instructions_inside_a_document_are_flagged_and_never_followed()
    {
        await using var k = RegulatoryKit.Create();
        var (_, analysis) = await k.PublishAndAnalyzeAsync(Acts.Injection, "503");
        Assert.True(analysis.InjectionSuspected);
        Assert.Equal(AnalysisStatus.NeedsLegalReview, analysis.Status);
        Assert.False(await k.Db.RegulatoryChangeProposals.AnyAsync(p => p.Status == RegulatoryApprovalStatus.Approved || p.Status == RegulatoryApprovalStatus.Active));
    }

    [Fact]
    public async Task Structural_changes_become_a_logic_proposal_with_modules_and_a_notification()
    {
        await using var k = RegulatoryKit.Create();
        var (doc, _) = await k.PublishAndAnalyzeAsync(Acts.VatAmendment, "504", 110, new DateOnly(2026, 12, 8));
        var p = await k.Db.RegulatoryChangeProposals.Include(x => x.AffectedModules).SingleAsync(x => x.DocumentId == doc.Id);
        Assert.Equal(RegulatoryChangeKind.Logic, p.Kind);
        Assert.Equal(RegulatoryArea.Vat, p.Area);
        Assert.Equal(RegulatoryApprovalStatus.NeedsLegalReview, p.Status);
        Assert.Contains(p.AffectedModules, m => m.Module == AppModule.Vat);
        Assert.Contains("чл. 96", p.Summary);
        var n = await k.Db.RegulatoryNotifications.SingleAsync();
        Assert.Contains("данъка върху добавената стойност", n.LawName);
        Assert.Equal("бр. 110/08.12.2026", n.GazetteIssue);
        Assert.Equal(new DateOnly(2027, 1, 1), n.EffectiveDate);
        Assert.Contains("ДДС", n.Modules);
        Assert.True(n.NeedsApproval);
    }
}
