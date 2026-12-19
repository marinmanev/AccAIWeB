using System.Text;
using System.Text.Json;
using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using AccAI.Data.Regulatory;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests.Nomenclatures;

/// <summary>
/// The 2026 normative audit (docs/PAYROLL_NORMATIVE_AUDIT_2026.md): manual МОД and ТЗПБ, periods and the absence of any
/// fallback to another period's table, the special statuses of notes 2 and 4, Декларация образец 1 т. 12, and the
/// approval of nomenclature versions. Dates are explicit; the boundaries are the last and first days of each period.
/// </summary>
public class PayrollNormativeHardeningTests
{
    private const string Law = "Закон за бюджета на държавното обществено осигуряване за 2026 г.";
    private static readonly DateOnly Sep = new(2026, 9, 30);
    private static readonly DateOnly Mar = new(2026, 3, 31);

    private static Employee Manual(decimal amount, int row = 70, string kid = "69.20", int group = 2, string appendix = "Приложение № 1А", string? law = Law)
    {
        var e = PayrollFixtures.Employee();
        e.MinimumInsurableIncomeOverride = amount;
        e.MinimumInsurableIncomeLaw = law;
        e.MinimumInsurableIncomeAppendix = appendix;
        e.MinimumInsurableIncomeRow = row;
        e.MinimumInsurableIncomeActivityCode = kid;
        e.MinimumInsurableIncomeGroup = group;
        return e;
    }

    // ---------------------------------------------------------------- manual МОД

    [Fact]
    public void A_manual_value_that_tries_to_replace_the_official_value_is_refused_and_never_used()
    {
        var errors = ManualMinimumIncome.Validate(Manual(900m), "6920", 2, Sep);
        Assert.Contains(errors, e => e.Contains("не съвпада със стойността 826.00") || e.Contains("не съвпада със стойността 826,00"));

        // Even if such a value is in the database (entered before this check existed), the table wins.
        var basis = PayrollNormative.Resolve(PayrollFixtures.Company(), Manual(900m), Sep);
        Assert.Equal(826m, basis.MinimumInsurableIncome);
        Assert.False(basis.MinimumInsurableIncomeManual);
        Assert.Contains(basis.Warnings, w => w.Contains("не се използва") && w.Contains("826"));
    }

    [Fact]
    public void A_manual_value_equal_to_the_official_cell_is_accepted_as_a_transcription()
    {
        Assert.Empty(ManualMinimumIncome.Validate(Manual(826m), "6920", 2, Sep));
        // Last day of Appendix 1: the value of Appendix 1, not 1A.
        Assert.Empty(ManualMinimumIncome.Validate(Manual(550.66m, appendix: "Приложение № 1"), "6920", 2, new DateOnly(2026, 7, 31)));
    }

    [Fact]
    public void A_row_that_does_not_exist_is_refused() =>
        Assert.Contains(ManualMinimumIncome.Validate(Manual(826m, row: 999), "6920", 2, Sep), e => e.Contains("няма ред 999"));

    [Fact]
    public void An_existing_row_of_another_activity_is_refused()
    {
        var errors = ManualMinimumIncome.Validate(Manual(826m, row: 1), "6920", 2, Sep);
        Assert.Contains(errors, e => e.Contains("ред 1") && e.Contains("не обхваща КИД 69.20"));
    }

    [Fact]
    public void A_КИД_other_than_the_company_activity_is_refused() =>
        Assert.Contains(ManualMinimumIncome.Validate(Manual(826m, kid: "62.10"), "6920", 2, Sep), e => e.Contains("основната дейност на фирмата е 69.20"));

    [Fact]
    public void A_wrong_qualification_group_is_refused()
    {
        var errors = ManualMinimumIncome.Validate(Manual(771m, group: 3), "6920", 2, Sep);
        Assert.Contains(errors, e => e.Contains("група 3") && e.Contains("от група 2"));
    }

