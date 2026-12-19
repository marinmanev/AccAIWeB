using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using AccAI.Core.Validation;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class CompanyService(AccAIDbContext db)
{
    public Task<List<Company>> ListAsync(bool includeArchived = false) =>
        db.Companies.Where(c => includeArchived || !c.IsArchived).OrderBy(c => c.Name).ToListAsync();

    /// <summary>Creates a company with the starter chart of accounts and an open fiscal year.</summary>
    public async Task<Company> CreateAsync(Company company, int firstYear)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(company.Name)) errors.Add("Въведете име на фирмата.");
        if (!BulgarianIds.IsValidEik(company.Eik)) errors.Add("Невалиден ЕИК.");
        if (company.IsVatRegistered && !BulgarianIds.IsValidBulgarianVatNumber(company.VatNumber))
            errors.Add("Невалиден ДДС номер.");
        if (await db.Companies.AnyAsync(c => c.Eik == company.Eik)) errors.Add("Фирма с този ЕИК вече съществува.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (!company.IsVatRegistered) company.VatNumber = null;
        await using var tx = await db.Database.BeginTransactionAsync();
        db.Companies.Add(company);
        await db.SaveChangesAsync();

        db.Accounts.AddRange(ChartOfAccountsTemplate.CreateFor(company.Id));
        await db.SaveChangesAsync();
        await LinkParentsAsync(company.Id);

        await OpenFiscalYearAsync(company.Id, firstYear);
        await new InventoryService(db).DefaultWarehouseAsync(company.Id);
        await tx.CommitAsync();
        return company;
    }

    /// <summary>Updates the company's details. The ЕИК can't change once books exist.</summary>
    public async Task<Company> UpdateAsync(Company changes)
    {
        var company = await db.Companies.SingleAsync(c => c.Id == changes.Id);
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(changes.Name)) errors.Add("Въведете име на фирмата.");
        if (changes.IsVatRegistered && !BulgarianIds.IsValidBulgarianVatNumber(changes.VatNumber))
            errors.Add("Невалиден ДДС номер.");
        if (!string.IsNullOrWhiteSpace(changes.VatSubmitterEgn) && !BulgarianIds.IsValidEgn(changes.VatSubmitterEgn))
            errors.Add("Невалидно ЕГН на лицето, подаващо справката.");
        if (!string.IsNullOrWhiteSpace(changes.PostCode) && !(changes.PostCode.Trim().Length == 4 && changes.PostCode.Trim().All(char.IsDigit)))
            errors.Add("Пощенският код е 4 цифри.");
        if (!string.IsNullOrWhiteSpace(changes.Iban) && !BulgarianIds.IsValidIban(changes.Iban)) errors.Add("Невалиден IBAN.");
        if (changes.AccidentRate is < 0.4m or > 1.1m) errors.Add("Вноската за ТЗПБ е между 0,4% и 1,1%.");
        if (changes.SaftOwnershipCode is { } code && code is < 1 or > 5) errors.Add("Кодът за принадлежност към група в SAF-T е от 1 до 5.");
        if (!string.IsNullOrWhiteSpace(changes.SaftUltimateOwnerCountry) &&
            !(changes.SaftUltimateOwnerCountry.Trim().Length == 2 && changes.SaftUltimateOwnerCountry.Trim().All(char.IsAsciiLetterUpper)))
            errors.Add("Държавата на крайното предприятие майка е двубуквен код по ISO (напр. BG, DE).");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        company.Name = changes.Name.Trim();
        company.AccidentRate = changes.AccidentRate;
        company.Iban = changes.Iban;
        company.ActivityCode = changes.ActivityCode.Trim();
        company.MainActivityNumber = changes.MainActivityNumber.Trim();
        company.IsVatRegistered = changes.IsVatRegistered;
        company.VatNumber = changes.IsVatRegistered ? changes.VatNumber : null;
        company.City = changes.City;
        company.PostCode = changes.PostCode.Trim();
        company.Address = changes.Address;
        company.Manager = changes.Manager;
        company.VatSubmitterEgn = changes.VatSubmitterEgn.Trim();
        company.VatSubmitterName = changes.VatSubmitterName.Trim();
        company.VatSubmitterIsManager = changes.VatSubmitterIsManager;
        static string? T(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        company.SaftOwnershipCode = changes.SaftOwnershipCode;
        company.SaftUltimateOwnerNameBg = T(changes.SaftUltimateOwnerNameBg);
        company.SaftUltimateOwnerUic = T(changes.SaftUltimateOwnerUic);
        company.SaftUltimateOwnerNameForeignCyrillic = T(changes.SaftUltimateOwnerNameForeignCyrillic);
        company.SaftUltimateOwnerNameForeignLatin = T(changes.SaftUltimateOwnerNameForeignLatin);
        company.SaftUltimateOwnerCountry = T(changes.SaftUltimateOwnerCountry)?.ToUpperInvariant();
        await db.SaveChangesAsync();
        return company;
    }

    public async Task<FiscalYear> OpenFiscalYearAsync(int companyId, int year)
    {
        if (await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year == year))
            throw new ValidationFailedException(new[] { $"Финансовата {year} година вече е открита." });

        var fy = new FiscalYear
        {
            CompanyId = companyId,
            Year = year,
            StartDate = new DateOnly(year, 1, 1),
            EndDate = new DateOnly(year, 12, 31),
        };
        db.FiscalYears.Add(fy);
        await db.SaveChangesAsync();
        return fy;
    }

    /// <summary>Locks all postings up to a date, e.g. after a VAT return is filed.</summary>
    public async Task LockPeriodAsync(int fiscalYearId, DateOnly until)
    {
        var fy = await db.FiscalYears.SingleAsync(f => f.Id == fiscalYearId);
        fy.LockedUntil = until;
        await db.SaveChangesAsync();
    }

    public Task<FiscalYear?> FiscalYearForAsync(int companyId, DateOnly date) =>
        db.FiscalYears.FirstOrDefaultAsync(f => f.CompanyId == companyId && f.StartDate <= date && f.EndDate >= date);

    private async Task LinkParentsAsync(int companyId)
    {
        var accounts = await db.Accounts.Where(a => a.CompanyId == companyId).ToDictionaryAsync(a => a.Code);
        foreach (var item in ChartOfAccountsTemplate.Items.Where(i => i.ParentCode != null))
            accounts[item.Code].ParentId = accounts[item.ParentCode!].Id;
        await db.SaveChangesAsync();
    }
}
