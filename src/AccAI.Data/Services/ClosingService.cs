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
        var taxResult = beforeTax + accounting - tax + inputs.OtherIncreases - inputs.OtherDecreases - rdReduction;
        var lossCarryForward = await CalculateTaxLossCarryForwardAsync(companyId, year, Math.Max(taxResult, 0));
        return new TaxComputation(beforeTax, accounting, tax, inputs.OtherIncreases, inputs.OtherDecreases,
            lossCarryForward.AvailableLosses, lossCarryForward, rdReduction);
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
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year < year && !f.IsClosed))
            throw new ValidationFailedException(new[] { "Първо приключете предходните години." });
        if (await db.Documents.AnyAsync(d => d.CompanyId == companyId && d.Status == DocumentStatus.Draft &&
                                             d.TaxEventDate >= fy.StartDate && d.TaxEventDate <= fy.EndDate))
            throw new ValidationFailedException(new[] { "В годината има неосчетоводени чернови документи." });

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