    [Fact]
    public void A_value_below_the_minimum_wage_is_refused_unless_it_is_the_value_of_the_law()
    {
        // 600 < МРЗ 620.20 and is not the cell: refused.
        Assert.Contains(ManualMinimumIncome.Validate(Manual(600m), "6920", 2, Sep), e => e.Contains("не съвпада"));
        // 550.66 < МРЗ 620.20 but it IS the cell of Appendix 1 (01–07.2026): КСО, чл. 6, ал. 3 makes the МОД of the act the
        // floor, not the minimum wage, so the law's own value is not refused for being below the minimum wage.
        Assert.Empty(ManualMinimumIncome.Validate(Manual(550.66m, appendix: "Приложение № 1"), "6920", 2, Mar));
        Assert.Equal(550.66m, PayrollNormative.Resolve(PayrollFixtures.Company(), PayrollFixtures.Employee(), Mar).MinimumInsurableIncome);
    }

    [Theory]
    [InlineData("2027-01-31")]
    [InlineData("2025-12-31")]
    public void A_period_without_a_published_table_is_refused(string date)
    {
        var d = DateOnly.Parse(date);
        Assert.Contains(ManualMinimumIncome.Validate(Manual(826m), "6920", 2, d), e => e.Contains("няма обнародвана и импортирана таблица"));
    }

    [Fact]
    public void The_appendix_of_another_period_is_refused()
    {
        // 31.07.2026 is in Appendix 1; a basis citing Appendix 1A is wrong for that day, and vice versa on 01.08.2026.
        Assert.Contains(ManualMinimumIncome.Validate(Manual(550.66m, appendix: "Приложение № 1А"), "6920", 2, new DateOnly(2026, 7, 31)), e => e.Contains("се прилага Приложение № 1 "));
        Assert.Contains(ManualMinimumIncome.Validate(Manual(826m, appendix: "Приложение № 1"), "6920", 2, new DateOnly(2026, 8, 1)), e => e.Contains("се прилага Приложение № 1А"));
    }

    [Fact]
    public void An_empty_or_fictitious_legal_basis_is_refused()
    {
        var empty = Manual(826m, law: null);
        empty.MinimumInsurableIncomeAppendix = " ";
        empty.MinimumInsurableIncomeRow = null;
        var errors = ManualMinimumIncome.Validate(empty, "6920", 2, Sep);
        Assert.Contains(errors, e => e.Contains("основание"));
        Assert.Contains(errors, e => e.Contains("приложението"));
        Assert.Contains(errors, e => e.Contains("реда"));
        Assert.Contains(ManualMinimumIncome.Validate(Manual(826m, law: "ЗБДОО 2025"), "6920", 2, Sep), e => e.Contains("не е актът в сила"));
    }

    [Fact]
    public void A_manual_value_cannot_bypass_a_missing_dataset()
    {
        var (basis, errors) = PayrollNormative.TryResolve(PayrollFixtures.Company(), Manual(826m), new DateOnly(2027, 1, 31));
        Assert.Null(basis);
        Assert.Contains(errors, e => e.Contains("не замества липсващ справочник"));
    }

