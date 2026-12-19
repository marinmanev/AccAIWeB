using AccAI.Core.Nomenclatures;
using Xunit.Abstractions;

namespace AccAI.Tests.Nomenclatures;

/// <summary>
/// Record-by-record comparison of the shipped КИД-2025 and НКПД-2011 datasets with the original official files, read by
/// <see cref="IndependentOriginalValidators"/> (no code shared with the importers). Every difference is listed with the
/// code, the original name and the imported name; the counts are control values only.
/// </summary>
public class OriginalDocumentComparisonTests(ITestOutputHelper output)
{
    private static readonly DateOnly D = new(2026, 9, 30);

    private static readonly Dictionary<string, string> CyrillicLookalikes = new()
    {
        ["А"] = "A", ["В"] = "B", ["С"] = "C", ["Е"] = "E", ["Н"] = "H", ["К"] = "K", ["М"] = "M", ["О"] = "O", ["Р"] = "P", ["Т"] = "T", ["Х"] = "X",
    };

    private static List<string> Compare(IReadOnlyList<OriginalRecord> original, Classification shipped, bool compareLevelsAndParents = true)
    {
        var diffs = new List<string>();
        var imported = shipped.Items.ToDictionary(i => i.Code);
        foreach (var dup in original.GroupBy(o => o.Code).Where(g => g.Count() > 1)) diffs.Add($"{dup.Key}: среща се {dup.Count()} пъти в оригинала");
        foreach (var o in original.DistinctBy(o => o.Code))
        {
            if (!imported.TryGetValue(o.Code, out var i)) { diffs.Add($"{o.Code}: липсва в импорта (оригинал: „{o.Name}“)"); continue; }
            if (i.Name != o.Name) diffs.Add($"{o.Code}: оригинал „{o.Name}“ ≠ импорт „{i.Name}“");
            if (compareLevelsAndParents && i.Level != o.Level) diffs.Add($"{o.Code}: ниво в оригинала {o.Level} ≠ импорт {i.Level}");
            if (compareLevelsAndParents && i.ParentCode != o.Parent) diffs.Add($"{o.Code}: родител в оригинала {o.Parent ?? "—"} ≠ импорт {i.ParentCode ?? "—"}");
        }
        var originalCodes = original.Select(o => o.Code).ToHashSet();
        foreach (var extra in shipped.Items.Where(i => !originalCodes.Contains(i.Code))) diffs.Add($"{extra.Code}: има го в импорта („{extra.Name}“), но не и в оригинала");
        // Imported order must be the order of the original document.
        if (diffs.Count == 0 && !original.Select(o => o.Code).SequenceEqual(shipped.Items.Select(i => i.Code))) diffs.Add("редът на записите се различава от оригинала");
        return diffs;
    }

    private void Report(string what, List<string> diffs)
    {
        foreach (var d in diffs.Take(200)) output.WriteLine(d);
        Assert.True(diffs.Count == 0, $"{what}: {diffs.Count} разлики с оригинала:\n" + string.Join("\n", diffs.Take(50)));
    }

    [Fact]
    public void KID_2025_matches_the_State_Gazette_text_record_by_record()
    {
        var kid = NomenclatureCatalog.KidFor(D)!;
        Assert.Equal(OfficialSources.Sha256Of(OfficialSources.Kid2025), kid.Manifest.OriginalSha256);
        var rows = IndependentOriginalValidators.KidRowsFromGazetteHtml(OfficialSources.PathOf(OfficialSources.Kid2025));
        // The Gazette types some section letters in Cyrillic; each such letter must be listed in the manifest notes.
        var cyrillic = rows.Where(r => r.Code.Length == 1 && CyrillicLookalikes.ContainsKey(r.Code)).ToList();
        foreach (var (code, name) in cyrillic) Assert.Contains($"{code} (кирилица) → {CyrillicLookalikes[code]} (латиница) за „{name}“", kid.Manifest.Notes);
        var original = IndependentOriginalValidators.KidRecords(rows, c => CyrillicLookalikes.GetValueOrDefault(c, c));
        Report("КИД-2025 (ДВ, HTML)", Compare(original, kid));

        output.WriteLine($"КИД-2025: сравнени {original.Count} записа; кирилски букви на сектори: {string.Join(", ", cyrillic.Select(c => c.Code))}");
        Assert.Equal((22, 87, 287, 651), (original.Count(o => o.Level == "Сектор"), original.Count(o => o.Level == "Раздел"),
            original.Count(o => o.Level == "Група"), original.Count(o => o.Level == "Клас")));
    }

