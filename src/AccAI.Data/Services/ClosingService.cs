using AccAI.Core.Closing;
using AccAI.Core.Entities;
using Microsoft.EntityFrameworkCore;
using C = AccAI.Core.Ledger.ChartOfAccountsTemplate.Codes;

namespace AccAI.Data.Services;

public sealed record YearEndInputs(decimal OtherIncreases = 0, decimal OtherDecreases = 0);

public sealed record TaxLossRegisterRow(
    int Id, int OriginYear, decimal OriginalAmount, decimal UsedAmount,
    decimal RemainingAmount, int LastEligibleYear, bool EligibleForSelectedYear,
    bool GeneratedBySystem, string? Note);

public sealed record TaxResearchDevelopmentExpenseRow(
    int Id, int Year, string Description, ResearchDevelopmentActivityKind ActivityKind,
    decimal Amount, bool IsContracted, bool MarketTermsConfirmed, bool HasPublicFinancialAid,
    bool OtherRequirementsConfirmed, bool CapitalizedAsIntangibleAsset,
    bool QualifiesForArt69Paragraph1, decimal AdditionalReduction, string? EvidenceReference);

public sealed record TaxDifferenceReversalRegisterRow(
    int Id, int Year, decimal Amount, string? LegalBasis, string? EvidenceReference);

public sealed record TaxDifferenceRegisterRow(
    int Id, int OriginYear, string Description, TaxDifferenceNature Nature,
    TaxDifferenceDirection Direction, decimal Amount, decimal ReversedAmount,
    decimal RemainingAmount, int? ExpectedReversalYear, string? LegalBasis,
    string? EvidenceReference, IReadOnlyList<TaxDifferenceReversalRegisterRow> Reversals, int Revision = 0);

public enum YearEndCheckSeverity { Warning = 0, Blocking = 1 }

/// <summary>A finding before closing a year. Blocking findings stop the closing; warnings are shown and the user decides.</summary>
public sealed record YearEndCheck(YearEndCheckSeverity Severity, string Message);

/// <summary>Year-end closing (годишно приключване), corporate tax and the annual financial statements.</summary>
public class ClosingService(AccAIDbContext db, LedgerService ledger)
{
    /// <summary>Totals per posting account and contact for entries dated start..to, closing entries left out.</summary>
    public async Task<List<AccountTotals>> TotalsAsync(int companyId, DateOnly? start, DateOnly to)
    {
        var rows = await (from l in db.JournalLines
                          join e in db.JournalEntries on l.JournalEntryId equals e.Id
                          join a in db.Accounts on l.AccountId equals a.Id
                          where e.CompanyId == companyId && !e.IsClosing && e.Date <= to && (start == null || e.Date >= start)
                          select new { a.Code, l.ContactId, l.Debit, l.Credit }).ToListAsync();
        return rows.GroupBy(r => (r.Code, r.ContactId))
            .Select(g => new AccountTotals(g.Key.Code, g.Key.ContactId, g.Sum(r => r.Debit), g.Sum(r => r.Credit)))
            .ToList();
    }

    public async Task<(List<StatementLine> Balance, List<StatementLine> Income)> StatementsAsync(int companyId, int year)
    {
        var end = new DateOnly(year, 12, 31);
        var prevEnd = end.AddYears(-1);
        var balance = FinancialStatements.BalanceSheet(await TotalsAsync(companyId, null, end), await TotalsAsync(companyId, null, prevEnd));
        var income = FinancialStatements.IncomeStatement(
            await TotalsAsync(companyId, new DateOnly(year, 1, 1), end),
            await TotalsAsync(companyId, new DateOnly(year - 1, 1, 1), prevEnd));
        return (balance, income);
    }

    public async Task<List<TaxLossRegisterRow>> TaxLossesAsync(int companyId, int? taxYear = null)
    {
        var entries = await db.TaxLossCarryForwards.Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.OriginYear).ToListAsync();
        // SQLite does not translate SUM(decimal); load the small, company-scoped application list
        // and aggregate in memory so the same logic works on SQLite and PostgreSQL.
        var applications = await db.TaxLossApplications.Where(x => x.CompanyId == companyId)
            .Select(x => new { x.TaxLossCarryForwardId, x.Amount }).ToListAsync();
        var used = applications.GroupBy(x => x.TaxLossCarryForwardId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        return entries.Select(x =>
        {
            var applied = used.GetValueOrDefault(x.Id);
            var lastYear = TaxLossCalculator.LastEligibleYear(x.OriginYear);
            var forYear = taxYear ?? DateTime.Today.Year;
            return new TaxLossRegisterRow(x.Id, x.OriginYear, x.Amount, applied,
                Math.Max(x.Amount - applied, 0), lastYear,
                Math.Max(x.Amount - applied, 0) > 0 && TaxLossCalculator.IsEligibleForYear(forYear, x.OriginYear),
                x.GeneratedBySystem, x.Note);
        }).ToList();
    }

