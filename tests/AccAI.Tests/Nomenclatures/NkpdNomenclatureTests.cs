using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests.Nomenclatures;

/// <summary>НКПД-2011, list of occupations in force from 01.01.2026 (МТСП). Dates are explicit, never DateTime.Today.</summary>
public class NkpdNomenclatureTests
{
    private static readonly DateOnly D = new(2026, 9, 30);
    private static Classification Nkpd => NomenclatureCatalog.NkpdFor(D)!;

    [Fact]
    public void The_full_official_list_is_loaded_with_its_source_and_hash()
    {
        Assert.Single(NomenclatureCatalog.NkpdVersions);
        var m = Nkpd.Manifest;
        Assert.Equal(new DateOnly(2026, 1, 1), m.ValidFrom);
        Assert.Null(m.ValidTo);
        Assert.Equal("https://www.mlsp.government.bg/uploads/71/ppt/list-of-occupations-01-01-2026.pdf", m.SourceUrl);
        Assert.Equal(OfficialSources.Sha256Of(OfficialSources.Nkpd2026), m.OriginalSha256);
        Assert.Equal("56107c8c3b65686b5b952af6e2de1520adc8c978c5dabe676ba0d7488969d5cb", m.OriginalSha256);
        // The whole list: 10 classes, 43 sub-classes, 130 groups, 436 unit groups and 5 520 occupations.
        var byLevel = Nkpd.Items.GroupBy(i => i.Level).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(10, byLevel["Клас"]);
        Assert.Equal(43, byLevel["Подклас"]);
        Assert.Equal(130, byLevel["Група"]);
        Assert.Equal(436, byLevel["Единична група"]);
        Assert.Equal(5520, byLevel["Длъжност"]);
    }

    [Fact]
    public void Occupation_codes_are_unique_eight_digit_text_and_every_parent_exists()
    {
        var occupations = Nkpd.Items.Where(i => i.IsAssignable).ToList();
        Assert.Equal(occupations.Count, occupations.Select(i => i.Code).Distinct().Count());
        Assert.All(occupations, i => Assert.Matches("^[0-9]{8}$", i.Code));
        Assert.All(Nkpd.Items.Where(i => i.ParentCode is not null), i => Assert.NotNull(Nkpd.Find(i.ParentCode!)));
        // An occupation hangs under its unit group (the first four digits of the code).
        Assert.All(occupations, i => Assert.Equal(i.Code[..4], i.ParentCode));
        // Only occupations can be assigned; classes and groups are intermediate levels.
        Assert.All(Nkpd.Items.Where(i => i.Code.Length < 8), i => Assert.False(i.IsAssignable));
    }

    [Fact]
    public void Leading_zeros_are_kept()
    {
        var officer = Nkpd.Find("01106001");
        Assert.NotNull(officer);
        Assert.Equal("Военнослужещ, офицер", officer!.Name);
        Assert.Equal("0110", officer.ParentCode);
        Assert.True(Nkpd.Check("01106001", D).IsValid);
        Assert.False(Nkpd.Check("1106001", D).IsValid);
    }

    [Theory]
    [InlineData("24116004", "Счетоводител")]
    [InlineData("11207023", "Управител")]
    [InlineData("22216001", "Медицинска сестра")]
    [InlineData("96220001", "Общ работник")]
    public void A_real_occupation_is_accepted(string code, string name)
    {
        var c = Nkpd.Check(code, D);
        Assert.True(c.IsValid, c.Error);
        Assert.Equal(name, c.Item!.Name);
    }

    [Theory]
    [InlineData("24119999")] // eight digits, not in the list
    [InlineData("99999999")]
    [InlineData("2411")]     // a unit group, not an occupation
    [InlineData("2411600A")]
    public void A_non_existent_or_intermediate_code_is_refused(string code) => Assert.False(Nkpd.Check(code, D).IsValid);

