using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using AccAI.Core.Validation;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class CompanyService(AccAIDbContext db)
{
    public Task<List<Company>> ListAsync(bool includeArchived = false) =>
        db.Companies.Where(c => includeArchived || !c.IsArchived).OrderBy(c => c.Name).ToListAsync();

    /// <summary>Creates a company with the starter chart of accounts and an open fiscal year.</summary>
    /// <param name="asOf">The date the КИД and the main activity row are checked for (today by default).</param>
    public async Task<Company> CreateAsync(Company company, int firstYear, DateOnly? asOf = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(company.Name)) errors.Add("Въведете име на фирмата.");
        if (!BulgarianIds.IsValidEik(company.Eik)) errors.Add("Невалиден ЕИК.");
        if (company.IsVatRegistered && !BulgarianIds.IsValidBulgarianVatNumber(company.VatNumber))
            errors.Add("Невалиден ДДС номер.");
        if (await db.Companies.AnyAsync(c => c.Eik == company.Eik)) errors.Add("Фирма с този ЕИК вече съществува.");
        company.ActivityCode = NormalizeActivity(company.ActivityCode);
        var mainRow = (company.MainActivityNumber ?? "").Trim();
        if (company.ActivityCode.Length > 0) errors.AddRange(ActivityErrors(company.ActivityCode, ref mainRow, asOf ?? DateOnly.FromDateTime(DateTime.Today)));
        company.MainActivityNumber = mainRow;
        if (company.AccidentRateIsManual)
            errors.Add("Ръчна ставка за ТЗПБ се въвежда след създаване на фирмата, с основание и обяснение.");
        errors.AddRange(RegimeErrors(company));
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (company.MinimumIncomeRegime != MinimumIncomeRegime.Standard)
        {
            company.MinimumIncomeRegimeSetBy = db.CurrentUserName;
            company.MinimumIncomeRegimeSetAt = DateTime.UtcNow;
        }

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

    /// <summary>
    /// Updates the company's details. The ЕИК can't change once books exist. A changed КИД must be a class of КИД-2025
    /// in force on <paramref name="asOf"/> (today by default); the main activity row number must be a row of the
    /// appendix to the State Social Security Budget Act for that КИД; a manual ТЗПБ rate needs a reason and a legal
    /// basis and is written to the audit log.
    /// </summary>
    public async Task<Company> UpdateAsync(Company changes, DateOnly? asOf = null)
    {
        var date = asOf ?? DateOnly.FromDateTime(DateTime.Today);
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
        var activity = NormalizeActivity(changes.ActivityCode);
        var mainRow = (changes.MainActivityNumber ?? "").Trim();
        var activityChanged = activity != company.ActivityCode || mainRow != company.MainActivityNumber.Trim();
        if (activityChanged && activity.Length > 0)
            errors.AddRange(ActivityErrors(activity, ref mainRow, date));
        if (changes.AccidentRateIsManual)
        {
            if (string.IsNullOrWhiteSpace(changes.AccidentRateManualReason)) errors.Add("Ръчна ставка за ТЗПБ: посочете защо не се прилага ставката от закона.");
            if (string.IsNullOrWhiteSpace(changes.AccidentRateManualBasis)) errors.Add("Ръчна ставка за ТЗПБ: посочете нормативното основание (закон, член, приложение, ред).");
            // Only the table of the date's own period; a table of another period is never used to check a rate.
            var table = NomenclatureCatalog.AccidentRateTableFor(date);
            if (table is null) errors.Add($"Няма обнародвана и импортирана таблица на вноските за ТЗПБ за {date:dd.MM.yyyy} г.; ръчна ставка не може да се провери.");
            else if (PayrollNormative.CheckActivity(activity, date) is { Item: { } act })
            {
                var official = table.Resolve(act.Code);
                if (!official.Success) errors.Add(official.Error!);
                else if (official.Rate != changes.AccidentRate) errors.Add(PayrollNormative.AccidentRateMismatch(changes.AccidentRate, official, table));
            }
            else errors.Add("Ръчна ставка за ТЗПБ: първо въведете валиден КИД на основната дейност.");
        }
        errors.AddRange(RegimeErrors(changes));
        if (changes.SaftOwnershipCode is { } code && code is < 1 or > 5) errors.Add("Кодът за принадлежност към група в SAF-T е от 1 до 5.");
        if (!string.IsNullOrWhiteSpace(changes.SaftUltimateOwnerCountry) &&
            !(changes.SaftUltimateOwnerCountry.Trim().Length == 2 && changes.SaftUltimateOwnerCountry.Trim().All(char.IsAsciiLetterUpper)))
            errors.Add("Държавата на крайното предприятие майка е двубуквен код по ISO (напр. BG, DE).");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        static string? T(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        company.Name = changes.Name.Trim();
        var manualChanged = changes.AccidentRateIsManual != company.AccidentRateIsManual ||
                            (changes.AccidentRateIsManual && (changes.AccidentRate != company.AccidentRate ||
                             changes.AccidentRateManualReason?.Trim() != company.AccidentRateManualReason ||
                             changes.AccidentRateManualBasis?.Trim() != company.AccidentRateManualBasis));
        if (changes.AccidentRateIsManual)
        {
            company.AccidentRate = changes.AccidentRate;
            company.AccidentRateManualReason = changes.AccidentRateManualReason!.Trim();
            company.AccidentRateManualBasis = changes.AccidentRateManualBasis!.Trim();
            if (manualChanged) { company.AccidentRateManualBy = db.CurrentUserName; company.AccidentRateManualAt = DateTime.UtcNow; }
        }
        // Turning the exception off keeps the old rate and its basis in the record; the official table applies again.
        company.AccidentRateIsManual = changes.AccidentRateIsManual;
        var regimeChanged = changes.MinimumIncomeRegime != company.MinimumIncomeRegime ||
                            T(changes.MinimumIncomeRegimeEvidence) != company.MinimumIncomeRegimeEvidence ||
                            changes.MinimumIncomeRegimeFrom != company.MinimumIncomeRegimeFrom || changes.MinimumIncomeRegimeTo != company.MinimumIncomeRegimeTo;
        var previousActivity = (company.ActivityCode, company.MainActivityNumber);
        if (regimeChanged)
        {
            company.MinimumIncomeRegime = changes.MinimumIncomeRegime;
            company.MinimumIncomeRegimeEvidence = T(changes.MinimumIncomeRegimeEvidence);
            company.MinimumIncomeRegimeFrom = changes.MinimumIncomeRegimeFrom;
            company.MinimumIncomeRegimeTo = changes.MinimumIncomeRegimeTo;
            company.MinimumIncomeRegimeSetBy = db.CurrentUserName;
            company.MinimumIncomeRegimeSetAt = DateTime.UtcNow;
        }
        company.Iban = changes.Iban;
        company.ActivityCode = activity;
        company.MainActivityNumber = mainRow;
        company.IsVatRegistered = changes.IsVatRegistered;
        company.VatNumber = changes.IsVatRegistered ? changes.VatNumber : null;
        company.City = changes.City;
        company.PostCode = changes.PostCode.Trim();
        company.Address = changes.Address;
        company.Manager = changes.Manager;
        company.VatSubmitterEgn = changes.VatSubmitterEgn.Trim();
        company.VatSubmitterName = changes.VatSubmitterName.Trim();
        company.VatSubmitterIsManager = changes.VatSubmitterIsManager;
        company.SaftOwnershipCode = changes.SaftOwnershipCode;
        company.SaftUltimateOwnerNameBg = T(changes.SaftUltimateOwnerNameBg);
        company.SaftUltimateOwnerUic = T(changes.SaftUltimateOwnerUic);
        company.SaftUltimateOwnerNameForeignCyrillic = T(changes.SaftUltimateOwnerNameForeignCyrillic);
        company.SaftUltimateOwnerNameForeignLatin = T(changes.SaftUltimateOwnerNameForeignLatin);
        company.SaftUltimateOwnerCountry = T(changes.SaftUltimateOwnerCountry)?.ToUpperInvariant();
        if (manualChanged)
            db.AuditLog.Add(new AuditEntry
            {
                TimestampUtc = DateTime.UtcNow, UserName = db.CurrentUserName, OfficeId = company.OfficeId, CompanyId = company.Id,
                EntityType = nameof(Company), EntityId = company.Id.ToString(),
                Action = company.AccidentRateIsManual ? "ManualAccidentRateSet" : "ManualAccidentRateRemoved",
                Changes = System.Text.Json.JsonSerializer.Serialize(new
                {
                    company.AccidentRateIsManual, company.AccidentRate, company.AccidentRateManualReason, company.AccidentRateManualBasis, company.ActivityCode,
                }),
            });
        if (activityChanged)
            db.AuditLog.Add(Audit(company, "MainActivityChanged", new
            {
                From = new { ActivityCode = previousActivity.Item1, MainActivityNumber = previousActivity.Item2 },
                To = new { company.ActivityCode, company.MainActivityNumber }, CheckedFor = date,
            }));
        if (regimeChanged)
            db.AuditLog.Add(Audit(company, "MinimumIncomeRegimeChanged", new
            {
                company.MinimumIncomeRegime, company.MinimumIncomeRegimeEvidence, company.MinimumIncomeRegimeFrom, company.MinimumIncomeRegimeTo,
            }));
        await db.SaveChangesAsync();
        return company;
    }

    private AuditEntry Audit(Company company, string action, object changes) => new()
    {
        TimestampUtc = DateTime.UtcNow, UserName = db.CurrentUserName, OfficeId = company.OfficeId, CompanyId = company.Id,
        EntityType = nameof(Company), EntityId = company.Id.ToString(), Action = action,
        Changes = System.Text.Json.JsonSerializer.Serialize(changes),
    };

    /// <summary>
    /// A special МОД status (notes 2 and 4 to Appendices 1/1A of ЗБДОО) needs the document that proves it and the date it
    /// applies from. It is never set from the name or the activity.
    /// </summary>
    public static List<string> RegimeErrors(Company c)
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(c.MinimumIncomeRegime)) { errors.Add("Невалиден статус за минималния осигурителен доход."); return errors; }
        if (c.MinimumIncomeRegime == MinimumIncomeRegime.Standard) return errors;
        if (string.IsNullOrWhiteSpace(c.MinimumIncomeRegimeEvidence))
            errors.Add(c.MinimumIncomeRegime == MinimumIncomeRegime.SpecializedDisabilityEnterprise
                ? "Статус „специализирано предприятие/кооперация на хора с увреждания“: посочете вписването в регистъра по Закона за хората с увреждания."
                : "Статус „бюджетно предприятие“: посочете акта, от който следва, че фирмата е бюджетно предприятие по § 1, т. 1 ДР на Закона за счетоводството.");
        if (c.MinimumIncomeRegimeFrom is null) errors.Add("Посочете от коя дата важи статусът за минималния осигурителен доход.");
        else if (c.MinimumIncomeRegimeTo is { } to && to < c.MinimumIncomeRegimeFrom) errors.Add("Крайната дата на статуса е преди началната.");
        return errors;
    }

    /// <summary>"62.01", "6201" or "62 01" → "6201"; anything else is returned trimmed so that validation can reject it.</summary>
    public static string NormalizeActivity(string? code)
    {
        var t = (code ?? "").Trim();
        var digits = new string(t.Where(char.IsDigit).ToArray());
        return digits.Length == 4 && t.All(c => char.IsDigit(c) || c is '.' or ' ') ? digits : t;
    }

    /// <summary>
    /// Checks the КИД class against КИД-2025 and the main activity row number against the appendix of the State
    /// Social Security Budget Act for the date (never an appendix of another period). When exactly one row
    /// covers the КИД and none was given, that row is filled in.
    /// </summary>
    public static List<string> ActivityErrors(string activity, ref string mainRow, DateOnly date)
    {
        var errors = new List<string>();
        var (item, error) = PayrollNormative.CheckActivity(activity, date);
        if (error is not null) { errors.Add(error); return errors; }
        // The appendix of the date's own period only. Without it the row cannot be checked; a row typed for such a date
        // is refused (payroll for the period is refused anyway until the act is published and imported).
        var table = NomenclatureCatalog.MinimumIncomeTableFor(date);
        if (table is null)
        {
            if (mainRow.Length > 0)
                errors.Add($"Няма обнародвана и импортирана таблица на минималните осигурителни доходи за {date:dd.MM.yyyy} г.; поредният номер на основната дейност не може да се провери.");
            return errors;
        }
        int? declared = int.TryParse(mainRow, out var n) ? n : null;
        var rows = table.RowsForActivity(item!.Code, declared);
        if (mainRow.Length == 0)
        {
            var options = table.RowsForActivity(item.Code);
            if (options.Count == 1) mainRow = options[0].Row.ToString();
            else if (options.Count > 1)
                errors.Add($"Изберете поредния номер на основната икономическа дейност за КИД {item.Code} по {table.Info.Appendix}: " +
                           string.Join("; ", options.Select(r => $"{r.Row} – {r.Name}")) + ".");
            else errors.Add($"КИД {item.Code} няма ред в {table.Info.Appendix} ({table.Info.Law}).");
        }
        else if (declared is null || !mainRow.All(char.IsDigit))
            errors.Add("Поредният номер на основната икономическа дейност е номер на ред от приложението към ЗБДОО (цяло число).");
        else if (rows.All(r => r.Row != declared))
            errors.Add($"Ред {declared} от {table.Info.Appendix} не обхваща КИД {item.Code}. Възможни редове: " +
                       string.Join("; ", table.RowsForActivity(item.Code).Select(r => $"{r.Row} – {r.Name}")) + ".");
        return errors;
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
