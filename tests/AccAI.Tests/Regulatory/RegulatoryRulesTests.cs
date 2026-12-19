using AccAI.Core.Payroll;
using AccAI.Core.Regulatory;
using AccAI.Data.Regulatory;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests.Regulatory;

/// <summary>Phases 4, 7 and 8: versioned rules, approval, protection against wrong updates, rollback and historical calculations.</summary>
public class RegulatoryRulesTests
{
    private const string Reviewer = "legal.reviewer@example.com";

    [Fact]
    public async Task Baseline_is_loaded_once_from_the_verified_tables()
    {
        await using var k = RegulatoryKit.Create();
        var added = await k.Engine(k.Db).SeedBaselineAsync();
        Assert.True(added > 40);
        Assert.Equal(0, await k.Engine().SeedBaselineAsync());
        var wage2027 = await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 3, 1));
        Assert.Equal(660m, wage2027!.Value);
        Assert.Contains("idMat=247238", wage2027.SourceUrl);
        var max = await k.Engine().ResolveAsync(RuleCatalog.MaxInsurableIncome, new DateOnly(2026, 8, 15));
        Assert.Equal(2300m, max!.Value);
        Assert.Null(await k.Engine().ResolveAsync(RuleCatalog.MaxInsurableIncome, new DateOnly(2027, 1, 15)));
    }

    [Fact]
    public async Task Approved_change_from_a_future_dated_decree_applies_only_from_its_date()
    {
        await using var k = RegulatoryKit.Create();
        var (_, analysis) = await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecree, "247238", 100, new DateOnly(2026, 11, 3));
        Assert.Equal(AnalysisStatus.Succeeded, analysis.Status);
        var proposal = await k.Db.RegulatoryChangeProposals.Include(p => p.AffectedModules)
            .SingleAsync(p => p.RuleCode == RuleCatalog.MinimumWageMonthly);
        Assert.Equal(RegulatoryApprovalStatus.PendingApproval, proposal.Status);
        Assert.Contains(proposal.AffectedModules, m => m.Module == AppModule.Payroll);
        var rule = await k.Db.RegulatoryRules.SingleAsync(r => r.Id == proposal.ProposedRuleId);
        Assert.Equal(new DateOnly(2027, 1, 1), rule.ValidFrom);
        Assert.Equal(new DateOnly(2026, 11, 3), rule.PublishedAt);
        Assert.Equal("бр. 100/03.11.2026", rule.GazetteIssue);
        Assert.Equal(RegulatoryApprovalStatus.PendingApproval, rule.ApprovalStatus);
        // Nothing is active before approval.
        Assert.Null(await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1)));

        await k.Engine().ApproveAsync(rule.Id, Reviewer);
        var active = await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1));
        Assert.Equal(660m, active!.Value);
        Assert.Equal(Reviewer, active.ApprovedBy);
        Assert.Null(await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2026, 12, 31)));
        Assert.Equal(RegulatoryApprovalStatus.Active, (await k.Db.RegulatoryChangeProposals.AsNoTracking().SingleAsync(p => p.Id == proposal.Id)).Status);
    }

    [Fact]
    public async Task Rejected_proposal_never_becomes_active()
    {
        await using var k = RegulatoryKit.Create();
        await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecree, "247238");
        var rule = await k.Db.RegulatoryRules.SingleAsync(r => r.RuleCode == RuleCatalog.MinimumWageMonthly);
        await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().RejectAsync(rule.Id, Reviewer, " "));
        await k.Engine().RejectAsync(rule.Id, Reviewer, "Стойността не е потвърдена от юрист.");
        await using var db = k.T.NewContext();
        var r = await db.RegulatoryRules.SingleAsync(x => x.Id == rule.Id);
        Assert.Equal(RegulatoryApprovalStatus.Rejected, r.ApprovalStatus);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().ApproveAsync(rule.Id, Reviewer));
        Assert.Contains("Rejected", ex.Errors[0]);
        Assert.Null(await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1)));
        Assert.Equal(RegulatoryApprovalStatus.Rejected, (await db.RegulatoryChangeProposals.SingleAsync(p => p.ProposedRuleId == rule.Id)).Status);
    }

    [Fact]
    public async Task Contradicting_documents_send_both_versions_to_legal_review()
    {
        await using var k = RegulatoryKit.Create();
        await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecree, "247238");
        await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecreeOther, "247239");
        await using var db = k.T.NewContext();
        var versions = await db.RegulatoryRules.Where(r => r.RuleCode == RuleCatalog.MinimumWageMonthly).OrderBy(r => r.Version).ToListAsync();
        Assert.Equal([660m, 680m], versions.Select(v => v.Value));
        Assert.Equal(RegulatoryApprovalStatus.NeedsLegalReview, versions[1].ApprovalStatus);
        Assert.Contains("противоречиви", versions[1].StatusReason);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().ApproveAsync(versions[0].Id, Reviewer));
        Assert.Contains(ex.Errors, e => e.Contains("противоречиви"));
        Assert.Equal(RegulatoryApprovalStatus.NeedsLegalReview, (await k.T.NewContext().RegulatoryRules.SingleAsync(r => r.Id == versions[0].Id)).ApprovalStatus);
    }

    [Fact]
    public async Task No_activation_without_verified_source_effective_date_legal_basis_or_another_persons_approval()
    {
        await using var k = RegulatoryKit.Create();
        await k.Engine(k.Db).SeedBaselineAsync();
        // No archived original.
        var noSource = await k.Engine().ProposeVersionAsync(new RuleDraft(RuleCatalog.MaxInsurableIncome, 2400m, "EUR", new DateOnly(2027, 1, 1), null,
            "ЗБДОО 2027", "чл. 9", "", "https://example.com/blog", null), "accountant@example.com");
        Assert.Equal(RegulatoryApprovalStatus.NeedsLegalReview, noSource.ApprovalStatus);
        Assert.Contains("Няма проверен оригинален източник", noSource.StatusReason);
        Assert.Contains("не е открита дословно", noSource.StatusReason);

        // Archived original, but no article: unclear legal basis.
        var (doc, _) = await k.PublishAndAnalyzeAsync(Acts.ImmediateLabourAmendment, "900");
        var noBasis = await k.Engine().ProposeVersionAsync(new RuleDraft(RuleCatalog.MaxInsurableIncome, 2400m, "EUR", new DateOnly(2027, 1, 1), null,
            "ЗБДОО 2027", "", "", doc.SourceUrl, doc.Sha256), "accountant@example.com");
        var reasons = await k.Engine().ReviewReasonsAsync(noBasis, reviewerConfirmedSource: true);
        Assert.Contains(reasons, r => r.Contains("Правното основание е неясно"));

        // Everything in order, but the approver is the person who prepared it.
        var own = await k.Engine().ProposeVersionAsync(new RuleDraft(RuleCatalog.MaxInsurableIncome, 2400m, "EUR", new DateOnly(2027, 1, 1), null,
            "ЗБДОО 2027", "чл. 9, т. 1", "", doc.SourceUrl, doc.Sha256), "accountant@example.com");
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().ApproveAsync(own.Id, "accountant@example.com", reviewerConfirmedSource: true));
        Assert.Contains(ex.Errors, e => e.Contains("Одобряващият не може"));

        // A value that fails the automatic checks (unit / 50 % jump) is not activated.
        var jump = await k.Engine().ProposeVersionAsync(new RuleDraft(RuleCatalog.MinimumWageMonthly, 2000m, "EUR", new DateOnly(2027, 1, 1), null,
            "ПМС", "чл. единствен", "", doc.SourceUrl, doc.Sha256), "accountant@example.com");
        Assert.True(jump.PreviousVersionId is not null, "prev");
        Assert.Contains("50 %", jump.StatusReason);
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().ApproveAsync(jump.Id, Reviewer, reviewerConfirmedSource: true));
        Assert.Contains(ex.Errors, e => e.Contains("Проверките не преминават"));
        Assert.Equal(660m, (await k.Engine().ResolveAsync(RuleCatalog.MinimumWageMonthly, new DateOnly(2027, 2, 1)))!.Value);
    }

    [Fact]
    public void Guard_lists_every_missing_condition_and_ignores_ai_confidence()
    {
        var rule = new RegulatoryRule { RuleCode = "X", Value = 1, Unit = "EUR", CreatedBy = "a" };
        var reasons = ActivationGuard.Check(new ActivationContext(rule, false, false, [], false, ["тест"]));
        Assert.Contains(reasons, r => r.Contains("оригинален източник"));
        Assert.Contains(reasons, r => r.Contains("датата на влизане в сила"));
        Assert.Contains(reasons, r => r.Contains("Правното основание"));
        Assert.Contains(reasons, r => r.Contains("Проверките не преминават"));
        Assert.Contains(reasons, r => r.Contains("Няма одобрение"));
    }

    [Fact]
    public async Task Scheduled_activation_happens_on_the_date_and_not_before()
    {
        await using var k = RegulatoryKit.Create();
        await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecree, "247238");
        var rule = await k.Db.RegulatoryRules.SingleAsync(r => r.RuleCode == RuleCatalog.MinimumWageHourly);
        var approved = await k.Engine().ApproveAsync(rule.Id, Reviewer, activationDate: new DateOnly(2099, 12, 1));
        Assert.Equal(RegulatoryApprovalStatus.Scheduled, approved.ApprovalStatus);
        Assert.Empty(await k.Engine().ActivateDueAsync(new DateOnly(2099, 11, 30)));
        await k.Engine().ScheduleAsync(rule.Id, Reviewer, new DateOnly(2099, 12, 5));
        Assert.Empty(await k.Engine().ActivateDueAsync(new DateOnly(2099, 12, 1)));
        var done = await k.Engine().ActivateDueAsync(new DateOnly(2099, 12, 5));
        Assert.Single(done);
        Assert.Equal(3.98m, (await k.Engine().ResolveAsync(RuleCatalog.MinimumWageHourly, new DateOnly(2027, 1, 4)))!.Value);
    }

    [Fact]
    public async Task Rollback_restores_the_previous_version_as_a_new_version_and_keeps_history()
    {
        await using var k = RegulatoryKit.Create();
        var (doc, _) = await k.PublishAndAnalyzeAsync(Acts.ImmediateLabourAmendment, "901");
        RuleDraft Draft(decimal v) => new(RuleCatalog.MaxInsurableIncome, v, "EUR", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31),
            "ЗБДОО 2027", "чл. 9, т. 1", "", doc.SourceUrl, doc.Sha256);
        var v1 = await k.Engine().ProposeVersionAsync(Draft(2400m), "a@example.com");
        await k.Engine().ApproveAsync(v1.Id, Reviewer, reviewerConfirmedSource: true);
        var v2 = await k.Engine().ProposeVersionAsync(Draft(2450m), "a@example.com");
        await k.Engine().ApproveAsync(v2.Id, Reviewer, reviewerConfirmedSource: true);
        Assert.Equal(2450m, (await k.Engine().ResolveAsync(RuleCatalog.MaxInsurableIncome, new DateOnly(2027, 5, 1)))!.Value);
        Assert.Equal(RegulatoryApprovalStatus.Superseded, (await k.T.NewContext().RegulatoryRules.SingleAsync(r => r.Id == v1.Id)).ApprovalStatus);

        await Assert.ThrowsAsync<ValidationFailedException>(() => k.Engine().RollbackAsync(v2.Id, Reviewer, ""));
        var restored = await k.Engine().RollbackAsync(v2.Id, Reviewer, "Грешно въведена стойност");
        Assert.NotNull(restored);
        Assert.Equal(3, restored!.Version);
        Assert.Equal(2400m, restored.Value);
        Assert.Equal(2400m, (await k.Engine().ResolveAsync(RuleCatalog.MaxInsurableIncome, new DateOnly(2027, 5, 1)))!.Value);
        await using var db = k.T.NewContext();
        var all = await db.RegulatoryRules.Where(r => r.RuleCode == RuleCatalog.MaxInsurableIncome).OrderBy(r => r.Version).ToListAsync();
        Assert.Equal([RegulatoryApprovalStatus.Superseded, RegulatoryApprovalStatus.RolledBack, RegulatoryApprovalStatus.Active], all.Select(r => r.ApprovalStatus));
    }

    [Fact]
    public async Task Rule_versions_and_the_journal_cannot_be_edited_or_deleted_and_offices_cannot_write()
    {
        await using var k = RegulatoryKit.Create();
        await k.Engine(k.Db).SeedBaselineAsync();
        await using (var db = k.T.NewContext())
        {
            var rule = await db.RegulatoryRules.FirstAsync();
            rule.Value += 1;
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("не се редактират", ex.Message);
        }
        await using (var db = k.T.NewContext())
        {
            db.RegulatoryRules.Remove(await db.RegulatoryRules.FirstAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = k.T.NewContext())
        {
            var j = await db.RegulatoryJournal.FirstAsync();
            j.Details = "подправено";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = k.T.NewContext(new OfficeUser(1)))
        {
            db.RegulatoryNotifications.Add(new RegulatoryNotification { Title = "x", CreatedAt = DateTime.UtcNow });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        Assert.Null(await RegulatoryJournal.FirstBrokenEntryAsync(k.T.NewContext()));
    }

    [Fact]
    public async Task Journal_hash_chain_detects_a_changed_entry()
    {
        await using var k = RegulatoryKit.Create();
        await k.PublishAndAnalyzeAsync(Acts.MinimumWageDecree, "247238");
        Assert.Null(await RegulatoryJournal.FirstBrokenEntryAsync(k.T.NewContext()));
        // Tampering straight in the database (bypassing the context) breaks the chain.
        await k.Db.Database.ExecuteSqlRawAsync("UPDATE \"RegulatoryJournal\" SET \"Details\" = 'x' WHERE \"Id\" = 2");
        Assert.Equal(2, await RegulatoryJournal.FirstBrokenEntryAsync(k.T.NewContext()));
    }

    [Fact]
    public async Task Payroll_rates_need_approved_rules_outside_the_verified_table_and_old_periods_keep_old_values()
    {
        await using var k = RegulatoryKit.Create();
        await k.Engine(k.Db).SeedBaselineAsync();
        var engine = k.Engine();
        var ex = await Assert.ThrowsAsync<RegulatoryDataMissingException>(() => engine.PayrollRatesForAsync(new DateOnly(2027, 1, 31)));
        Assert.Contains(RuleCatalog.MaxInsurableIncome, ex.Message);

        // A responsible person enters the 2027 values from an archived official text; another person approves each.
        var (doc, _) = await k.PublishAndAnalyzeAsync(Acts.ImmediateLabourAmendment, "902");
        var rates2026 = await engine.PayrollRatesForAsync(new DateOnly(2026, 12, 31));
        foreach (var code in RuleCatalog.PayrollCodes)
        {
            var value = code == RuleCatalog.MaxInsurableIncome ? 2400m : RuleCatalog.PayrollValue(rates2026.Rates, code);
            var v = await k.Engine().ProposeVersionAsync(new RuleDraft(code, value, RuleCatalog.Find(code)!.Unit, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31),
                "ЗБДОО 2027", "чл. 9", "", doc.SourceUrl, doc.Sha256), "a@example.com");
            await k.Engine().ApproveAsync(v.Id, Reviewer, reviewerConfirmedSource: true);
        }

        var jan2027 = await k.Engine().PayrollRatesForAsync(new DateOnly(2027, 1, 31));
        Assert.Equal(2400m, jan2027.Rates.MaxInsurableIncome);
        Assert.Equal(660m, jan2027.Rates.MinimumWage);
        Assert.All(jan2027.Used.Where(u => RuleCatalog.PayrollCodes.Contains(u.Code)), u => Assert.NotNull(u.Version));
        // 2026 periods still use the 2026 values.
        Assert.Equal(2300m, (await k.Engine().PayrollRatesForAsync(new DateOnly(2026, 9, 30))).Rates.MaxInsurableIncome);
        Assert.Equal(2111.64m, (await k.Engine().PayrollRatesForAsync(new DateOnly(2026, 3, 31))).Rates.MaxInsurableIncome);
    }

    [Fact]
    public async Task Historical_payroll_keeps_its_values_and_records_the_rule_versions_used()
    {
        await using var k = await RegulatoryKit.WithCompanyAsync();
        await k.Engine(k.Db).SeedBaselineAsync();
        var t = k.T;
        var payroll = new PayrollService(t.Db, t.Ledger);
        var e = await payroll.SaveEmployeeAsync(new AccAI.Core.Entities.Employee
        {
            CompanyId = t.Company.Id, FirstName = "Иван", MiddleName = "Петров", LastName = "Иванов", Egn = "7501020018", Position = "Счетоводител",
            StartDate = new DateOnly(2025, 1, 1), BaseSalary = 3000m, PriorExperienceYears = 5,
            MinimumInsurableIncomeOverride = TestDb.ManualMinimumInsurableIncome, MinimumInsurableIncomeSource = TestDb.ManualMinimumInsurableIncomeSource,
        });
        var run = await payroll.CalculateAsync(t.Company.Id, 2026, 3);
        var slip = run.Payslips.Single();
        Assert.Equal(2111.64m, slip.InsurableIncome);
        Assert.Contains("\"MAX_INSURABLE_INCOME\"", run.RegulatoryBasis);
        Assert.Contains("\"period\":\"2026-03\"", run.RegulatoryBasis);
        await payroll.PostAsync(run.Id);
        var before = (slip.InsurableIncome, slip.EePension, slip.Net);

        // A new, approved rule for 2027 changes nothing in the posted 2026 payroll, nor in a recalculation of 2026.
        var (doc, _) = await k.PublishAndAnalyzeAsync(Acts.ImmediateLabourAmendment, "903");
        var v = await k.Engine().ProposeVersionAsync(new RuleDraft(RuleCatalog.MaxInsurableIncome, 2400m, "EUR", new DateOnly(2027, 1, 1), null,
            "ЗБДОО 2027", "чл. 9", "", doc.SourceUrl, doc.Sha256), "a@example.com");
        await k.Engine().ApproveAsync(v.Id, Reviewer, reviewerConfirmedSource: true);

        await using var db = t.NewContext();
        var stored = await db.Payslips.SingleAsync(p => p.PayrollRunId == run.Id);
        Assert.Equal(before, (stored.InsurableIncome, stored.EePension, stored.Net));
        var draft = await new PayrollService(db, new LedgerService(db)).CalculateAsync(t.Company.Id, 2026, 4);
        Assert.Equal(2111.64m, draft.Payslips.Single().InsurableIncome);
    }

    private sealed class OfficeUser(int office) : AccAI.Data.ICurrentUser
    {
        public string UserName => "office-user";
        public int? OfficeId => office;
    }
}
