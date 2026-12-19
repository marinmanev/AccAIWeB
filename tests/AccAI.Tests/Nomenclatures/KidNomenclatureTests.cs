using System.Text.RegularExpressions;
using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests.Nomenclatures;

/// <summary>КИД-2025 (НСИ): the full classification with its four levels. Dates are explicit.</summary>
public class KidNomenclatureTests
{
    private static readonly DateOnly D = new(2026, 9, 30);
    private static Classification Kid => NomenclatureCatalog.KidFor(D) ?? throw new Xunit.Sdk.XunitException("КИД-2025 не е зареден.");

    [Fact]
    public void The_classification_is_loaded_with_source_hash_and_four_levels()
    {
        var m = Kid.Manifest;
        // The NSI order РД-05-950/29.11.2024 with the full classification, as promulgated in ДВ, бр. 106/17.12.2024.
        Assert.Equal("https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=231271", m.SourceUrl);
        Assert.Equal(OfficialSources.Kid2025, m.OriginalFileName);
        Assert.Equal(OfficialSources.Sha256Of(m.OriginalFileName), m.OriginalSha256);
        Assert.Equal(new DateOnly(2025, 1, 1), m.ValidFrom);
        Assert.Null(m.ValidTo);
        var original = File.ReadAllText(OfficialSources.PathOf(m.OriginalFileName));
        Assert.Contains("Заповед № РД-05-950 от 29 ноември 2024 г.", original);
        // Four section letters are typed in Cyrillic in the Gazette; the import corrects them openly, in the manifest notes.
        Assert.Contains("М (кирилица) → M (латиница)", m.Notes);
        var levels = Kid.Items.Select(i => i.Level).Distinct().ToList();
        Assert.Equal(["Сектор", "Раздел", "Група", "Клас"], levels);
        Assert.Equal(KidExpected.Sections, Kid.Items.Count(i => i.Level == "Сектор"));
        Assert.Equal(KidExpected.Divisions, Kid.Items.Count(i => i.Level == "Раздел"));
        Assert.Equal(KidExpected.Groups, Kid.Items.Count(i => i.Level == "Група"));
        Assert.Equal(KidExpected.Classes, Kid.Items.Count(i => i.Level == "Клас"));
    }

    [Fact]
    public void Codes_are_unique_well_formed_and_every_parent_exists()
    {
        Assert.Equal(Kid.Items.Count, Kid.Items.Select(i => i.Code).Distinct().Count());
        foreach (var i in Kid.Items)
        {
            var pattern = i.Level switch { "Сектор" => "^[A-Z]$", "Раздел" => "^[0-9]{2}$", "Група" => "^[0-9]{2}\\.[0-9]$", _ => "^[0-9]{2}\\.[0-9]{2}$" };
            Assert.Matches(pattern, i.Code);
            Assert.False(string.IsNullOrWhiteSpace(i.Name));
            if (i.Level == "Сектор") { Assert.Null(i.ParentCode); continue; }
            var parent = Kid.Find(i.ParentCode!);
            Assert.NotNull(parent);
            Assert.Equal(i.Depth - 1, parent!.Depth);
            if (i.Level == "Група") Assert.Equal(i.Code[..2], parent.Code);
            if (i.Level == "Клас") Assert.Equal(i.Code[..4], parent.Code);
        }
        Assert.All(Kid.Items, i => Assert.Equal(i.Level == "Клас", i.IsAssignable));
    }

    [Theory]
    [InlineData("62.10")]
    [InlineData("69.20")]
    [InlineData("47.11")]
    [InlineData("86.10")]
    [InlineData("01.48")]
    public void An_existing_class_is_accepted(string code) => Assert.True(Kid.Check(code, D).IsValid, Kid.Check(code, D).Error);

    [Theory]
    [InlineData("62.99")]
    [InlineData("00.00")]
    [InlineData("62")]   // a division, not a class
    [InlineData("62.1")] // a group
    [InlineData("J")]    // a section
    public void A_non_existent_or_intermediate_code_is_refused(string code) => Assert.False(Kid.Check(code, D).IsValid);

    [Fact]
    public void A_code_is_refused_for_a_date_outside_the_validity_of_the_classification()
    {
        var before = Kid.Manifest.ValidFrom.AddDays(-1);
        Assert.False(Kid.Check("69.20", before).IsValid);
        var (_, error) = PayrollNormative.CheckActivity("6920", before);
        Assert.NotNull(error);
    }