    [Fact]
    public void KID_2025_matches_the_printed_State_Gazette_pages_code_by_code_and_letter_by_letter()
    {
        var kid = NomenclatureCatalog.KidFor(D)!;
        Assert.Equal("2e80a0918233ce62ed165219ead97e800923b4bce77e5a27942b73a6da41abc3", OfficialSources.Sha256Of("kid-2025-dv106-2024-printed-pp54-72.pdf"));
        var printed = IndependentOriginalValidators.KidRowsFromPrintedPdf(OfficialSources.PathOf("kid-2025-dv106-2024-printed-pp54-72.pdf"));
        var diffs = new List<string>();
        var byCode = printed.GroupBy(p => p.Code.Length == 1 ? CyrillicLookalikes.GetValueOrDefault(p.Code, p.Code) : p.Code).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var dup in byCode.Where(g => g.Value.Count > 1)) diffs.Add($"{dup.Key}: {dup.Value.Count} пъти в печатния текст");
        foreach (var i in kid.Items)
        {
            if (!byCode.TryGetValue(i.Code, out var p)) { diffs.Add($"{i.Code}: липсва в печатния текст (импорт: „{i.Name}“)"); continue; }
            // The printed text breaks words with hyphens at line ends; letters and digits must be identical.
            if (IndependentOriginalValidators.Letters(p[0].Name) != IndependentOriginalValidators.Letters(i.Name))
                diffs.Add($"{i.Code}: печатен текст „{p[0].Name}“ ≠ импорт „{i.Name}“");
        }
        foreach (var extra in byCode.Keys.Except(kid.Items.Select(i => i.Code))) diffs.Add($"{extra}: има го в печатния текст, но не и в импорта");
        output.WriteLine($"КИД-2025, печатен ДВ: прочетени {printed.Count} кода");
        Report("КИД-2025 (печатен ДВ, PDF)", diffs);
    }

    [Fact]
    public void KID_2025_codes_and_names_have_no_invalid_characters_and_only_classes_are_assignable()
    {
        var kid = NomenclatureCatalog.KidFor(D)!;
        foreach (var i in kid.Items)
        {
            Assert.Matches("^([A-V]|[0-9]{2}(\\.[0-9]{1,2})?)$", i.Code);
            Assert.DoesNotMatch("[\\u0000-\\u001f\\u00a0\\u00ad\\ufffd]", i.Name);
            Assert.Equal(i.Name.Trim(), i.Name);
            Assert.DoesNotContain("  ", i.Name);
            Assert.Equal(i.Level == "Клас", i.IsAssignable);
            if (!i.IsAssignable) Assert.False(kid.Check(i.Code, D).IsValid, $"{i.Code} е междинно ниво и не може да е код на фирмата");
        }
    }

    [Fact]
    public void NKPD_2011_matches_the_original_PDF_record_by_record()
    {
        var nkpd = NomenclatureCatalog.NkpdFor(D)!;
        Assert.Equal(OfficialSources.Sha256Of(OfficialSources.Nkpd2026), nkpd.Manifest.OriginalSha256);
        var unparsed = new List<string>();
        var rows = IndependentOriginalValidators.NkpdRowsFromPdf(OfficialSources.PathOf(OfficialSources.Nkpd2026), unparsed);
        Assert.True(unparsed.Count == 0, "Неразпознати редове в PDF:\n" + string.Join("\n", unparsed.Take(30)));
        var original = IndependentOriginalValidators.NkpdRecords(rows);
        Report("НКПД-2011 (PDF на МТСП)", Compare(original, nkpd));

        output.WriteLine($"НКПД-2011: сравнени {original.Count} записа");
        Assert.Equal((10, 43, 130, 436, 5520), (original.Count(o => o.Level == "Клас"), original.Count(o => o.Level == "Подклас"),
            original.Count(o => o.Level == "Група"), original.Count(o => o.Level == "Единична група"), original.Count(o => o.Level == "Длъжност")));
    }

    [Fact]
    public void NKPD_2011_occupations_keep_leading_zeros_only_occupations_are_assignable_and_each_has_its_class_as_group()
    {
        var nkpd = NomenclatureCatalog.NkpdFor(D)!;
        var classZero = 0;
        foreach (var i in nkpd.Items)
        {
            Assert.Equal(i.Level == "Длъжност", i.IsAssignable);
            if (i.Level != "Длъжност") { Assert.False(nkpd.Check(i.Code, D).IsValid, $"{i.Code} е междинно ниво"); continue; }
            Assert.Matches("^[0-9]{8}$", i.Code);
            var (group, error) = NomenclatureCatalog.QualificationGroup(nkpd, i);
            if (i.Code[0] == '0')
            {
                // Class 0 (armed forces) has no column in Appendix 1/1A: no group, never a made-up one.
                Assert.Null(group); Assert.NotNull(error); classZero++;
            }
            else Assert.Equal(i.Code[0] - '0', group);
        }
        Assert.True(classZero > 0);
        Assert.All(nkpd.Items.Where(i => i.Code.StartsWith('0')), i => Assert.StartsWith("0", i.Code));
    }

    [Fact]
    public void The_comparison_reports_every_kind_of_difference()
    {
        // The validators are only as good as the comparison: a changed name, a wrong parent, a missing and a duplicated
        // code must each be reported with the code and both names.
        var nkpd = NomenclatureCatalog.NkpdFor(D)!;
        var original = nkpd.Items.Select(i => new OriginalRecord(i.Code, i.Name, i.Level, i.ParentCode)).ToList();
        Assert.Empty(Compare(original, nkpd));
        original[5] = original[5] with { Name = original[5].Name + " X" };
        original[6] = original[6] with { Parent = "9" };
        original.RemoveAt(7);
        original.Add(original[8]);
        var diffs = Compare(original, nkpd);
        Assert.Contains(diffs, d => d.StartsWith(original[5].Code) && d.Contains("≠ импорт"));
        Assert.Contains(diffs, d => d.StartsWith(original[6].Code) && d.Contains("родител"));
        Assert.Contains(diffs, d => d.Contains("има го в импорта"));
        Assert.Contains(diffs, d => d.Contains("2 пъти"));
    }
}
