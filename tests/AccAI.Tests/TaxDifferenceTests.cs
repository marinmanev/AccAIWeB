using AccAI.Core.Closing;
using AccAI.Core.Entities;
using AccAI.Data.Backup;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>
/// Register of permanent and temporary tax differences (преобразуване на счетоводния резултат по ЗКПО):
/// documentation, reversal limits, concurrency, history, year-end blocking and damaged imports.
/// Expected amounts are worked out by hand in the comments.
/// </summary>
public class TaxDifferenceTests
{
    private static readonly DateOnly Day = new(2026, 6, 10);

    /// <summary>Sale 1000 and rent 400 without VAT: accounting profit before tax 600.</summary>
    private static async Task SetUpAsync(TestDb t)
    {
        var customer = await t.AddContactAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        foreach (var d in new[]
                 {
                     new Document
                     {
                         CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice, IssueDate = Day, TaxEventDate = Day,
                         ContactId = customer.Id,
                         Lines = { new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 1000m, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
                     },
                     new Document
                     {
                         CompanyId = t.Company.Id, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = "0000000777",
                         IssueDate = Day, TaxEventDate = Day, ContactId = supplier.Id,
                         Lines = { new DocumentLine { Description = "Наем", Quantity = 1, UnitPrice = 400m, VatRate = 20, AccountId = (await t.Acc("602")).Id } },
                     },
                 })
        {
            await t.Documents.SaveDraftAsync(d);
            await t.Documents.PostAsync(d.Id);
        }
    }

    private static TaxDifference Temporary(TestDb t, decimal amount = 1200m) => new()
    {
        CompanyId = t.Company.Id, OriginYear = 2025, Description = "Неизплатени доходи по чл. 42", Nature = TaxDifferenceNature.Temporary,
        Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = amount, ExpectedReversalYear = 2026,
        LegalBasis = "чл. 42, ал. 1 ЗКПО", EvidenceReference = "Ведомост 12/2025",
    };

    private static TaxDifferenceReversal Reversal(TestDb t, int differenceId, decimal amount) => new()
    {
        CompanyId = t.Company.Id, TaxDifferenceId = differenceId, Year = 2026, Amount = amount,
        LegalBasis = "чл. 42, ал. 2 ЗКПО", EvidenceReference = "Платежно нареждане 15.03.2026",
    };

    [Fact]
    public void Calculator_applies_origin_year_amounts_and_reversals_in_the_opposite_direction()
    {
        var differences = new[]
        {
            new TaxDifferenceAmount(1, 2025, TaxDifferenceNature.Temporary, TaxDifferenceDirection.IncreaseTaxableResult, 1200m),
            new TaxDifferenceAmount(2, 2025, TaxDifferenceNature.Permanent, TaxDifferenceDirection.IncreaseTaxableResult, 300m),
            new TaxDifferenceAmount(3, 2025, TaxDifferenceNature.Temporary, TaxDifferenceDirection.DecreaseTaxableResult, 200m),
        };
        var reversals = new[]
        {
            new TaxDifferenceReversalAmount(10, 1, 2026, 700m),
            new TaxDifferenceReversalAmount(11, 3, 2026, 200m),
        };
        // 2025: increases 1200 + 300 = 1500, decreases 200, net +1300, temporary origins 1200 + 200 = 1400.
        Assert.Equal(new TaxDifferenceYearTotals(1500m, 200m, 1300m, 1400m, 0m), TaxDifferenceCalculator.Calculate(2025, differences, reversals));
        // 2026: reversal of an increase is a decrease (700); reversal of a decrease is an increase (200); net -500.
        Assert.Equal(new TaxDifferenceYearTotals(200m, 700m, -500m, 0m, 900m), TaxDifferenceCalculator.Calculate(2026, differences, reversals));
    }

    [Fact]
    public async Task Legal_basis_and_evidence_are_required()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new ClosingService(t.Db, t.Ledger);
        var d = Temporary(t);
        d.LegalBasis = " ";
        d.EvidenceReference = null;
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveTaxDifferenceAsync(d));
        Assert.Contains(ex.Errors, e => e.Contains("правно основание"));
        Assert.Contains(ex.Errors, e => e.Contains("документ"));
        Assert.False(await t.Db.TaxDifferences.AnyAsync());

