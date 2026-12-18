using AccAI.Core.Entities;
using AccAI.Core.Vat;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public sealed record VatPeriodData(
    VatPeriod Period,
    List<SalesLedgerRow> Sales,
    List<PurchaseLedgerRow> Purchases,
    List<ViesRow> Vies,
    VatReturnFigures Figures,
    VatReturn? Filed);

/// <summary>VAT ledgers, the VAT return and the NAP files for one monthly period.</summary>
public class VatService(AccAIDbContext db)
{
    public async Task<VatPeriodData> PrepareAsync(int companyId, VatPeriod period, decimal? coefficient = null)
    {
        // Documents of the period, plus earlier ones cancelled in it (they get an opposite-sign row).
        var docs = await db.Documents.AsNoTracking().Include(d => d.Lines).Include(d => d.Contact)
            .Where(d => d.CompanyId == companyId && d.Status != DocumentStatus.Draft &&
                        ((d.TaxEventDate >= period.Start && d.TaxEventDate <= period.End) ||
                         (d.CancelledOn >= period.Start && d.CancelledOn <= period.End)))
            .ToListAsync();
        var (sales, purchases) = VatLedgerBuilder.Build(docs, period);

        var filed = await db.VatReturns.AsNoTracking()
            .SingleOrDefaultAsync(r => r.CompanyId == companyId && r.Year == period.Year && r.Month == period.Month);
        var credit = await AvailableCreditAsync(companyId, period);
        var figures = VatReturnCalculator.Calculate(sales, purchases, coefficient ?? filed?.Coefficient ?? 0, credit);
        return new VatPeriodData(period, sales, purchases, VatLedgerBuilder.Vies(sales), figures, filed);
    }

    /// <summary>
    /// Annual turnover monitor under ZDDS art. 168v. It uses posted sales documents and
    /// separately registered non-invoice events. Unclear categories remain in the review band.
    /// </summary>
    public async Task<VatTurnoverOverview> AnnualTurnoverAsync(int companyId, int year)
    {
        try { _ = VatTurnoverCalculator.ThresholdForYear(year); }
        catch (ArgumentOutOfRangeException)
        {
            throw new ValidationFailedException(new[] {
                "Калкулаторът на годишния праг е наличен за 2026–2029 г. Проверете отделно преходния режим за 2025 г. и актуализирайте прага за следващи години."
            });
        }
        var current = await TurnoverForYearAsync(companyId, year);
        try { _ = VatTurnoverCalculator.ThresholdForYear(year - 1); }
        catch (ArgumentOutOfRangeException) { return current; }
        return current with { PreviousYear = await TurnoverForYearAsync(companyId, year - 1) };
    }