    [Fact]
    public void Search_finds_the_official_name()
    {
        var hit = Kid.Search("69.20", D).Single();
        Assert.Equal(hit.Name, Kid.Find("69.20")!.Name);
        Assert.Contains(Kid.Search("счетоводни", D), i => i.Code == "69.20");
        Assert.All(Kid.Search("търговия", D), i => Assert.True(i.IsAssignable));
    }

    [Fact]
    public void Every_KID_prefix_in_the_social_security_appendices_exists_in_KID_2025()
    {
        foreach (var t in NomenclatureCatalog.MinimumIncomeTables)
            foreach (var s in t.Rows.SelectMany(r => r.Selectors).Where(s => s.Include.Length > 0))
            {
                Assert.True(Kid.Find(s.Include) is not null, $"{t.Info.Appendix}: {s.Include}");
                Assert.All(s.Exclude, x => Assert.True(Kid.Find(x) is not null, $"{t.Info.Appendix}: без {x}"));
            }
        foreach (var t in NomenclatureCatalog.AccidentRateTables)
            Assert.All(t.Rows, r => Assert.True(Kid.Find(r.Code) is { Level: "Раздел" }, $"{t.Info.Appendix}: {r.Code}"));
    }

    [Fact]
    public async Task CompanyService_refuses_an_invalid_code_and_accepts_a_real_one()
    {
        await using var t = await TestDb.CreateAsync();
        var service = new CompanyService(t.Db);
        var changes = Copy(t.Company);
        changes.ActivityCode = "6299";
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => service.UpdateAsync(changes, D));
        Assert.Contains(ex.Errors, e => e.Contains("62.99"));

        changes.ActivityCode = "62.10";
        changes.MainActivityNumber = "";
        var saved = await service.UpdateAsync(changes, D);
        Assert.Equal("6210", saved.ActivityCode);
        Assert.Equal("70", saved.MainActivityNumber); // the only row of Appendix 1A for 62.10
    }

    [Fact]
    public async Task The_main_activity_number_must_be_a_row_for_the_activity()
    {
        await using var t = await TestDb.CreateAsync();
        var service = new CompanyService(t.Db);
        var changes = Copy(t.Company);
        changes.ActivityCode = "6920";
        changes.MainActivityNumber = "61";
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => service.UpdateAsync(changes, D));
        Assert.Contains(ex.Errors, e => e.Contains("Ред 61") && e.Contains("70"));

        // 35.40 has two rows (electricity 49, gas 50): the accountant must choose.
        changes.ActivityCode = "3540";
        changes.MainActivityNumber = "";
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => service.UpdateAsync(changes, D));
        Assert.Contains(ex.Errors, e => e.Contains("49") && e.Contains("50"));
        changes.MainActivityNumber = "50";
        Assert.Equal("50", (await service.UpdateAsync(changes, D)).MainActivityNumber);
    }

    [Fact]
    public void An_invalid_code_cannot_reach_the_payroll_calculation()
    {
        var company = PayrollFixtures.Company("6299", "70");
        var ex = Assert.Throws<RegulatoryDataMissingException>(() =>
            PayrollCalculator.Calculate(PayrollFixtures.Employee(), company, 2026, 9, []));
        Assert.Contains("62.99", ex.Message);
    }

    internal static Company Copy(Company c) => new()
    {
        Id = c.Id, Name = c.Name, Eik = c.Eik, IsVatRegistered = c.IsVatRegistered, VatNumber = c.VatNumber, PostCode = c.PostCode,
        ActivityCode = c.ActivityCode, MainActivityNumber = c.MainActivityNumber, AccidentRate = c.AccidentRate,
        VatSubmitterEgn = c.VatSubmitterEgn, VatSubmitterName = c.VatSubmitterName,
        AccidentRateIsManual = c.AccidentRateIsManual, AccidentRateManualBasis = c.AccidentRateManualBasis, AccidentRateManualReason = c.AccidentRateManualReason,
        MinimumIncomeRegime = c.MinimumIncomeRegime, MinimumIncomeRegimeEvidence = c.MinimumIncomeRegimeEvidence,
        MinimumIncomeRegimeFrom = c.MinimumIncomeRegimeFrom, MinimumIncomeRegimeTo = c.MinimumIncomeRegimeTo,
    };
}

/// <summary>Counts of the four levels in the imported КИД-2025 file (filled in from the official file).</summary>
internal static class KidExpected
{
    public const int Sections = 22, Divisions = 87, Groups = 287, Classes = 651;
}