        var saved = await svc.SaveTaxDifferenceAsync(Temporary(t));
        var r = Reversal(t, saved.Id, 100m);
        r.LegalBasis = null;
        r.EvidenceReference = "";
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveTaxDifferenceReversalAsync(r));
        Assert.Contains(ex.Errors, e => e.Contains("правно основание"));
        Assert.Contains(ex.Errors, e => e.Contains("документ"));

        var cents = Temporary(t, 10.005m);
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveTaxDifferenceAsync(cents));
        Assert.Contains(ex.Errors, e => e.Contains("стотинка"));
    }

    [Fact]
    public async Task Reversals_cannot_exceed_the_original_amount()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new ClosingService(t.Db, t.Ledger);
        var d = await svc.SaveTaxDifferenceAsync(Temporary(t));
        await svc.SaveTaxDifferenceReversalAsync(Reversal(t, d.Id, 700m));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveTaxDifferenceReversalAsync(Reversal(t, d.Id, 500.01m)));
        Assert.Contains(ex.Errors, e => e.Contains("500.00") || e.Contains("500,00"));
        await svc.SaveTaxDifferenceReversalAsync(Reversal(t, d.Id, 500m));
        var row = (await svc.TaxDifferencesAsync(t.Company.Id)).Single();
        Assert.Equal((1200m, 0m), (row.ReversedAmount, row.RemainingAmount));

        // A permanent difference never reverses.
        var permanent = await svc.SaveTaxDifferenceAsync(new TaxDifference
        {
            CompanyId = t.Company.Id, OriginYear = 2025, Description = "Глоба", Nature = TaxDifferenceNature.Permanent,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 50m, LegalBasis = "чл. 26, т. 2 ЗКПО", EvidenceReference = "НП 1/2025",
        });
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveTaxDifferenceReversalAsync(Reversal(t, permanent.Id, 10m)));
    }

    [Fact]
    public async Task Two_users_reversing_at_the_same_time_cannot_over_reverse()
    {
        await using var t = await TestDb.CreateAsync();
        var d = await new ClosingService(t.Db, t.Ledger).SaveTaxDifferenceAsync(Temporary(t));

        await using var dbA = t.NewContext();
        await using var dbB = t.NewContext();
        var userA = new ClosingService(dbA, new LedgerService(dbA));
        var userB = new ClosingService(dbB, new LedgerService(dbB));
        // B has validated 700 (remaining 1200) when A saves 700 too; together they would be 1400 > 1200.
        userB.BeforeReversalSaveForTests = () => userA.SaveTaxDifferenceReversalAsync(Reversal(t, d.Id, 700m));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => userB.SaveTaxDifferenceReversalAsync(Reversal(t, d.Id, 700m)));
        Assert.Contains(ex.Errors, e => e.Contains("друг потребител"));

        await using var check = t.NewContext();
        Assert.Equal(700m, (await check.TaxDifferenceReversals.Where(r => r.TaxDifferenceId == d.Id).ToListAsync()).Sum(r => r.Amount));
    }

    [Fact]
    public async Task An_edit_based_on_an_old_revision_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new ClosingService(t.Db, t.Ledger);
        var d = await svc.SaveTaxDifferenceAsync(Temporary(t));
        var row = (await svc.TaxDifferencesAsync(t.Company.Id)).Single();

        await using var other = t.NewContext();
        var first = await other.TaxDifferences.SingleAsync(x => x.Id == d.Id);
        await new ClosingService(other, new LedgerService(other)).SaveTaxDifferenceAsync(new TaxDifference
        {
            Id = d.Id, CompanyId = t.Company.Id, OriginYear = 2025, Description = "Променено", Nature = TaxDifferenceNature.Temporary,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 1000m, ExpectedReversalYear = 2026,
            LegalBasis = "чл. 42, ал. 1 ЗКПО", EvidenceReference = "Ведомост 12/2025", Revision = first.Revision,
        });

        await using var stale = t.NewContext();
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => new ClosingService(stale, new LedgerService(stale)).SaveTaxDifferenceAsync(new TaxDifference
        {
            Id = d.Id, CompanyId = t.Company.Id, OriginYear = 2025, Description = "Старо", Nature = TaxDifferenceNature.Temporary,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 900m, ExpectedReversalYear = 2026,
            LegalBasis = "чл. 42, ал. 1 ЗКПО", EvidenceReference = "Ведомост 12/2025", Revision = row.Revision,
        }));
        Assert.Contains(ex.Errors, e => e.Contains("друг потребител"));
        await using var check = t.NewContext();
        Assert.Equal(1000m, (await check.TaxDifferences.SingleAsync()).Amount);
    }

    [Fact]
    public async Task Registered_differences_change_the_tax_and_history_is_kept()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);
        var d = await svc.SaveTaxDifferenceAsync(Temporary(t));
        await svc.SaveTaxDifferenceReversalAsync(Reversal(t, d.Id, 700m));
        await svc.SaveTaxDifferenceAsync(new TaxDifference
        {
            CompanyId = t.Company.Id, OriginYear = 2026, Description = "Представителни разходи – непризнати", Nature = TaxDifferenceNature.Permanent,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 150m, LegalBasis = "чл. 26, т. 1 ЗКПО", EvidenceReference = "Фактура 55/2026",
        });

        // 600 profit + 150 permanent increase - 700 reversal of the 2025 temporary increase = 50; tax 10% = 5.00.
        var tax = await svc.TaxAsync(t.Company.Id, 2026, new YearEndInputs());
        Assert.Equal((150m, 700m), (tax.RegisteredDifferenceIncreases, tax.RegisteredDifferenceDecreases));
        Assert.Equal((50m, 5m), (tax.TaxResult, tax.Tax));

        var history = await svc.TaxDifferenceHistoryAsync(t.Company.Id, d.Id);
        Assert.Contains(history, h => h.EntityType == nameof(TaxDifference) && h.Action == "Added");
        Assert.Contains(history, h => h.EntityType == nameof(TaxDifferenceReversal) && h.Action == "Added" && h.Changes.Contains("700"));
        // The reversal raised the revision of the difference, which is logged too.
        Assert.Contains(history, h => h.EntityType == nameof(TaxDifference) && h.Action == "Modified" && h.Changes.Contains("Revision"));
        Assert.DoesNotContain(history, h => h.Changes.Contains("Представителни"));
    }

    [Fact]
    public async Task Closing_is_blocked_by_undocumented_or_inconsistent_differences()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);
        // A record from before legal basis and evidence were required.
        t.Db.TaxDifferences.Add(new TaxDifference
        {
            CompanyId = t.Company.Id, OriginYear = 2026, Description = "Стар запис", Nature = TaxDifferenceNature.Permanent,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 100m,
        });
        await t.Db.SaveChangesAsync();

        var checks = await svc.YearEndChecksAsync(t.Company.Id, 2026);
        Assert.Equal(2, checks.Count(c => c.Severity == YearEndCheckSeverity.Blocking));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CloseYearAsync(t.Company.Id, 2026, new YearEndInputs()));
        Assert.Contains(ex.Errors, e => e.Contains("правно основание"));
        Assert.False((await t.Db.FiscalYears.SingleAsync(f => f.CompanyId == t.Company.Id && f.Year == 2026)).IsClosed);

        var legacy = await t.Db.TaxDifferences.SingleAsync();
        legacy.LegalBasis = "чл. 26, т. 2 ЗКПО";
        legacy.EvidenceReference = "НП 3/2026";
        // A temporary difference whose expected reversal year has come but no reversal is recorded: a warning only.
        t.Db.TaxDifferences.Add(Temporary(t));
        await t.Db.SaveChangesAsync();
        checks = await svc.YearEndChecksAsync(t.Company.Id, 2026);
        Assert.DoesNotContain(checks, c => c.Severity == YearEndCheckSeverity.Blocking);
        Assert.Contains(checks, c => c.Severity == YearEndCheckSeverity.Warning && c.Message.Contains("1200.00"));

        // 600 + 100 permanent = 700; tax 70.00. The 2025 temporary difference does not affect 2026 without a reversal.
        var tax = await svc.CloseYearAsync(t.Company.Id, 2026, new YearEndInputs());
        Assert.Equal((700m, 70m), (tax.TaxableProfit, tax.Tax));
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveTaxDifferenceAsync(new TaxDifference
        {
            CompanyId = t.Company.Id, OriginYear = 2026, Description = "След приключване", Nature = TaxDifferenceNature.Permanent,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 1m, LegalBasis = "x", EvidenceReference = "y",
        }));
    }

    [Fact]
    public async Task A_damaged_register_stops_the_tax_computation()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new ClosingService(t.Db, t.Ledger);
        var (temporary, _) = await TestDb.AddTaxDifferencesAsync(t.Db, t.Company.Id);
        // Written around the service: a second reversal that brings the total to 1300 of 1200.
        t.Db.TaxDifferenceReversals.Add(new TaxDifferenceReversal { CompanyId = t.Company.Id, TaxDifferenceId = temporary.Id, Year = 2026, Amount = 600m });
        await t.Db.SaveChangesAsync();
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.TaxAsync(t.Company.Id, 2026, new YearEndInputs()));
        Assert.Contains(ex.Errors, e => e.Contains("надхвърлят"));
        Assert.Contains(await svc.YearEndChecksAsync(t.Company.Id, 2026), c => c.Severity == YearEndCheckSeverity.Blocking && c.Message.Contains("надхвърлят"));
    }

    [Fact]
    public async Task A_company_file_with_a_damaged_register_is_not_imported()
    {
        await using var t = await TestDb.CreateAsync();
        await TestDb.AddTaxDifferencesAsync(t.Db, t.Company.Id);
        var file = await CompanyTransfer.ExportAsync(t.Db, t.Company.Id);

        // Edit the file by hand: the reversal now exceeds its 1200 origin.
        var path = Path.Combine(Path.GetTempPath(), $"accai-damaged-{Guid.NewGuid():N}.accai");
        await File.WriteAllBytesAsync(path, file);
        try
        {
            await using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                await c.OpenAsync();
                await using var cmd = c.CreateCommand();
                cmd.CommandText = "UPDATE TaxDifferenceReversals SET Amount = '5000.0'";
                Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
            }
            var damaged = await File.ReadAllBytesAsync(path);
            await using var target = TestDb.CreateEmpty();
            var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.ImportAsync(target.Db, damaged));
            Assert.Contains(ex.Errors, e => e.Contains("надхвърлят"));
            Assert.False(await target.Db.Companies.AnyAsync());

            // The desktop import refuses it as well.
            var dir = Directory.CreateTempSubdirectory("accai-damaged");
            try
            {
                var dbPath = Path.Combine(dir.FullName, "accai.db");
                using (var desktop = new AccAI.Data.AccAIDbContext(AccAI.Data.Database.SqliteOptions(dbPath))) AccAI.Data.Database.Migrate(desktop);
                Assert.Throws<ValidationFailedException>(() => DataTransfer.ImportCompany(dbPath, path));
                using var read = new AccAI.Data.AccAIDbContext(AccAI.Data.Database.SqliteOptions(dbPath));
                Assert.False(read.Companies.Any());
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                dir.Delete(true);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public void Validator_reports_links_to_missing_rows_and_wrong_years()
    {
        var d = new TaxDifference { Id = 1, CompanyId = 1, OriginYear = 2025, Description = "x", Nature = TaxDifferenceNature.Temporary, Amount = 10m, ExpectedReversalYear = 2026 };
        var errors = TaxDifferenceRegisterValidator.StructuralErrors([d],
        [
            new TaxDifferenceReversal { Id = 1, CompanyId = 1, TaxDifferenceId = 99, Year = 2026, Amount = 1m },
            new TaxDifferenceReversal { Id = 2, CompanyId = 1, TaxDifferenceId = 1, Year = 2025, Amount = 1m },
            new TaxDifferenceReversal { Id = 3, CompanyId = 2, TaxDifferenceId = 1, Year = 2026, Amount = -1m },
        ]);
        Assert.Contains(errors, e => e.Contains("липсваща"));
        Assert.Contains(errors, e => e.Contains("след годината"));
        Assert.Contains(errors, e => e.Contains("друга фирма"));
        Assert.Contains(errors, e => e.Contains("положителна"));
    }
}