    [Fact]
    public async Task Changing_and_removing_a_manual_value_is_written_to_the_audit_log_with_the_previous_value()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Manual(826m);
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e, Sep);

        // An attempt with a value that is not the law's is refused and changes nothing.
        e.MinimumInsurableIncomeOverride = 900m;
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveEmployeeAsync(e, Sep));
        t.Db.ChangeTracker.Clear();

        var stored = await t.Db.Set<Employee>().AsNoTracking().SingleAsync(x => x.Id == e.Id);
        Assert.Equal(826m, stored.MinimumInsurableIncomeOverride);
        stored.MinimumInsurableIncomeOverride = null;
        await svc.SaveEmployeeAsync(stored, Sep);

        var log = await t.Db.AuditLog.Where(a => a.EntityType == nameof(Employee) && a.EntityId == e.Id.ToString() && a.Action.StartsWith("Manual"))
            .OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(["ManualMinimumInsurableIncomeSet", "ManualMinimumInsurableIncomeRemoved"], log.Select(a => a.Action).ToList());
        using var removed = JsonDocument.Parse(log[1].Changes!);
        Assert.Equal(826m, removed.RootElement.GetProperty("Previous").GetProperty("MinimumInsurableIncomeOverride").GetDecimal());
    }

    // ---------------------------------------------------------------- the distinct failures of the МОД table

    [Fact]
    public void Each_kind_of_missing_value_is_reported_as_its_own_case()
    {
        var company = PayrollFixtures.Company();
        // Two possible rows (35.40: 49 electricity brokers, 50 gas brokers) and none declared.
        company.ActivityCode = "3540"; company.MainActivityNumber = "";
        var (_, errors) = PayrollNormative.TryResolve(company, PayrollFixtures.Employee(), Sep);
        Assert.Contains(errors, e => e.Contains(PayrollNormative.FailureTitle(MinimumIncomeFailure.ConditionNotDeclared)) || e.Contains(PayrollNormative.FailureTitle(MinimumIncomeFailure.AmbiguousRow)));

        // A declared row that is not a row of the activity.
        company.ActivityCode = "6920"; company.MainActivityNumber = "1";
        (_, errors) = PayrollNormative.TryResolve(company, PayrollFixtures.Employee(), Sep);
        Assert.Contains(errors, e => e.Contains(PayrollNormative.FailureTitle(MinimumIncomeFailure.MainActivityRowNotForActivity)));

        // A special personnel row with a blank cell, for a specialised enterprise: 50% of an undetermined МОД is refused.
        var hospital = PayrollFixtures.Company("8610", "84");
        hospital.MinimumIncomeRegime = MinimumIncomeRegime.SpecializedDisabilityEnterprise;
        hospital.MinimumIncomeRegimeEvidence = "Регистър по ЗХУ, № 1"; hospital.MinimumIncomeRegimeFrom = new DateOnly(2026, 1, 1);
        var head = PayrollFixtures.Employee(nkpd: PayrollFixtures.Accountant);
        head.MinimumIncomePersonnel = MinimumIncomePersonnel.HospitalHeadOfClinic;
        (_, errors) = PayrollNormative.TryResolve(hospital, head, Sep);
        Assert.Contains(errors, e => e.Contains(PayrollNormative.FailureTitle(MinimumIncomeFailure.BlankCell)));
    }

    [Theory]
    [InlineData("2026-03-31")]
    [InlineData("2026-09-30")]
    public void Every_amount_of_every_row_and_group_is_what_the_calculation_uses(string date)
    {
        var d = DateOnly.Parse(date);
        var table = NomenclatureCatalog.MinimumIncomeTableFor(d)!;
        var kid = NomenclatureCatalog.KidFor(d)!;
        var checkedCells = 0;
        foreach (var row in table.Rows)
        {
            var selector = row.Selectors.First();
            var cls = selector.Include.Length == 0 ? "94.99"
                : kid.Items.First(i => i.IsAssignable && selector.MatchesActivity(i.Code)).Code;
            var personnel = selector.Requires switch
            {
                MinimumIncomeConditions.HealthStaff => MinimumIncomePersonnel.HealthCareStaff,
                MinimumIncomeConditions.HospitalHead => MinimumIncomePersonnel.HospitalHeadOfClinic,
                MinimumIncomeConditions.ProFootballer => MinimumIncomePersonnel.ProfessionalFootballer,
                _ => MinimumIncomePersonnel.None,
            };
            for (var g = 1; g <= 9; g++)
            {
                var res = table.Resolve(cls, g, personnel, row.Row);
                if (row.Amounts[g - 1] is { } amount)
                {
                    Assert.True(res.Success, $"ред {row.Row}, КИД {cls}, група {g}: {res.Error}");
                    Assert.Equal(row.Row, res.Row!.Row);
                    Assert.Equal(amount, res.Amount);
                    checkedCells++;
                }
                else Assert.Equal(MinimumIncomeFailure.BlankCell, res.Failure);
            }
        }
        Assert.Equal(86 * 9 - 30, checkedCells);
    }

    [Fact]
    public void Every_КИД_class_has_a_rate_in_every_ТЗПБ_table_or_a_stated_reason()
    {
        foreach (var t in NomenclatureCatalog.AccidentRateTables)
        {
            var kid = NomenclatureCatalog.KidFor(t.Info.ValidFrom)!;
            foreach (var cls in kid.Items.Where(i => i.IsAssignable))
            {
                var r = t.Resolve(cls.Code);
                if (r.Success) Assert.Equal(cls.Code[..2], r.Row!.Code);
                else Assert.Contains($"раздел {cls.Code[..2]}", r.Error);
            }
        }
    }

    // ---------------------------------------------------------------- ТЗПБ through CompanyService

    [Fact]
    public async Task CompanyService_refuses_a_rate_of_another_division_and_audits_an_accepted_confirmation()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new CompanyService(t.Db);
        var c = KidNomenclatureTests.Copy(t.Company);
        c.AccidentRateIsManual = true; c.AccidentRate = 0.7m;
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.UpdateAsync(c, Sep));
        Assert.Contains(ex.Errors, e => e.Contains("причина") || e.Contains("защо"));
        Assert.Contains(ex.Errors, e => e.Contains("основание"));
        Assert.Contains(ex.Errors, e => e.Contains("се различава от ставката"));

        c.AccidentRateManualReason = "Потвърждение"; c.AccidentRateManualBasis = "ЗБДОО 2026, чл. 14, т. 2, Приложение № 2А, КИД 69";
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.UpdateAsync(c, Sep));
        c.AccidentRate = 0.4m;
        await svc.UpdateAsync(c, Sep);
        var entry = await t.Db.AuditLog.SingleAsync(a => a.Action == "ManualAccidentRateSet");
        Assert.Equal(t.Db.CurrentUserName, entry.UserName);
        using var json = JsonDocument.Parse(entry.Changes!);
        Assert.Equal("Потвърждение", json.RootElement.GetProperty("AccidentRateManualReason").GetString());
    }

    [Fact]
    public async Task A_manual_rate_cannot_be_checked_against_a_table_of_another_period()
    {
        await using var t = await TestDb.CreateAsync();
        var c = KidNomenclatureTests.Copy(t.Company);
        c.AccidentRateIsManual = true; c.AccidentRate = 0.4m;
        c.AccidentRateManualReason = "x"; c.AccidentRateManualBasis = "y";
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => new CompanyService(t.Db).UpdateAsync(c, new DateOnly(2027, 1, 1)));
        Assert.Contains(ex.Errors, e => e.Contains("ТЗПБ") && e.Contains("01.01.2027"));
    }

    [Fact]
    public async Task Changing_the_КИД_after_creation_changes_the_rate_and_is_audited()
    {
        await using var t = await TestDb.CreateAsync();
        var c = KidNomenclatureTests.Copy(t.Company);
        c.ActivityCode = "4100"; c.MainActivityNumber = "";
        await new CompanyService(t.Db).UpdateAsync(c, Sep);
        var basis = PayrollNormative.Resolve(t.Company, PayrollFixtures.Employee(t.Company.Id), Sep);
        Assert.Equal("41.00", basis.Activity.Code);
        var official = NomenclatureCatalog.AccidentRateTableFor(Sep)!.Resolve("41.00");
        Assert.Equal(official.Rate, basis.AccidentRate);
        var log = await t.Db.AuditLog.SingleAsync(a => a.Action == "MainActivityChanged");
        Assert.Contains("6920", log.Changes);
        Assert.Contains("4100", log.Changes);
    }

    [Fact]
    public void An_automatic_rate_differs_by_period_and_a_2026_rate_is_never_used_for_2027()
    {
        var c = PayrollFixtures.Company();
        Assert.Equal("Приложение № 2", NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2026, 7, 31))!.Info.Appendix);
        Assert.Equal("Приложение № 2А", NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2026, 8, 1))!.Info.Appendix);
        Assert.Null(NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2027, 1, 1)));
        c.AccidentRateIsManual = true; c.AccidentRate = 0.4m; c.AccidentRateManualReason = "x"; c.AccidentRateManualBasis = "y";
        var (basis, errors) = PayrollNormative.TryResolve(c, PayrollFixtures.Employee(), new DateOnly(2027, 1, 31));
        Assert.Null(basis);
        Assert.Contains(errors, e => e.Contains("ТЗПБ") && e.Contains("01.2027") && e.Contains("друг период"));
    }

    // ---------------------------------------------------------------- periods: no fallback

    [Theory]
    [InlineData("2025-12-31", false)]
    [InlineData("2026-01-01", true)]
    [InlineData("2026-07-31", true)]
    [InlineData("2026-08-01", true)]
    [InlineData("2026-12-31", true)]
    [InlineData("2027-01-01", false)]
    [InlineData("2030-06-30", false)]
    public void Each_date_gets_only_the_tables_of_its_own_period(string date, bool supported)
    {
        var d = DateOnly.Parse(date);
        var mod = NomenclatureCatalog.MinimumIncomeTableFor(d);
        var rate = NomenclatureCatalog.AccidentRateTableFor(d);
        Assert.Equal(supported, mod is not null);
        Assert.Equal(supported, rate is not null);
        Assert.Equal(supported, NomenclatureCatalog.SocialSecurityActFor(d) is not null);
        if (mod is not null) Assert.True(mod.Info.Covers(d));
        if (rate is not null) Assert.True(rate.Info.Covers(d));
        var (basis, errors) = PayrollNormative.TryResolve(PayrollFixtures.Company(), PayrollFixtures.Employee(start: new DateOnly(2025, 1, 1)), d);
        Assert.Equal(supported, basis is not null);
        if (!supported) Assert.NotEmpty(errors);
    }

    [Fact]
    public void Two_versions_covering_the_same_date_are_refused_instead_of_taking_the_last()
    {
        var a = new[] { (From: 1, To: 10), (From: 5, To: 20) };
        Assert.Throws<RegulatoryDataMissingException>(() => NomenclatureCatalog.Only(a.Select(x => (object)x), x => true, "ТЕСТ", Sep));
        Assert.Null(NomenclatureCatalog.Only(Array.Empty<object>(), _ => true, "ТЕСТ", Sep));
    }

    [Fact]
    public async Task CompanyService_does_not_check_the_row_against_the_latest_table_after_its_period()
    {
        await using var t = await TestDb.CreateAsync();
        var c = KidNomenclatureTests.Copy(t.Company);
        c.MainActivityNumber = "71";
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => new CompanyService(t.Db).UpdateAsync(c, new DateOnly(2027, 2, 1)));
        Assert.Contains(ex.Errors, e => e.Contains("01.02.2027") && e.Contains("не може да се провери"));
    }

    [Fact]
    public async Task Payroll_for_unsupported_months_lists_the_missing_data()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, start: new DateOnly(2025, 1, 1)), Sep);
        foreach (var (y, m) in new[] { (2025, 12), (2027, 1), (2028, 3) })
        {
            var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, y, m));
            Assert.NotEmpty(ex.Errors);
            Assert.Contains(ex.Errors, e => e.Contains("НКПД") || e.Contains("ставки") || e.Contains("ЗБДОО") || e.Contains("Закон за бюджета") || e.Contains("минимална работна заплата"));
        }
        Assert.Empty(await t.Db.Set<PayrollRun>().ToListAsync());
    }

    // ---------------------------------------------------------------- notes 2 and 4

    private static Company WithRegime(MinimumIncomeRegime regime, string? evidence = "Вписване № 123 в регистъра по ЗХУ", DateOnly? from = null, DateOnly? to = null)
    {
        var c = PayrollFixtures.Company();
        c.MinimumIncomeRegime = regime; c.MinimumIncomeRegimeEvidence = evidence;
        c.MinimumIncomeRegimeFrom = from ?? new DateOnly(2026, 1, 1); c.MinimumIncomeRegimeTo = to;
        return c;
    }

    [Fact]
    public void A_specialised_enterprise_applies_50_percent_of_the_minimum_income()
    {
        var basis = PayrollNormative.Resolve(WithRegime(MinimumIncomeRegime.SpecializedDisabilityEnterprise), PayrollFixtures.Employee(), Sep);
        Assert.Equal(413m, basis.MinimumInsurableIncome);
        Assert.Contains("бележка 2", basis.MinimumInsurableIncomeSource);
    }

    [Fact]
    public void A_status_outside_its_period_or_without_evidence_does_not_apply()
    {
        Assert.Equal(826m, PayrollNormative.Resolve(WithRegime(MinimumIncomeRegime.SpecializedDisabilityEnterprise, to: new DateOnly(2026, 8, 31)), PayrollFixtures.Employee(), Sep).MinimumInsurableIncome);
        Assert.Equal(826m, PayrollNormative.Resolve(WithRegime(MinimumIncomeRegime.SpecializedDisabilityEnterprise, from: new DateOnly(2026, 10, 1)), PayrollFixtures.Employee(), Sep).MinimumInsurableIncome);
        Assert.Equal(826m, PayrollNormative.Resolve(WithRegime(MinimumIncomeRegime.SpecializedDisabilityEnterprise, evidence: " "), PayrollFixtures.Employee(), Sep).MinimumInsurableIncome);
    }

    [Fact]
    public async Task A_wrongly_declared_status_is_refused_by_CompanyService_and_a_valid_one_is_audited()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new CompanyService(t.Db);
        var c = KidNomenclatureTests.Copy(t.Company);
        c.MinimumIncomeRegime = MinimumIncomeRegime.BudgetEnterprise;
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.UpdateAsync(c, Sep));
        Assert.Contains(ex.Errors, e => e.Contains("§ 1, т. 1"));
        Assert.Contains(ex.Errors, e => e.Contains("от коя дата"));
        c.MinimumIncomeRegime = (MinimumIncomeRegime)7;
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.UpdateAsync(c, Sep));
        Assert.Contains(ex.Errors, e => e.Contains("Невалиден статус"));

        c.MinimumIncomeRegime = MinimumIncomeRegime.SpecializedDisabilityEnterprise;
        c.MinimumIncomeRegimeEvidence = "Вписване № 123"; c.MinimumIncomeRegimeFrom = new DateOnly(2026, 1, 1);
        await svc.UpdateAsync(c, Sep);
        Assert.Equal(MinimumIncomeRegime.SpecializedDisabilityEnterprise, t.Company.MinimumIncomeRegime);
        Assert.Single(await t.Db.AuditLog.Where(a => a.Action == "MinimumIncomeRegimeChanged").ToListAsync());
    }

    [Fact]
    public async Task A_budget_enterprise_writes_99_in_Д1_and_stops_only_when_the_open_question_matters()
    {
        await using var t = await TestDb.CreateAsync();
        var c = KidNomenclatureTests.Copy(t.Company);
        c.MinimumIncomeRegime = MinimumIncomeRegime.BudgetEnterprise;
        c.MinimumIncomeRegimeEvidence = "Общинско предприятие, решение № 1 на ОбС"; c.MinimumIncomeRegimeFrom = new DateOnly(2026, 1, 1);
        await new CompanyService(t.Db).UpdateAsync(c, Sep);
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, salary: 2000m), Sep);
        var run = await svc.CalculateAsync(t.Company.Id, 2026, 9);
        var p = run.Payslips.Single();
        Assert.Equal(0m, p.MinimumInsurableIncome);
        Assert.Equal(2000m, p.InsurableIncome);
        var fields = Fields(await svc.D1FileAsync(t.Company.Id, 2026, 9)).Single();
        Assert.Equal("99", fields[29]);

        // Part-time 4 h at 1000 full-time salary → gross 500 < МРЗ: the two readings differ, so the payroll stops.
        e.HoursPerDay = 4; e.BaseSalary = 1000m;
        await svc.SaveEmployeeAsync(e, Sep);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 9));
        Assert.Contains(ex.Errors, m => m.Contains("бюджетно предприятие") && m.Contains("под МРЗ"));
    }

    [Fact]
    public async Task A_blank_cell_with_part_time_below_the_minimum_wage_stops_the_payroll()
    {
        await using var t = await TestDb.CreateAsync();
        var church = KidNomenclatureTests.Copy(t.Company);
        church.ActivityCode = "9491"; church.MainActivityNumber = "86";
        await new CompanyService(t.Db).UpdateAsync(church, Sep);
        var svc = new PayrollService(t.Db, t.Ledger);
        await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, nkpd: "11207023", salary: 1000m, hours: 4), Sep);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 9));
        Assert.Contains(ex.Errors, m => m.Contains("не определя МОД") || m.Contains("пропорционира"));
    }

    // ---------------------------------------------------------------- Декларация образец 1

    private static List<string[]> Fields(byte[] file)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var text = Encoding.GetEncoding(1251).GetString(file);
        Assert.EndsWith("\u001a", text);
        return text.TrimEnd('\u001a').Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split(',').Select(f => f.Trim('"')).ToArray()).ToList();
    }

    [Fact]
    public async Task The_Д1_file_has_the_group_activity_and_row_at_their_positions_in_CP1251()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, salary: 2000m), Sep);
        await svc.CalculateAsync(t.Company.Id, 2026, 9);
        var bytes = await svc.D1FileAsync(t.Company.Id, 2026, 9);
        // The Cyrillic surname is written in CP1251 (one byte per letter), not UTF-8.
        var cp1251 = Encoding.GetEncoding(1251).GetBytes("\"ГЕОРГИЕВА\"");
        Assert.True(bytes.AsSpan().IndexOf(cp1251) >= 0);
        Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("ГЕОРГИЕВА")) < 0);
        var f = Fields(bytes).Single();
        Assert.Equal(("9", "2026", "121684727", "7501020018"), (f[0], f[1], f[2], f[3]));
        Assert.Equal("ГЕОРГИЕВА", f[5]);
        Assert.Equal("1", f[7]);     // т. 12 вид осигурен 01
        Assert.Equal("2", f[27]);    // т. 12.1 – column of НКПД class 2 in Appendix 1A
        Assert.Equal("6920", f[28]); // т. 12.2 – КИД-2025 class 69.20, four digits
        Assert.Equal("70", f[29]);   // т. 12.3 – row 70 of Appendix 1A
        Assert.Equal("2000.00", f[33]);
        Assert.Equal("0.40", f[38]); // ТЗПБ for division 69
    }

    [Fact]
    public async Task The_Д1_file_refuses_a_payslip_calculated_with_another_row()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, salary: 2000m), Sep);
        await svc.CalculateAsync(t.Company.Id, 2026, 9);
        // The row is changed behind the payslip's back (e.g. a direct database edit).
        t.Company.MainActivityNumber = "71";
        await t.Db.SaveChangesAsync();
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.D1FileAsync(t.Company.Id, 2026, 9));
        Assert.Contains(ex.Errors, e => e.Contains("ред 70") && e.Contains("преизчислете"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ред 70")]
    [InlineData("0")]
    [InlineData("100")]
    public void A_Д1_record_without_a_numeric_row_is_never_written_as_zero(string row)
    {
        var r = new D1Record(9, 2026, "121684727", "7501020018", "ГЕОРГИЕВА", "МП", 1, 1, 30, 20, 0, 0, 0, 0, 0, 8, 8, 160, 0,
            2, "6920", row, 2000m, 14.92m, 10.58m, 4.8m, 3.2m, 0.4m, 2.8m, 2.2m, 2000m, 0m, 1724.4m, 172.44m, 1551.96m);
        Assert.Throws<InvalidDataException>(() => NapPayrollFiles.D1([r]));
    }

    [Theory]
    [InlineData(0, "6920")]
    [InlineData(10, "6920")]
    [InlineData(2, "692")]
    [InlineData(2, "69.20")]
    public void A_Д1_record_with_an_invalid_group_or_activity_is_refused(int group, string activity)
    {
        var r = new D1Record(9, 2026, "121684727", "7501020018", "ГЕОРГИЕВА", "МП", 1, 1, 30, 20, 0, 0, 0, 0, 0, 8, 8, 160, 0,
            group, activity, "70", 2000m, 14.92m, 10.58m, 4.8m, 3.2m, 0.4m, 2.8m, 2.2m, 2000m, 0m, 1724.4m, 172.44m, 1551.96m);
        Assert.Throws<InvalidDataException>(() => NapPayrollFiles.D1([r]));
    }

    // ---------------------------------------------------------------- approval of nomenclature versions

    [Fact]
    public void A_changed_file_with_the_same_manifest_is_not_the_baseline()
    {
        foreach (var m in NomenclatureCatalog.Manifests)
        {
            Assert.True(NomenclatureBaseline.IsBaseline(m), m.ResourceName);
            var changed = m with { DatasetSha256 = new string('0', 64) };
            Assert.False(NomenclatureBaseline.IsBaseline(changed), "a file with the same manifest but other content must wait for approval");
        }
    }

    [Fact]
    public async Task A_record_with_a_wrong_SHA256_or_an_unknown_dataset_blocks_the_payroll_and_cannot_be_approved()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new NomenclatureService(t.Db);
        await svc.SyncAsync();
        var kid = await t.Db.NomenclatureDatasets.SingleAsync(d => d.Kind == NomenclatureCatalog.KidKind);
        // The application refuses to edit a version's data through the model...
        kid.DatasetSha256 = new string('a', 64);
        await Assert.ThrowsAsync<InvalidOperationException>(() => t.Db.SaveChangesAsync());
        t.Db.ChangeTracker.Clear();
        // ...and a row tampered with directly in the database no longer matches any shipped file.
        await t.Db.NomenclatureDatasets.Where(d => d.Id == kid.Id).ExecuteUpdateAsync(u => u
            .SetProperty(d => d.DatasetSha256, new string('a', 64)).SetProperty(d => d.Status, NomenclatureDatasetStatus.PendingApproval));
        Assert.Contains(await svc.PayrollBlockersAsync(Sep), b => b.Contains("КИД-2025") && b.Contains("не е одобрен"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ApproveAsync(kid.Id, "проверител", true));

        // Re-sync registers the real shipped file again (as baseline), and only once.
        Assert.Equal(1, await svc.SyncAsync());
        Assert.Equal(0, await svc.SyncAsync());
        Assert.Empty(await svc.PayrollBlockersAsync(Sep));
    }

    [Fact]
    public async Task Pending_and_rejected_datasets_are_never_used_for_a_payroll()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new NomenclatureService(t.Db);
        await svc.SyncAsync();
        var zbdoo = await t.Db.NomenclatureDatasets.SingleAsync(d => d.Kind == NomenclatureCatalog.ZbdooKind);
        zbdoo.Status = NomenclatureDatasetStatus.PendingApproval;
        await t.Db.SaveChangesAsync();
        var payroll = new PayrollService(t.Db, t.Ledger);
        await payroll.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id), Sep);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => payroll.CalculateAsync(t.Company.Id, 2026, 9));
        Assert.Contains(ex.Errors, e => e.Contains("не е одобрен"));

        await svc.RejectAsync(zbdoo.Id, "проверител", "не съвпада с ДВ");
        await svc.RejectAsync(zbdoo.Id, "проверител", "втори път");
        Assert.Single(await t.Db.RegulatoryJournal.Where(j => j.Action == "NomenclatureDatasetRejected").ToListAsync());
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => payroll.CalculateAsync(t.Company.Id, 2026, 9));
        Assert.Contains(ex.Errors, e => e.Contains("не е одобрен"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RejectAsync(zbdoo.Id, "проверител", " "));
    }

    [Fact]
    public async Task Two_concurrent_approvals_activate_the_dataset_once_and_write_one_journal_entry()
    {
        await using var t = await TestDb.CreateAsync();
        await new NomenclatureService(t.Db).SyncAsync();
        var nkpd = await t.Db.NomenclatureDatasets.SingleAsync(d => d.Kind == NomenclatureCatalog.NkpdKind);
        nkpd.Status = NomenclatureDatasetStatus.PendingApproval;
        await t.Db.SaveChangesAsync();

        await using var db1 = t.NewContext();
        await using var db2 = t.NewContext();
        var a = new NomenclatureService(db1);
        var b = new NomenclatureService(db2);
        // Both services have read the pending row before either writes.
        Assert.Equal(NomenclatureDatasetStatus.PendingApproval, (await db1.NomenclatureDatasets.AsNoTracking().SingleAsync(d => d.Id == nkpd.Id)).Status);
        Assert.Equal(NomenclatureDatasetStatus.PendingApproval, (await db2.NomenclatureDatasets.AsNoTracking().SingleAsync(d => d.Id == nkpd.Id)).Status);
        // (One SQLite connection cannot run two commands at once, so the two calls are interleaved, not parallel; the
        // conditional UPDATE is what makes the second one a no-op on any database.)
        await a.ApproveAsync(nkpd.Id, "офис А", true);
        await b.ApproveAsync(nkpd.Id, "офис Б", true);

        await using var check = t.NewContext();
        var row = await check.NomenclatureDatasets.AsNoTracking().SingleAsync(d => d.Id == nkpd.Id);
        Assert.Equal(NomenclatureDatasetStatus.Active, row.Status);
        Assert.Single(await check.RegulatoryJournal.Where(j => j.Action == "NomenclatureDatasetApproved").ToListAsync());
    }
}
