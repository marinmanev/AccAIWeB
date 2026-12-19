using AccAI.Core.Archiving;
using AccAI.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

/// <summary>
/// Retention register per company. It never deletes anything: when a period ends the record moves to
/// PendingRetentionReview, a legal hold keeps it retained, and a review records that special periods were checked.
/// </summary>
public class RetentionService(AccAIDbContext db)
{
    public const string SpecialPeriodsReminder =
        "Преди унищожаване проверете специалните срокове: ДОПК (чл. 38 и давността по чл. 171 за данъчно-осигурителния контрол), " +
        "КСО (документи за осигурителен стаж и доход), както и производства, ревизии и проверки в ход.";

    public Task<List<RetentionRecord>> ListAsync(int companyId) =>
        db.Set<RetentionRecord>().AsNoTracking().Where(r => r.CompanyId == companyId)
            .OrderBy(r => r.PeriodYear).ThenBy(r => r.RetentionCategory).ToListAsync();

    /// <summary>
    /// Adds a record for every year that has payroll runs or journal entries and refreshes statuses for
    /// <paramref name="today"/>. Existing records keep their dates, holds and reviews.
    /// </summary>
    public async Task<List<RetentionRecord>> SyncAsync(int companyId, DateOnly today)
    {
        var payrollYears = await db.PayrollRuns.Where(r => r.CompanyId == companyId).Select(r => r.Year).Distinct().ToListAsync();
        var entryDates = await db.JournalEntries.Where(e => e.CompanyId == companyId).Select(e => e.Date).ToListAsync();
        var accountingYears = entryDates.Select(d => d.Year).Distinct();
        var wanted = payrollYears.Select(y => (RetentionCategory.Payroll, y))
            .Concat(accountingYears.Select(y => (RetentionCategory.RegistersAndStatements, y)));
        var existing = await db.Set<RetentionRecord>().Where(r => r.CompanyId == companyId).ToListAsync();
        foreach (var (category, year) in wanted)
        {
            if (existing.Any(r => r.RetentionCategory == category && r.PeriodYear == year)) continue;
            var (rule, years) = RetentionRules.For(category);
            var record = new RetentionRecord
            {
                CompanyId = companyId, RetentionCategory = category, PeriodYear = year,
                RetentionStartDate = RetentionRules.RetentionStartDate(year), RetentionYears = years,
                EarliestReviewDate = RetentionRules.EarliestReviewDate(year, years),
                LegalBasis = rule.Article, Status = RetentionStatus.Retained,
            };
            db.Add(record);
            existing.Add(record);
        }
        foreach (var r in existing) Refresh(r, today);
        await db.SaveChangesAsync();
        return existing.OrderBy(r => r.PeriodYear).ThenBy(r => r.RetentionCategory).ToList();
    }

    /// <summary>Moves an expired record without a hold to review; a held or extended record stays retained.</summary>
    public static void Refresh(RetentionRecord r, DateOnly today)
    {
        if (r.Status == RetentionStatus.ReleasedAfterReview) return;
        var due = r.LegalHoldUntil is { } until && until > r.EarliestReviewDate ? until : r.EarliestReviewDate;
        r.Status = !r.LegalHold && today >= due ? RetentionStatus.PendingRetentionReview : RetentionStatus.Retained;
    }

    /// <summary>Places or extends a legal hold (inspection, tax audit, court case or another legal ground).</summary>
    public async Task<RetentionRecord> SetLegalHoldAsync(int companyId, int id, string reason, DateOnly? until, DateOnly today)
    {
        var r = await db.Set<RetentionRecord>().SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId)
                ?? throw new ValidationFailedException(["Записът не е намерен."]);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ValidationFailedException(["Посочете основанието за задържането (проверка, ревизия, съдебно производство, друго законово основание)."]);
        if (until is { } u && u <= today)
            throw new ValidationFailedException(["Датата на удължаване трябва да е в бъдещето."]);
        r.LegalHold = true;
        r.LegalHoldReason = reason.Trim();
        r.LegalHoldUntil = until;
        if (r.Status == RetentionStatus.ReleasedAfterReview) r.Status = RetentionStatus.Retained;
        Refresh(r, today);
        await db.SaveChangesAsync();
        return r;
    }

    /// <summary>Lifts the hold. With an extension date the record stays retained until that date.</summary>
    public async Task<RetentionRecord> ReleaseLegalHoldAsync(int companyId, int id, DateOnly today)
    {
        var r = await db.Set<RetentionRecord>().SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId)
                ?? throw new ValidationFailedException(["Записът не е намерен."]);
        r.LegalHold = false;
        Refresh(r, today);
        await db.SaveChangesAsync();
        return r;
    }

    /// <summary>
    /// Completes the review of an expired record. Requires confirmation that special periods were checked.
    /// The result only marks the record: AccAI deletes nothing.
    /// </summary>
    public async Task<RetentionRecord> CompleteReviewAsync(int companyId, int id, bool specialPeriodsChecked, string note, DateOnly today)
    {
        var r = await db.Set<RetentionRecord>().SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId)
                ?? throw new ValidationFailedException(["Записът не е намерен."]);
        Refresh(r, today);
        if (r.Status != RetentionStatus.PendingRetentionReview)
            throw new ValidationFailedException([r.LegalHold
                ? "Записът е под законово задържане и не може да бъде освободен."
                : $"Срокът за съхранение не е изтекъл: преглед е възможен от {r.EarliestReviewDate:dd.MM.yyyy} г."]);
        if (!specialPeriodsChecked)
            throw new ValidationFailedException(["Потвърдете, че са проверени специалните срокове. " + SpecialPeriodsReminder]);
        if (string.IsNullOrWhiteSpace(note))
            throw new ValidationFailedException(["Опишете резултата от прегледа."]);
        r.SpecialPeriodsChecked = true;
        r.ReviewNote = note.Trim();
        r.ReviewedBy = db.CurrentUserName;
        r.ReviewedAtUtc = DateTime.UtcNow;
        r.Status = RetentionStatus.ReleasedAfterReview;
        await db.SaveChangesAsync();
        return r;
    }

    /// <summary>Active legal holds of a company; a company under hold is not deleted from the server.</summary>
    public Task<bool> HasLegalHoldAsync(int companyId) =>
        db.Set<RetentionRecord>().AnyAsync(r => r.CompanyId == companyId && r.LegalHold);
}
