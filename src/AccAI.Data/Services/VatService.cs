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