    public async Task<List<TaxResearchDevelopmentExpenseRow>> ResearchDevelopmentExpensesAsync(int companyId, int year)
    {
        var expenses = await db.TaxResearchDevelopmentExpenses.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Year == year)
            .OrderBy(x => x.Id).ToListAsync();
        return expenses.Select(x => new TaxResearchDevelopmentExpenseRow(
            x.Id, x.Year, x.Description, x.ActivityKind, x.Amount, x.IsContracted,
            x.MarketTermsConfirmed, x.HasPublicFinancialAid, x.OtherRequirementsConfirmed,
            x.CapitalizedAsIntangibleAsset, x.QualifiesForArt69Paragraph1,
            x.QualifiesForArt69Paragraph1 ? decimal.Round(x.Amount * 0.25m, 2, MidpointRounding.AwayFromZero) : 0m,
            x.EvidenceReference)).ToList();
    }

    public async Task<TaxResearchDevelopmentExpense> SaveResearchDevelopmentExpenseAsync(TaxResearchDevelopmentExpense expense)
    {
        var errors = new List<string>();
        if (expense.CompanyId == 0) errors.Add("Изберете фирма за разхода за НИД.");
        if (expense.Year < 2000 || expense.Year > DateTime.Today.Year)
            errors.Add("Данъчната година за разхода за НИД е невалидна.");
        if (string.IsNullOrWhiteSpace(expense.Description))
            errors.Add("Въведете описание на проекта/разхода за НИД.");
        if (expense.Amount <= 0)
            errors.Add("Размерът на разхода за НИД трябва да е положителен.");
        if (!Enum.IsDefined(typeof(ResearchDevelopmentActivityKind), expense.ActivityKind))
            errors.Add("Изберете валиден вид научноизследователска/развойна дейност.");
        if (expense.IsContracted && !expense.MarketTermsConfirmed)
            errors.Add("За възложена с договор НИД потвърдете, че възлагането е при пазарни условия, или не заявявайте допълнителното намаление.");
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == expense.CompanyId && f.Year == expense.Year && f.IsClosed))
            errors.Add("Финансовата година е приключена. Отворете я, преди да променяте разходите за НИД.");

        var existing = await db.TaxResearchDevelopmentExpenses.SingleOrDefaultAsync(x =>
            x.Id == expense.Id && x.CompanyId == expense.CompanyId);
        if (expense.Id != 0 && existing is null) errors.Add("Записът за разхода за НИД не е намерен.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (existing is null)
            db.TaxResearchDevelopmentExpenses.Add(expense);
        else
        {
            existing.Year = expense.Year;
            existing.Description = expense.Description.Trim();
            existing.ActivityKind = expense.ActivityKind;
            existing.Amount = expense.Amount;
            existing.IsContracted = expense.IsContracted;
            existing.MarketTermsConfirmed = expense.MarketTermsConfirmed;
            existing.HasPublicFinancialAid = expense.HasPublicFinancialAid;
            existing.OtherRequirementsConfirmed = expense.OtherRequirementsConfirmed;
            existing.CapitalizedAsIntangibleAsset = expense.CapitalizedAsIntangibleAsset;
            existing.EvidenceReference = expense.EvidenceReference;
            expense = existing;
        }
        expense.Description = expense.Description.Trim();
        await db.SaveChangesAsync();
        return expense;
    }

    public async Task DeleteResearchDevelopmentExpenseAsync(int companyId, int id)
    {
        var expense = await db.TaxResearchDevelopmentExpenses.SingleOrDefaultAsync(x =>
            x.Id == id && x.CompanyId == companyId)
            ?? throw new ValidationFailedException(new[] { "Записът за разхода за НИД не е намерен." });
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year == expense.Year && f.IsClosed))
            throw new ValidationFailedException(new[] { "Финансовата година е приключена. Отворете я, преди да изтривате разходи за НИД." });
        db.TaxResearchDevelopmentExpenses.Remove(expense);
        await db.SaveChangesAsync();
    }

    public async Task<List<TaxDifferenceRegisterRow>> TaxDifferencesAsync(int companyId)
    {
        var entries = await db.TaxDifferences.AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.OriginYear).ThenBy(x => x.Id).ToListAsync();
        var reversals = await db.TaxDifferenceReversals.AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.Year).ThenBy(x => x.Id).ToListAsync();

        return entries.Select(entry =>
        {
            var rows = reversals.Where(x => x.TaxDifferenceId == entry.Id).ToList();
            var reversed = rows.Sum(x => x.Amount);
            return new TaxDifferenceRegisterRow(
                entry.Id, entry.OriginYear, entry.Description, entry.Nature, entry.Direction,
                entry.Amount, reversed, Math.Max(entry.Amount - reversed, 0m),
                entry.ExpectedReversalYear, entry.LegalBasis, entry.EvidenceReference,
                rows.Select(x => new TaxDifferenceReversalRegisterRow(
                    x.Id, x.Year, x.Amount, x.LegalBasis, x.EvidenceReference)).ToList(),
                entry.Revision);
        }).ToList();
    }

    /// <summary>Test hook: runs after a reversal is validated and before it is saved, to simulate a concurrent user.</summary>
    internal Func<Task>? BeforeReversalSaveForTests { get; set; }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Records or edits a documented tax difference. The legal basis and the supporting document are required.
    /// An edit must carry the <see cref="TaxDifference.Revision"/> the user saw, so a change made in the meantime
    /// by someone else is not silently overwritten.
    /// </summary>
    public async Task<TaxDifference> SaveTaxDifferenceAsync(TaxDifference difference)
    {
        var errors = new List<string>();
        if (difference.CompanyId == 0) errors.Add("Изберете фирма за данъчната разлика.");
        if (difference.OriginYear < 2000 || difference.OriginYear > DateTime.Today.Year)
            errors.Add("Годината на възникване на данъчната разлика е невалидна.");
        if (string.IsNullOrWhiteSpace(difference.Description))
            errors.Add("Въведете описание на данъчната разлика.");
        if (difference.Amount <= 0m) errors.Add("Сумата на данъчната разлика трябва да е положителна.");
        else if (decimal.Round(difference.Amount, 2) != difference.Amount) errors.Add("Сумата се въвежда с точност до стотинка (евроцент).");
        if (!Enum.IsDefined(typeof(TaxDifferenceNature), difference.Nature))
            errors.Add("Изберете постоянна или временна разлика.");
        if (!Enum.IsDefined(typeof(TaxDifferenceDirection), difference.Direction))
            errors.Add("Изберете увеличение или намаление на данъчния резултат.");
        if (difference.Nature == TaxDifferenceNature.Temporary &&
            (difference.ExpectedReversalYear is null || difference.ExpectedReversalYear <= difference.OriginYear))
            errors.Add("За временна разлика посочете очаквана година на обратно проявление след годината на възникване.");
        if (difference.Nature == TaxDifferenceNature.Permanent && difference.ExpectedReversalYear is not null)
            errors.Add("Постоянната разлика не може да има година на обратно проявление.");
        if (string.IsNullOrWhiteSpace(difference.LegalBasis))
            errors.Add("Посочете правно основание (член, алинея и точка от ЗКПО).");
        if (string.IsNullOrWhiteSpace(difference.EvidenceReference))
            errors.Add("Посочете документ или доказателство за данъчната разлика.");
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == difference.CompanyId &&
                                               f.Year == difference.OriginYear && f.IsClosed))
            errors.Add("Финансовата година е приключена. Отворете я, преди да променяте данъчни разлики.");

        var existing = await db.TaxDifferences.SingleOrDefaultAsync(x =>
            x.Id == difference.Id && x.CompanyId == difference.CompanyId);
        if (difference.Id != 0 && existing is null) errors.Add("Записът за данъчната разлика не е намерен.");
        if (existing is not null && await db.TaxDifferenceReversals.AnyAsync(x => x.TaxDifferenceId == existing.Id))
            errors.Add("Данъчната разлика вече има обратно проявление и не може да бъде редактирана.");
        if (existing is not null && await db.FiscalYears.AnyAsync(f => f.CompanyId == existing.CompanyId &&
                                                                     f.Year == existing.OriginYear && f.IsClosed))
            errors.Add("Годината на възникване на записа е приключена. Отворете я, преди да го премествате.");
        if (existing is not null && existing.Revision != difference.Revision)
            errors.Add("Записът е променен от друг потребител след зареждането му. Презаредете и опитайте отново.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        difference.Description = difference.Description.Trim();
        difference.LegalBasis = Clean(difference.LegalBasis);
        difference.EvidenceReference = Clean(difference.EvidenceReference);
        if (existing is null)
        {
            difference.Revision = 0;
            db.TaxDifferences.Add(difference);
        }
        else
        {
            existing.OriginYear = difference.OriginYear;
            existing.Description = difference.Description;
            existing.Nature = difference.Nature;
            existing.Direction = difference.Direction;
            existing.Amount = difference.Amount;
            existing.ExpectedReversalYear = difference.ExpectedReversalYear;
            existing.LegalBasis = difference.LegalBasis;
            existing.EvidenceReference = difference.EvidenceReference;
            existing.Revision++;
            difference = existing;
        }
        await SaveConcurrentAsync();
        return difference;
    }

    /// <summary>Saves; a concurrency conflict on the revision becomes a message for the user, and nothing is written.</summary>
    private async Task SaveConcurrentAsync()
    {
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new ValidationFailedException(new[]
            {
                "Данъчната разлика беше променена или сторнирана от друг потребител в същото време. Нищо не е записано; презаредете и опитайте отново.",
            });
        }
    }

    public async Task DeleteTaxDifferenceAsync(int companyId, int id)
    {
        var difference = await db.TaxDifferences.SingleOrDefaultAsync(x =>
            x.Id == id && x.CompanyId == companyId)
            ?? throw new ValidationFailedException(new[] { "Записът за данъчната разлика не е намерен." });
        if (await db.TaxDifferenceReversals.AnyAsync(x => x.TaxDifferenceId == id))
            throw new ValidationFailedException(new[] { "Временната разлика вече има обратно проявление и не може да бъде изтрита." });
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year == difference.OriginYear && f.IsClosed))
            throw new ValidationFailedException(new[] { "Финансовата година е приключена. Отворете я, преди да изтривате данъчни разлики." });
        db.TaxDifferences.Remove(difference);
        await SaveConcurrentAsync();
    }

    /// <summary>
    /// Records (or edits) the reversal of a temporary difference in a later year. The total reversed can never exceed
    /// the original amount: the check and the save are protected by the difference's revision, so a reversal saved at
    /// the same time by another user makes this one fail instead of over-reversing.
    /// </summary>
    public async Task<TaxDifferenceReversal> SaveTaxDifferenceReversalAsync(TaxDifferenceReversal reversal)
    {
        var errors = new List<string>();
        if (reversal.CompanyId == 0) errors.Add("Изберете фирма за обратното проявление.");
        if (reversal.Year < 2000 || reversal.Year > DateTime.Today.Year)
            errors.Add("Годината на обратно проявление е невалидна.");
        if (reversal.Amount <= 0m) errors.Add("Сумата на обратното проявление трябва да е положителна.");
        else if (decimal.Round(reversal.Amount, 2) != reversal.Amount) errors.Add("Сумата се въвежда с точност до стотинка (евроцент).");
        if (string.IsNullOrWhiteSpace(reversal.LegalBasis))
            errors.Add("Посочете правно основание за обратното проявление.");
        if (string.IsNullOrWhiteSpace(reversal.EvidenceReference))
            errors.Add("Посочете документ или доказателство за обратното проявление.");
        var origin = await db.TaxDifferences.SingleOrDefaultAsync(x =>
            x.Id == reversal.TaxDifferenceId && x.CompanyId == reversal.CompanyId);
        if (origin is null)
            errors.Add("Не е намерена първоначалната данъчна разлика.");
        else
        {
            if (origin.Nature != TaxDifferenceNature.Temporary)
                errors.Add("Обратно проявление може да се запише само за временна данъчна разлика.");
            if (reversal.Year <= origin.OriginYear)
                errors.Add("Обратното проявление трябва да е в година след възникването на разликата.");
            var prior = await db.TaxDifferenceReversals.Where(x =>
                    x.CompanyId == reversal.CompanyId &&
                    x.TaxDifferenceId == reversal.TaxDifferenceId &&
                    x.Id != reversal.Id)
                .Select(x => new { x.Amount }).ToListAsync();
            var already = prior.Sum(x => x.Amount);
            if (already + reversal.Amount > origin.Amount)
                errors.Add($"Общата сума на обратните проявления не може да надвишава първоначалната временна разлика. Остатък за сторниране: {Math.Max(origin.Amount - already, 0m):0.00}.");
        }
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == reversal.CompanyId &&
                                               f.Year == reversal.Year && f.IsClosed))
            errors.Add("Финансовата година е приключена. Отворете я, преди да записвате обратно проявление.");

        var existing = await db.TaxDifferenceReversals.SingleOrDefaultAsync(x =>
            x.Id == reversal.Id && x.CompanyId == reversal.CompanyId);
        if (reversal.Id != 0 && existing is null) errors.Add("Записът за обратно проявление не е намерен.");
        if (existing is not null && existing.TaxDifferenceId != reversal.TaxDifferenceId)
            errors.Add("Обратното проявление не може да се прехвърля към друга данъчна разлика.");
        if (existing is not null && await db.FiscalYears.AnyAsync(f => f.CompanyId == existing.CompanyId &&
                                                                     f.Year == existing.Year && f.IsClosed))
            errors.Add("Годината на записаното обратно проявление е приключена.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (BeforeReversalSaveForTests is { } hook) await hook();

        reversal.LegalBasis = Clean(reversal.LegalBasis);
        reversal.EvidenceReference = Clean(reversal.EvidenceReference);
        if (existing is null)
            db.TaxDifferenceReversals.Add(reversal);
        else
        {
            existing.Year = reversal.Year;
            existing.Amount = reversal.Amount;
            existing.LegalBasis = reversal.LegalBasis;
            existing.EvidenceReference = reversal.EvidenceReference;
            reversal = existing;
        }
        // Same SaveChanges (one database transaction): the reversal and the raised revision of its origin.
        origin!.Revision++;
        await SaveConcurrentAsync();
        return reversal;
    }

    public async Task DeleteTaxDifferenceReversalAsync(int companyId, int id)
    {
        var reversal = await db.TaxDifferenceReversals.SingleOrDefaultAsync(x =>
            x.Id == id && x.CompanyId == companyId)
            ?? throw new ValidationFailedException(new[] { "Записът за обратно проявление не е намерен." });
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year == reversal.Year && f.IsClosed))
            throw new ValidationFailedException(new[] { "Финансовата година е приключена. Отворете я, преди да изтривате обратно проявление." });
        var origin = await db.TaxDifferences.SingleAsync(x => x.Id == reversal.TaxDifferenceId);
        origin.Revision++;
        db.TaxDifferenceReversals.Remove(reversal);
        await SaveConcurrentAsync();
    }

    /// <summary>
    /// Change history of one tax difference and its reversals, newest first, from the audit log
    /// (who, when, what action and the values written).
    /// </summary>
    public async Task<List<AuditEntry>> TaxDifferenceHistoryAsync(int companyId, int taxDifferenceId)
    {
        var key = taxDifferenceId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => a.CompanyId == companyId &&
                        ((a.EntityType == nameof(TaxDifference) && a.EntityId == key) || a.EntityType == nameof(TaxDifferenceReversal)))
            .ToListAsync();
        return rows.Where(a => a.EntityType == nameof(TaxDifference) || ReversalBelongsTo(a, taxDifferenceId))
            .OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id).ToList();
    }

    private static bool ReversalBelongsTo(AuditEntry a, int taxDifferenceId)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(a.Changes);
            return json.RootElement.TryGetProperty(nameof(TaxDifferenceReversal.TaxDifferenceId), out var v) &&
                   v.ValueKind == System.Text.Json.JsonValueKind.Number && v.GetInt32() == taxDifferenceId;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private async Task<TaxDifferenceYearTotals> TaxDifferenceTotalsAsync(int companyId, int year)
    {
        var differences = await db.TaxDifferences.AsNoTracking()
            .Where(x => x.CompanyId == companyId).ToListAsync();
        var allReversals = await db.TaxDifferenceReversals.AsNoTracking()
            .Where(x => x.CompanyId == companyId).ToListAsync();
        var structural = TaxDifferenceRegisterValidator.StructuralErrors(differences, allReversals);
        if (structural.Count > 0)
            throw new ValidationFailedException(new[] { "Регистърът на данъчните разлики е невалиден и данъкът не може да бъде изчислен:" }.Concat(structural).ToList());
        return TaxDifferenceCalculator.Calculate(year,
            differences.Select(x => new TaxDifferenceAmount(x.Id, x.OriginYear, x.Nature, x.Direction, x.Amount)),
            allReversals.Where(x => x.Year == year).Select(x => new TaxDifferenceReversalAmount(x.Id, x.TaxDifferenceId, x.Year, x.Amount)));
    }

    private async Task<decimal> ResearchDevelopmentReductionAsync(int companyId, int year)
    {
        var expenses = await db.TaxResearchDevelopmentExpenses
            .Where(x => x.CompanyId == companyId && x.Year == year)
            .ToListAsync();
        var eligibleBase = expenses.Where(x => x.QualifiesForArt69Paragraph1)
            .Sum(x => x.Amount);
        return decimal.Round(eligibleBase * 0.25m, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Registers a verified opening tax-loss balance from a prior year.</summary>
    public async Task<TaxLossCarryForward> SaveTaxLossAsync(TaxLossCarryForward loss)
    {
        var errors = new List<string>();
        if (loss.CompanyId == 0) errors.Add("Изберете фирма за данъчната загуба.");
        if (loss.OriginYear < 2000 || loss.OriginYear >= DateTime.Today.Year)
            errors.Add("Въведете година на възникване, която е приключила.");
        if (loss.Amount <= 0) errors.Add("Размерът на данъчната загуба трябва да е положителен.");
        if (loss.GeneratedBySystem) errors.Add("Автоматично генерирана загуба не може да се редактира ръчно.");

        var existing = await db.TaxLossCarryForwards.SingleOrDefaultAsync(x =>
            x.Id == loss.Id && x.CompanyId == loss.CompanyId);
        if (loss.Id != 0 && existing is null) errors.Add("Записът за данъчната загуба не е намерен.");
        if (existing?.GeneratedBySystem == true) errors.Add("Автоматично генерирана загуба не може да се редактира.");
        if (existing is not null && await db.TaxLossApplications.AnyAsync(x => x.TaxLossCarryForwardId == existing.Id))
            errors.Add("Загубата вече е използвана в приключена година и не може да се редактира.");
        if (await db.TaxLossCarryForwards.AnyAsync(x => x.CompanyId == loss.CompanyId &&
                x.OriginYear == loss.OriginYear && x.Id != loss.Id))
            errors.Add($"За {loss.OriginYear} г. вече има записана данъчна загуба.");

        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (existing is null)
        {
            loss.GeneratedBySystem = false;
            db.TaxLossCarryForwards.Add(loss);
        }
        else
        {
            existing.OriginYear = loss.OriginYear;
            existing.Amount = loss.Amount;
            existing.Note = loss.Note;
            loss = existing;
        }
        await db.SaveChangesAsync();
        return loss;
    }

    public async Task DeleteTaxLossAsync(int companyId, int taxLossId)
    {
        var loss = await db.TaxLossCarryForwards.SingleOrDefaultAsync(x => x.Id == taxLossId && x.CompanyId == companyId)
            ?? throw new ValidationFailedException(new[] { "Записът за данъчната загуба не е намерен." });
        if (loss.GeneratedBySystem)
            throw new ValidationFailedException(new[] { "Автоматично генерирана загуба не може да се изтрива ръчно." });
        if (await db.TaxLossApplications.AnyAsync(x => x.TaxLossCarryForwardId == taxLossId))
            throw new ValidationFailedException(new[] { "Загубата вече е използвана в приключена година и не може да се изтрие." });
        db.TaxLossCarryForwards.Remove(loss);
        await db.SaveChangesAsync();
    }

    private async Task<TaxLossCarryForwardResult> CalculateTaxLossCarryForwardAsync(int companyId, int year, decimal positiveTaxResult)
    {
        var entries = await db.TaxLossCarryForwards.Where(x => x.CompanyId == companyId).ToListAsync();
        var applications = await db.TaxLossApplications
            .Where(x => x.CompanyId == companyId && x.Year < year)
            .Select(x => new { x.TaxLossCarryForwardId, x.Amount }).ToListAsync();
        var used = applications.GroupBy(x => x.TaxLossCarryForwardId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var balances = entries.Select(x => new TaxLossBalance(
            x.Id, x.OriginYear, Math.Max(x.Amount - used.GetValueOrDefault(x.Id), 0)));
        return TaxLossCalculator.Calculate(year, positiveTaxResult, balances);
    }

    /// <summary>The tax computation for the year: accounting result before tax, adjusted for tax depreciation (ЗКПО).</summary>
    public async Task<TaxComputation> TaxAsync(int companyId, int year, YearEndInputs inputs)
    {
        var totals = await TotalsAsync(companyId, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        var income = FinancialStatements.IncomeStatement(totals, Array.Empty<AccountTotals>());
        var beforeTax = income.Single(l => l.Key == "PBT").Current;

        var assets = new FixedAssetService(db, ledger);
        var now = await assets.RegisterAsync(companyId, new DateOnly(year, 12, 31));
        var before = (await assets.RegisterAsync(companyId, new DateOnly(year - 1, 12, 31))).ToDictionary(r => r.Id);
        decimal accounting = 0, tax = 0;
        foreach (var r in now)
        {
            var b = before.GetValueOrDefault(r.Id);
            accounting += r.AccumulatedAccounting - (b?.AccumulatedAccounting ?? 0);
            tax += r.AccumulatedTax - (b?.AccumulatedTax ?? 0);
        }
        var rdReduction = await ResearchDevelopmentReductionAsync(companyId, year);
        var taxDifferences = await TaxDifferenceTotalsAsync(companyId, year);
        var taxResult = beforeTax + accounting - tax + inputs.OtherIncreases - inputs.OtherDecreases +
            taxDifferences.Increases - taxDifferences.Decreases - rdReduction;
        var lossCarryForward = await CalculateTaxLossCarryForwardAsync(companyId, year, Math.Max(taxResult, 0));
        return new TaxComputation(beforeTax, accounting, tax, inputs.OtherIncreases, inputs.OtherDecreases,
            lossCarryForward.AvailableLosses, lossCarryForward, rdReduction, taxDifferences);
    }

    /// <summary>
    /// Everything that must be right before a year is closed. Blocking findings make <see cref="CloseYearAsync"/>
    /// refuse; warnings are for the accountant to review.
    /// </summary>
    public async Task<List<YearEndCheck>> YearEndChecksAsync(int companyId, int year)
    {
        var checks = new List<YearEndCheck>();
        void Block(string m) => checks.Add(new(YearEndCheckSeverity.Blocking, m));
        void Warn(string m) => checks.Add(new(YearEndCheckSeverity.Warning, m));

        var fy = await db.FiscalYears.AsNoTracking().SingleOrDefaultAsync(f => f.CompanyId == companyId && f.Year == year);
        if (fy is null) { Block($"Няма финансова {year} година."); return checks; }
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year < year && !f.IsClosed))
            Block("Първо приключете предходните години.");
        if (await db.Documents.AnyAsync(d => d.CompanyId == companyId && d.Status == DocumentStatus.Draft &&
                                             d.TaxEventDate >= fy.StartDate && d.TaxEventDate <= fy.EndDate))
            Block("В годината има неосчетоводени чернови документи.");

        var differences = await db.TaxDifferences.AsNoTracking().Where(x => x.CompanyId == companyId).ToListAsync();
        var reversals = await db.TaxDifferenceReversals.AsNoTracking().Where(x => x.CompanyId == companyId).ToListAsync();
        foreach (var e in TaxDifferenceRegisterValidator.StructuralErrors(differences, reversals)) Block(e);
        // Only the records that change this year's tax result must be documented before this year is closed.
        foreach (var e in TaxDifferenceRegisterValidator.DocumentationErrors(
                     differences.Where(d => d.OriginYear == year), reversals.Where(r => r.Year == year))) Block(e);
        foreach (var d in differences.Where(d => d.Nature == TaxDifferenceNature.Temporary && d.ExpectedReversalYear <= year))
        {
            var remaining = d.Amount - reversals.Where(r => r.TaxDifferenceId == d.Id).Sum(r => r.Amount);
            if (remaining > 0)
                Warn($"Временната разлика „{d.Description}“ ({d.OriginYear} г.) е с очаквано обратно проявление през {d.ExpectedReversalYear} г., " +
                     $"но остават несторнирани {remaining:0.00}. Проверете дали условието за обратно проявление е настъпило.");
        }

        var (balance, _) = await StatementsAsync(companyId, year);
        var assets = balance.Single(l => l.Key == "A.T").Current;
        var liabilities = balance.Single(l => l.Key == "P.T").Current;
        if (assets != liabilities)
            Block($"Балансът не е равен: актив {assets:0.00}, пасив {liabilities:0.00}. Открийте разликата преди приключване.");
        return checks;
    }

    /// <summary>
    /// Closes the year: books the profit tax (Dt 691 / Ct 452), closes revenue and expense accounts to 123,
    /// locks the year, opens the next one and moves the result to 121 or 122 on 1 January.
    /// </summary>
    public async Task<TaxComputation> CloseYearAsync(int companyId, int year, YearEndInputs inputs)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var fy = await db.FiscalYears.SingleOrDefaultAsync(f => f.CompanyId == companyId && f.Year == year)
                 ?? throw new ValidationFailedException(new[] { $"Няма финансова {year} година." });
        if (fy.IsClosed) throw new ValidationFailedException(new[] { $"Финансовата {year} година вече е приключена." });
        var blocking = (await YearEndChecksAsync(companyId, year))
            .Where(c => c.Severity == YearEndCheckSeverity.Blocking).Select(c => c.Message).ToList();
        if (blocking.Count > 0) throw new ValidationFailedException(blocking);

        var accounts = await new AccountService(db).EnsureTemplateAccountsAsync(companyId);
        var end = fy.EndDate;

        var tax = await TaxAsync(companyId, year, inputs);

        // Persist the FIFO loss applications as auditable rows. They are deleted if this year is reopened.
        if (tax.LossCarryForward is { } carry)
        {
            foreach (var use in carry.Usages)
                db.TaxLossApplications.Add(new TaxLossApplication
                {
                    CompanyId = companyId, Year = year, TaxLossCarryForwardId = use.TaxLossId, Amount = use.Amount,
                });
        }

        // A negative tax result creates a new annual loss automatically. It is not deductible in its origin year.
        if (tax.TaxResult < 0 && !await db.TaxLossCarryForwards.AnyAsync(x =>
                x.CompanyId == companyId && x.OriginYear == year))
        {
            db.TaxLossCarryForwards.Add(new TaxLossCarryForward
            {
                CompanyId = companyId, OriginYear = year, Amount = -tax.TaxResult,
                GeneratedBySystem = true, Note = $"Автоматично генерирана при приключване на {year} г.",
            });
        }

        if (tax.Tax > 0)
        {
            await ledger.PostAsync(new JournalEntry
            {
                CompanyId = companyId, Date = end, Description = $"Корпоративен данък за {year} г.",
                Lines =
                {
                    new JournalLine { AccountId = accounts[C.ProfitTaxExpense].Id, Debit = tax.Tax },
                    new JournalLine { AccountId = accounts[C.ProfitTax].Id, Credit = tax.Tax },
                },
            }, ignoreLock: true);
        }

        // Close every revenue and expense account to 123.
        var totals = await TotalsAsync(companyId, fy.StartDate, end);
        var byCode = accounts.Values.ToDictionary(a => a.Code);
        var lines = new List<JournalLine>();
        foreach (var g in totals.Where(t => t.Code[0] is '6' or '7').GroupBy(t => t.Code))
        {
            var bal = g.Sum(t => t.Balance);
            if (bal == 0) continue;
            var id = byCode[g.Key].Id;
            lines.Add(bal > 0 ? new JournalLine { AccountId = id, Credit = bal } : new JournalLine { AccountId = id, Debit = -bal });
        }
        var resultAccount = accounts[C.CurrentResult].Id;
        if (lines.Count > 0)
        {
            var d = lines.Sum(l => l.Debit) - lines.Sum(l => l.Credit);
            if (d != 0)
                lines.Add(d > 0 ? new JournalLine { AccountId = resultAccount, Credit = d } : new JournalLine { AccountId = resultAccount, Debit = -d });
            await ledger.PostAsync(new JournalEntry
            {
                CompanyId = companyId, Date = end, Description = $"Приключване на приходите и разходите за {year} г.",
                IsClosing = true, Lines = lines,
            }, ignoreLock: true);
        }

        // Profit (credit balance on 123) goes to 121, a loss to 122, on the first day of the next year.
        var next = await db.FiscalYears.SingleOrDefaultAsync(f => f.CompanyId == companyId && f.Year == year + 1)
                   ?? await new CompanyService(db).OpenFiscalYearAsync(companyId, year + 1);
        var r123 = (await TotalsAsync(companyId, null, end)).Where(t => t.Code == C.CurrentResult).Sum(t => t.Balance)
                   + (await ClosingEntryEffectAsync(companyId, resultAccount, end));
        if (r123 != 0)
        {
            var profit = r123 < 0;
            await ledger.PostAsync(new JournalEntry
            {
                CompanyId = companyId, Date = next.StartDate,
                Description = profit ? $"Печалба за {year} г. към неразпределена печалба" : $"Загуба за {year} г. към непокрита загуба",
                Lines = profit
                    ? new List<JournalLine>
                    {
                        new() { AccountId = resultAccount, Debit = -r123 },
                        new() { AccountId = accounts[C.RetainedEarnings].Id, Credit = -r123 },
                    }
                    : new List<JournalLine>
                    {
                        new() { AccountId = accounts[C.AccumulatedLoss].Id, Debit = r123 },
                        new() { AccountId = resultAccount, Credit = r123 },
                    },
            }, ignoreLock: true);
        }

        fy.IsClosed = true;
        fy.LockedUntil = fy.EndDate;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return tax;
    }

    private async Task<decimal> ClosingEntryEffectAsync(int companyId, int accountId, DateOnly to)
    {
        var rows = await (from l in db.JournalLines
                          join e in db.JournalEntries on l.JournalEntryId equals e.Id
                          where e.CompanyId == companyId && e.IsClosing && l.AccountId == accountId && e.Date <= to
                          select new { l.Debit, l.Credit }).ToListAsync();
        return rows.Sum(r => r.Debit - r.Credit);
    }

    /// <summary>Reopens the last closed year: reverses the closing, tax and result-transfer entries.</summary>
    public async Task ReopenYearAsync(int companyId, int year)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var fy = await db.FiscalYears.SingleAsync(f => f.CompanyId == companyId && f.Year == year);
        if (!fy.IsClosed) throw new ValidationFailedException(new[] { $"Финансовата {year} година не е приключена." });
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year > year && f.IsClosed))
            throw new ValidationFailedException(new[] { "Може да се отвори само последната приключена година." });
        fy.IsClosed = false;

        // Undo loss applications made by this closing, and remove any loss automatically generated from this year's result.
        var applications = await db.TaxLossApplications.Where(x => x.CompanyId == companyId && x.Year == year).ToListAsync();
        db.TaxLossApplications.RemoveRange(applications);
        var generatedLoss = await db.TaxLossCarryForwards.SingleOrDefaultAsync(x =>
            x.CompanyId == companyId && x.OriginYear == year && x.GeneratedBySystem);
        if (generatedLoss is not null) db.TaxLossCarryForwards.Remove(generatedLoss);
        await db.SaveChangesAsync();

        var next = new DateOnly(year + 1, 1, 1);
        var entries = await db.JournalEntries
            .Where(e => e.CompanyId == companyId && !e.IsReversed && e.ReversesEntryId == null &&
                        ((e.Date == fy.EndDate && (e.IsClosing || e.Description.StartsWith("Корпоративен данък"))) ||
                         (e.Date == next && (e.Description.StartsWith("Печалба за") || e.Description.StartsWith("Загуба за")))))
            .OrderByDescending(e => e.Date).ToListAsync();
        foreach (var e in entries) await ledger.ReverseAsync(e.Id, e.Date, "Отваряне на годината", ignoreLock: true);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
