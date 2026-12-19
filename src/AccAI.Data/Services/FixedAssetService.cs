using AccAI.Core.Assets;
using AccAI.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public sealed record AssetRegisterRow(int Id, string Code, string Name, DateOnly InUseDate, decimal Cost,
    decimal AccumulatedAccounting, decimal BookValue, decimal AccumulatedTax, decimal TaxValue, bool Disposed);

public class FixedAssetService(AccAIDbContext db, LedgerService ledger)
{
    public Task<List<FixedAsset>> ListAsync(int companyId) =>
        db.FixedAssets.Where(a => a.CompanyId == companyId).OrderBy(a => a.Code).ToListAsync();

    public async Task<FixedAsset> SaveAsync(FixedAsset a)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(a.Code)) errors.Add("Въведете инвентарен номер.");
        if (!Enum.IsDefined(a.TaxCategory)) { errors.Add("Невалидна данъчна категория (I–VII, чл. 55 ЗКПО)."); throw new ValidationFailedException(errors); }
        if (string.IsNullOrWhiteSpace(a.Name)) errors.Add("Въведете наименование.");
        if (a.Cost <= 0) errors.Add("Стойността трябва да е положителна.");
        if (a.SalvageValue < 0 || a.SalvageValue >= a.Cost) errors.Add("Остатъчната стойност е между 0 и стойността на актива.");
        if (a.UsefulLifeMonths <= 0) errors.Add("Въведете полезен живот в месеци.");
        if (a.InUseDate < a.AcquisitionDate) errors.Add("Датата на въвеждане е преди датата на придобиване.");
        if (a.TaxCategory == TaxCategory.VI && a.TaxRateOverride is null) errors.Add("За категория VI въведете данъчна норма според срока на правото.");
        if (a.IsElectricVehicle && a.TaxCategory != TaxCategory.V)
            errors.Add("Белегът „електрически автомобил“ е приложим само за актив от данъчна категория V.");
        errors.AddRange(DepreciationCalculator.AiHpcRegimeErrors(a));
        if (a.TaxRateOverride is { } taxRate && (taxRate < 0 || taxRate > DepreciationCalculator.MaxAllowedTaxRate(a)))
            errors.Add($"Данъчната норма не може да превишава законовия максимум {DepreciationCalculator.MaxAllowedTaxRate(a):0.##}% за избраната категория и дата на придобиване.");
        if (!a.AiHpcRegime)
        {
            a.AiHpcPurpose = AiHpcPurpose.None;
            a.AiHpcNewAndUnused = false;
            a.AiHpcOtherRegimeNotApplied = false;
        }
        a.AiHpcTechnicalSpecification = string.IsNullOrWhiteSpace(a.AiHpcTechnicalSpecification) ? null : a.AiHpcTechnicalSpecification.Trim();
        a.AiHpcEvidenceReference = string.IsNullOrWhiteSpace(a.AiHpcEvidenceReference) ? null : a.AiHpcEvidenceReference.Trim();
        var asset = await db.Accounts.FindAsync(a.AssetAccountId);
        if (asset == null || asset.Section != 2) errors.Add("Изберете сметка за дълготраен актив (раздел 2).");
        if (await db.FixedAssets.AnyAsync(x => x.CompanyId == a.CompanyId && x.Code == a.Code && x.Id != a.Id)) errors.Add("Инвентарният номер е зает.");
        if ((a.OpeningAccumulated > 0 || a.OpeningTaxAccumulated > 0) && a.OpeningDate is null) errors.Add("Въведете към коя дата е натрупаната амортизация.");
        var lastRun = await db.DepreciationRuns.Where(r => r.CompanyId == a.CompanyId)
            .OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).FirstOrDefaultAsync();
        if (a.Id == 0 && lastRun != null && DepreciationCalculator.FirstMonth(a) <= new DateOnly(lastRun.Year, lastRun.Month, 1))
            errors.Add($"Амортизацията е начислена до {lastRun.Month:00}.{lastRun.Year}. Въведете натрупаната амортизация към тази дата.");
        if (a.Id != 0 && await db.DepreciationRuns.AnyAsync(r => r.CompanyId == a.CompanyId) &&
            await db.FixedAssets.AsNoTracking().Where(x => x.Id == a.Id).Select(x => x.Cost).SingleAsync() != a.Cost)
            errors.Add("Стойността на актив с начислена амортизация се променя чрез преоценка.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (a.AccumulatedAccountId == 0 || a.ExpenseAccountId == 0)
        {
            var accounts = await db.Accounts.Where(x => x.CompanyId == a.CompanyId).ToDictionaryAsync(x => x.Code);
            if (a.AccumulatedAccountId == 0) a.AccumulatedAccountId = accounts[asset!.Code.StartsWith("21") ? "242" : "241"].Id;
            if (a.ExpenseAccountId == 0) a.ExpenseAccountId = accounts["603"].Id;
        }
        if (a.Id == 0) db.FixedAssets.Add(a);
        await db.SaveChangesAsync();
        return a;
    }

    /// <summary>
    /// Posts one entry for a month: Dt 603 / Ct 241 or 242 for every asset. Months must be posted in order and only once.
    /// </summary>
    public async Task<DepreciationRun> RunMonthAsync(int companyId, int year, int month)
    {
        if (await db.DepreciationRuns.AnyAsync(r => r.CompanyId == companyId && r.Year == year && r.Month == month))
            throw new ValidationFailedException(new[] { $"Амортизацията за {month:00}.{year} вече е начислена." });

        var assets = await db.FixedAssets.Where(a => a.CompanyId == companyId).ToListAsync();
        var lines = new List<JournalLine>();
        foreach (var a in assets)
        {
            var plan = DepreciationCalculator.Plan(a).FirstOrDefault(l => l.Year == year && l.Month == month);
            if (plan == null || plan.Accounting == 0) continue;
            lines.Add(new JournalLine { AccountId = a.ExpenseAccountId, Debit = plan.Accounting, Note = a.Code });
            lines.Add(new JournalLine { AccountId = a.AccumulatedAccountId, Credit = plan.Accounting, Note = a.Code });
        }

        var run = new DepreciationRun { CompanyId = companyId, Year = year, Month = month, Amount = lines.Sum(l => l.Debit) };
        await using var tx = await db.Database.BeginTransactionAsync();
        if (lines.Count > 0)
        {
            var entry = new JournalEntry
            {
                CompanyId = companyId,
                Date = new DateOnly(year, month, DateTime.DaysInMonth(year, month)),
                Description = $"Амортизация за {month:00}.{year}",
                Lines = lines,
            };
            await ledger.PostAsync(entry);
            run.JournalEntryId = entry.Id;
        }
        db.DepreciationRuns.Add(run);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return run;
    }

    /// <summary>
    /// Writes an asset off: Dt 241/242 accumulated depreciation, Dt 609 book value / Ct 20x cost.
    /// Depreciation for the disposal month must already be posted.
    /// </summary>
    public async Task DisposeAsync(int assetId, DateOnly date, string reason)
    {
        var a = await db.FixedAssets.SingleAsync(x => x.Id == assetId);
        if (a.DisposedDate != null) throw new ValidationFailedException(new[] { "Активът вече е отписан." });
        var posted = await PostedAccountingAsync(a, date);
        var bookValue = a.Cost - posted;
        var other = await db.Accounts.SingleAsync(x => x.CompanyId == a.CompanyId && x.Code == "609");

        var entry = new JournalEntry
        {
            CompanyId = a.CompanyId,
            Date = date,
            Description = $"Отписване на {a.Code} {a.Name}: {reason}",
            Lines = { new JournalLine { AccountId = a.AssetAccountId, Credit = a.Cost } },
        };
        if (posted > 0) entry.Lines.Add(new JournalLine { AccountId = a.AccumulatedAccountId, Debit = posted });
        if (bookValue > 0) entry.Lines.Add(new JournalLine { AccountId = other.Id, Debit = bookValue });

        await using var tx = await db.Database.BeginTransactionAsync();
        await ledger.PostAsync(entry);
        a.DisposedDate = date;
        a.DisposalEntryId = entry.Id;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>Accumulated accounting depreciation that was actually posted up to a date (plus the opening amount).</summary>
    private async Task<decimal> PostedAccountingAsync(FixedAsset a, DateOnly date)
    {
        var runs = await db.DepreciationRuns.Where(r => r.CompanyId == a.CompanyId).Select(r => new { r.Year, r.Month }).ToListAsync();
        var done = runs.Select(r => (r.Year, r.Month)).ToHashSet();
        return a.OpeningAccumulated + DepreciationCalculator.Plan(a)
            .Where(l => done.Contains((l.Year, l.Month)) && new DateOnly(l.Year, l.Month, 1) <= date)
            .Sum(l => l.Accounting);
    }

    /// <summary>Asset register (амортизационен план / ведомост) as of a date, by accounting and tax rules.</summary>
    public async Task<List<AssetRegisterRow>> RegisterAsync(int companyId, DateOnly asOf)
    {
        var result = new List<AssetRegisterRow>();
        foreach (var a in await ListAsync(companyId))
        {
            if (a.AcquisitionDate > asOf) continue;
            var acc = await PostedAccountingAsync(a, asOf);
            var tax = DepreciationCalculator.TaxUpTo(a, asOf);
            var disposed = a.DisposedDate is { } d && d <= asOf;
            result.Add(new AssetRegisterRow(a.Id, a.Code, a.Name, a.InUseDate, a.Cost, acc, disposed ? 0 : a.Cost - acc, tax,
                disposed ? 0 : a.Cost - tax, disposed));
        }
        return result;
    }
}