    private async Task<VatTurnoverOverview> TurnoverForYearAsync(int companyId, int year)
    {
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        var documents = await db.Documents.AsNoTracking().Include(d => d.Lines)
            .Where(d => d.CompanyId == companyId && d.Direction == DocumentDirection.Sale &&
                        d.Status != DocumentStatus.Draft &&
                        ((d.TaxEventDate >= start && d.TaxEventDate <= end) ||
                         (d.CancelledOn >= start && d.CancelledOn <= end)))
            .ToListAsync();
        var adjustments = await db.VatTurnoverAdjustments.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Date >= start && x.Date <= end)
            .ToListAsync();
        return VatTurnoverCalculator.Calculate(year, documents, adjustments);
    }

    public async Task<VatTurnoverAdjustment> SaveTurnoverAdjustmentAsync(VatTurnoverAdjustment adjustment)
    {
        var errors = new List<string>();
        if (adjustment.CompanyId == 0) errors.Add("Изберете фирма за събитието по оборота.");
        if (adjustment.Date.Year < 2000 || adjustment.Date.Year > DateTime.Today.Year + 1)
            errors.Add("Датата на събитието по оборота е невалидна.");
        if (adjustment.Amount == 0) errors.Add("Сумата на събитието по оборота не може да е нула.");
        if (string.IsNullOrWhiteSpace(adjustment.Description)) errors.Add("Въведете описание на събитието.");
        if (!Enum.IsDefined(typeof(VatTurnoverManualDecision), adjustment.Decision))
            errors.Add("Изберете валидна класификация на събитието.");
        if (adjustment.Decision is VatTurnoverManualDecision.Include or VatTurnoverManualDecision.Exclude)
        {
            if (string.IsNullOrWhiteSpace(adjustment.LegalBasis))
                errors.Add("При ръчно включване или изключване посочете законово основание по чл. 168в ЗДДС.");
            if (string.IsNullOrWhiteSpace(adjustment.EvidenceReference))
                errors.Add("При ръчно включване или изключване посочете документ/доказателство.");
        }
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == adjustment.CompanyId &&
                                               f.Year == adjustment.Date.Year && f.IsClosed))
            errors.Add("Финансовата година е приключена. Отворете я, преди да променяте оборотни събития.");

        var existing = await db.VatTurnoverAdjustments.SingleOrDefaultAsync(x =>
            x.Id == adjustment.Id && x.CompanyId == adjustment.CompanyId);
        if (adjustment.Id != 0 && existing is null) errors.Add("Оборотното събитие не е намерено.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (existing is null)
            db.VatTurnoverAdjustments.Add(adjustment);
        else
        {
            existing.Date = adjustment.Date;
            existing.Amount = adjustment.Amount;
            existing.Description = adjustment.Description.Trim();
            existing.Decision = adjustment.Decision;
            existing.LegalBasis = string.IsNullOrWhiteSpace(adjustment.LegalBasis) ? null : adjustment.LegalBasis.Trim();
            existing.EvidenceReference = string.IsNullOrWhiteSpace(adjustment.EvidenceReference) ? null : adjustment.EvidenceReference.Trim();
            adjustment = existing;
        }
        adjustment.Description = adjustment.Description.Trim();
        adjustment.LegalBasis = string.IsNullOrWhiteSpace(adjustment.LegalBasis) ? null : adjustment.LegalBasis.Trim();
        adjustment.EvidenceReference = string.IsNullOrWhiteSpace(adjustment.EvidenceReference) ? null : adjustment.EvidenceReference.Trim();
        await db.SaveChangesAsync();
        return adjustment;
    }

    public async Task DeleteTurnoverAdjustmentAsync(int companyId, int id)
    {
        var adjustment = await db.VatTurnoverAdjustments.SingleOrDefaultAsync(x =>
            x.Id == id && x.CompanyId == companyId)
            ?? throw new ValidationFailedException(new[] { "Оборотното събитие не е намерено." });
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId &&
                                               f.Year == adjustment.Date.Year && f.IsClosed))
            throw new ValidationFailedException(new[] { "Финансовата година е приключена. Отворете я, преди да изтривате оборотни събития." });
        db.VatTurnoverAdjustments.Remove(adjustment);
        await db.SaveChangesAsync();
    }

    public async Task<decimal> AvailableCreditAsync(int companyId, VatPeriod period)
    {
        var earlier = await db.VatReturns.AsNoTracking().Where(r => r.CompanyId == companyId).ToListAsync();
        return VatReturnCalculator.AvailableCredit(
            earlier.Select(r => (new VatPeriod(r.Year, r.Month), r.Refundable, r.CreditUsed)), period);
    }

    /// <summary>Writes DEKLAR.TXT, POKUPKI.TXT, PRODAGBI.TXT and, when there are EU supplies, VIES.TXT. Returns the paths.</summary>
    public async Task<List<string>> ExportAsync(int companyId, VatPeriod period, string folder, decimal? coefficient = null)
    {
        var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == companyId);
        var errors = CheckCompany(company);
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var data = await PrepareAsync(companyId, period, coefficient);

        Directory.CreateDirectory(folder);
        var files = new List<(string Name, byte[] Bytes)>
        {
            ("DEKLAR.TXT", NapFiles.Deklar(company, period, data.Figures)),
            ("POKUPKI.TXT", NapFiles.Pokupki(company, period, data.Purchases)),
            ("PRODAGBI.TXT", NapFiles.Prodagbi(company, period, data.Sales)),
        };
        if (data.Vies.Count > 0) files.Add(("VIES.TXT", NapFiles.Vies(company, period, data.Vies)));

        var paths = new List<string>();
        foreach (var (name, bytes) in files)
        {
            var path = Path.Combine(folder, name);
            await File.WriteAllBytesAsync(path, bytes);
            paths.Add(path);
        }
        return paths;
    }

    /// <summary>
    /// Records the return as filed and locks the books up to the end of the period,
    /// so documents that are already in the filed ledgers can't change.
    /// </summary>
    public async Task<VatReturn> FileAsync(int companyId, VatPeriod period, decimal coefficient = 0)
    {
        if (await db.VatReturns.AnyAsync(r => r.CompanyId == companyId && r.Year == period.Year && r.Month == period.Month))
            throw new ValidationFailedException(new[] { $"Справката за {period} вече е подадена." });
        var previous = period.Previous;
        var hasEarlier = await db.VatReturns.AnyAsync(r => r.CompanyId == companyId);
        if (hasEarlier && !await db.VatReturns.AnyAsync(r => r.CompanyId == companyId && r.Year == previous.Year && r.Month == previous.Month))
            throw new ValidationFailedException(new[] { $"Първо подайте справката за {previous}." });
        if (await db.Documents.AnyAsync(d => d.CompanyId == companyId && d.Status == DocumentStatus.Draft &&
                                             d.TaxEventDate >= period.Start && d.TaxEventDate <= period.End))
            throw new ValidationFailedException(new[] { "В периода има неосчетоводени чернови. Осчетоводете или изтрийте ги." });

        var data = await PrepareAsync(companyId, period, coefficient);
        var f = data.Figures;
        var ret = new VatReturn
        {
            CompanyId = companyId, Year = period.Year, Month = period.Month, Coefficient = coefficient,
            SalesCount = f.SalesCount, PurchaseCount = f.PurchaseCount,
            VatCharged = f.F20, TaxCredit = f.F40, Payable = f.F50, Refundable = f.F60,
            CreditUsed = f.F70, ToPay = f.F71, FiledAt = DateTime.UtcNow,
        };
        db.VatReturns.Add(ret);

        var fy = await db.FiscalYears.FirstOrDefaultAsync(y => y.CompanyId == companyId && y.StartDate <= period.End && y.EndDate >= period.End);
        if (fy is not null && (fy.LockedUntil is null || fy.LockedUntil < period.End)) fy.LockedUntil = period.End;
        await db.SaveChangesAsync();
        return ret;
    }

    /// <summary>Reopens the last filed period, e.g. to file a corrected return.</summary>
    public async Task ReopenAsync(int companyId, VatPeriod period)
    {
        var ret = await db.VatReturns.SingleOrDefaultAsync(r => r.CompanyId == companyId && r.Year == period.Year && r.Month == period.Month)
                  ?? throw new ValidationFailedException(new[] { $"Няма подадена справка за {period}." });
        if (await db.VatReturns.AnyAsync(r => r.CompanyId == companyId && (r.Year * 12 + r.Month) > (period.Year * 12 + period.Month)))
            throw new ValidationFailedException(new[] { "Може да се отвори само последният подаден период." });
        db.VatReturns.Remove(ret);
        var fy = await db.FiscalYears.FirstOrDefaultAsync(y => y.CompanyId == companyId && y.StartDate <= period.End && y.EndDate >= period.End);
        if (fy is not null && fy.LockedUntil >= period.Start)
            fy.LockedUntil = period.Start.AddDays(-1) < fy.StartDate ? null : period.Start.AddDays(-1);
        await db.SaveChangesAsync();
    }

    public Task<List<VatReturn>> ReturnsAsync(int companyId) =>
        db.VatReturns.AsNoTracking().Where(r => r.CompanyId == companyId)
            .OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).ToListAsync();

    public static List<string> CheckCompany(Company company)
    {
        var errors = new List<string>();
        if (!company.IsVatRegistered || string.IsNullOrWhiteSpace(company.VatNumber))
            errors.Add("Фирмата не е регистрирана по ЗДДС.");
        if (string.IsNullOrWhiteSpace(company.VatSubmitterName) && string.IsNullOrWhiteSpace(company.Manager))
            errors.Add("Попълнете лицето, което подава справката (в данните на фирмата).");
        return errors;
    }
}