    [Fact]
    public void The_list_is_not_in_force_before_2026()
    {
        Assert.Null(NomenclatureCatalog.NkpdFor(new DateOnly(2025, 12, 31)));
        Assert.False(Nkpd.Check("24116004", new DateOnly(2025, 12, 31)).IsValid);
        var (_, _, error) = PayrollNormative.CheckOccupation("24116004", new DateOnly(2025, 12, 31));
        Assert.Contains("НКПД-2011", error);
    }

    [Fact]
    public void Search_finds_by_code_and_by_name()
    {
        Assert.Contains(Nkpd.Search("24116004", D), i => i.Name == "Счетоводител");
        Assert.Contains(Nkpd.Search("2411 6004", D), i => i.Code == "24116004");
        var byName = Nkpd.Search("медицинска сестра", D);
        Assert.Contains(byName, i => i.Code == "22216001");
        Assert.All(byName, i => Assert.True(i.IsAssignable));
        Assert.Empty(Nkpd.Search("несъществуваща длъжност xyz", D));
    }

    [Fact]
    public void Column_headings_of_the_minimum_income_appendix_are_the_nine_classes_of_NKPD()
    {
        // Note 3 to Appendices 1 and 1A: the group is determined by the structure of НКПД. The nine column headings are
        // the nine classes of НКПД (ignoring case and the Gazette's "услуга"/"услуги" spelling).
        static string N(string s) => s.ToLowerInvariant().Replace("услуги", "услуга");
        foreach (var table in NomenclatureCatalog.MinimumIncomeTables)
            for (var g = 1; g <= 9; g++)
                Assert.Equal(N(Nkpd.Find(g.ToString())!.Name), N(table.Groups[g - 1]));
    }

    [Theory]
    [InlineData("11207023", 1)]
    [InlineData("24116004", 2)]
    [InlineData("33133001", 3)]
    [InlineData("41202001", 4)]
    [InlineData("52232001", 5)]
    [InlineData("96220001", 9)]
    public void The_qualification_group_is_the_NKPD_class_of_the_occupation(string code, int group)
    {
        var (item, g, error) = PayrollNormative.CheckOccupation(code, D);
        Assert.Null(error);
        Assert.Equal(group, g);
        Assert.Equal(group.ToString(), Nkpd.Ancestors(item!).Last().Code);
    }

    [Fact]
    public void Armed_forces_class_0_has_no_qualification_group()
    {
        var (_, group, error) = PayrollNormative.CheckOccupation("01106001", D);
        Assert.Null(group);
        Assert.Contains("клас 0", error);
    }

    [Fact]
    public async Task Saving_an_employee_with_a_non_existent_code_is_refused_and_a_real_code_is_kept_as_text()
    {
        await using var t = await TestDb.CreateAsync();
        var payroll = new PayrollService(t.Db, t.Ledger);
        var e = PayrollFixtures.Employee(t.Company.Id, nkpd: "24119999");
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => payroll.SaveEmployeeAsync(e));
        Assert.Contains(ex.Errors, m => m.Contains("24119999") && m.Contains("не съществува"));
        Assert.Equal(0, await t.Db.Employees.CountAsync());

        var ok = await payroll.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, nkpd: " 2411 6004 "));
        await using var other = t.NewContext();
        Assert.Equal("24116004", (await other.Employees.SingleAsync(x => x.Id == ok.Id)).NkpdCode);
    }

    [Fact]
    public async Task Changing_the_position_text_does_not_change_the_code()
    {
        await using var t = await TestDb.CreateAsync();
        var payroll = new PayrollService(t.Db, t.Ledger);
        var e = await payroll.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id));
        e.Position = "Главен счетоводител";
        await payroll.SaveEmployeeAsync(e);
        await using var other = t.NewContext();
        var saved = await other.Employees.SingleAsync(x => x.Id == e.Id);
        Assert.Equal(PayrollFixtures.Accountant, saved.NkpdCode);
        Assert.Equal("Главен счетоводител", saved.Position);
    }
}
