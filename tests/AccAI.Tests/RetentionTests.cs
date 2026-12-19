using AccAI.Core.Archiving;
using AccAI.Core.Entities;
using AccAI.Data.Backup;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>ЗСч чл. 12: periods start on 1 January of the following reporting period; nothing is deleted automatically.</summary>
public class RetentionTests
{
    private static readonly DateOnly Today = new(2026, 12, 19);

    private static async Task<TestDb> CompanyWithDataAsync()
    {
        var t = await TestDb.CreateAsync();
        t.Db.Add(new PayrollRun { CompanyId = t.Company.Id, Year = 2026, Month = 1 });
        await t.Db.SaveChangesAsync();
        await t.Ledger.PostAsync(new JournalEntry
        {
            CompanyId = t.Company.Id, Date = new DateOnly(2026, 4, 1), Description = "Начално салдо",
            Lines =
            [
                new JournalLine { AccountId = (await t.Acc("503")).Id, Debit = 100m },
                new JournalLine { AccountId = (await t.Acc("101")).Id, Credit = 100m },
            ],
        });
        return t;
    }

    [Fact]
    public void Periods_start_on_1_January_of_the_following_year()
    {
        Assert.Equal(new DateOnly(2027, 1, 1), RetentionRules.RetentionStartDate(2026));
        Assert.Equal(new DateOnly(2077, 1, 1), RetentionRules.EarliestReviewDate(2026, RetentionRules.PayrollYears));
        Assert.Equal(new DateOnly(2037, 1, 1), RetentionRules.EarliestReviewDate(2026, RetentionRules.RegistersYears));
        Assert.Equal(new DateOnly(2076, 12, 31), RetentionRules.KeepUntil(2026, 50));
        Assert.Equal("ЗСч, чл. 12, ал. 1, т. 1", RetentionRules.For(RetentionCategory.Payroll).Rule.Article);
        Assert.Equal("ЗСч, чл. 12, ал. 1, т. 2", RetentionRules.For(RetentionCategory.RegistersAndStatements).Rule.Article);
    }

    [Fact]
    public async Task Register_is_built_from_the_data_once()
    {
        await using var t = await CompanyWithDataAsync();
        var svc = new RetentionService(t.Db);
        var records = await svc.SyncAsync(t.Company.Id, Today);
        Assert.Equal(2, records.Count);
        var payroll = records.Single(r => r.RetentionCategory == RetentionCategory.Payroll);
        Assert.Equal((2026, new DateOnly(2027, 1, 1), 50, new DateOnly(2077, 1, 1)),
            (payroll.PeriodYear, payroll.RetentionStartDate, payroll.RetentionYears, payroll.EarliestReviewDate));
        Assert.Equal(RetentionStatus.Retained, payroll.Status);
        Assert.False(payroll.LegalHold);
        Assert.Equal(2, (await svc.SyncAsync(t.Company.Id, Today)).Count);
        Assert.Equal(2, await t.NewContext().RetentionRecords.CountAsync());
    }

    private static async Task<RetentionRecord> ExpiredAsync(TestDb t)
    {
        var r = new RetentionRecord
        {
            CompanyId = t.Company.Id, RetentionCategory = RetentionCategory.RegistersAndStatements, PeriodYear = 2010,
            RetentionStartDate = RetentionRules.RetentionStartDate(2010), RetentionYears = 10,
            EarliestReviewDate = RetentionRules.EarliestReviewDate(2010, 10), LegalBasis = "ЗСч, чл. 12, ал. 1, т. 2",
        };
        t.Db.Add(r);
        await t.Db.SaveChangesAsync();
        return r;
    }

    [Fact]
    public async Task An_expired_period_goes_to_review_and_nothing_is_deleted()
    {
        await using var t = await CompanyWithDataAsync();
        var expired = await ExpiredAsync(t);
        var entries = await t.Db.JournalEntries.CountAsync();
        var records = await new RetentionService(t.Db).SyncAsync(t.Company.Id, Today);
        Assert.Equal(RetentionStatus.PendingRetentionReview, records.Single(r => r.Id == expired.Id).Status);
        // The day before the review date it is still retained.
        var r = new RetentionRecord { EarliestReviewDate = new DateOnly(2021, 1, 1) };
        RetentionService.Refresh(r, new DateOnly(2020, 12, 31));
        Assert.Equal(RetentionStatus.Retained, r.Status);
        Assert.Equal(entries, await t.Db.JournalEntries.CountAsync());
        Assert.True(await t.Db.Companies.AnyAsync(c => c.Id == t.Company.Id));
    }

    [Fact]
    public async Task A_legal_hold_keeps_the_record_and_can_extend_the_period()
    {
        await using var t = await CompanyWithDataAsync();
        var expired = await ExpiredAsync(t);
        var svc = new RetentionService(t.Db);
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SetLegalHoldAsync(t.Company.Id, expired.Id, " ", null, Today));
        var held = await svc.SetLegalHoldAsync(t.Company.Id, expired.Id, "Ревизия по ДОПК, заповед № Р-1", new DateOnly(2028, 6, 30), Today);
        Assert.Equal(RetentionStatus.Retained, held.Status);
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CompleteReviewAsync(t.Company.Id, expired.Id, true, "OK", Today));
        // Released, but the extension date still keeps it retained until then.
        var released = await svc.ReleaseLegalHoldAsync(t.Company.Id, expired.Id, Today);
        Assert.Equal(RetentionStatus.Retained, released.Status);
        RetentionService.Refresh(released, new DateOnly(2028, 6, 30));
        Assert.Equal(RetentionStatus.PendingRetentionReview, released.Status);
    }

    [Fact]
    public async Task Review_requires_the_special_periods_check_and_only_marks_the_record()
    {
        await using var t = await CompanyWithDataAsync();
        var expired = await ExpiredAsync(t);
        var svc = new RetentionService(t.Db);
        var records = await svc.SyncAsync(t.Company.Id, Today);
        var current = records.Single(r => r.RetentionCategory == RetentionCategory.Payroll);
        var early = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CompleteReviewAsync(t.Company.Id, current.Id, true, "OK", Today));
        Assert.Contains("01.01.2077", early.Errors[0]);
        var noCheck = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CompleteReviewAsync(t.Company.Id, expired.Id, false, "OK", Today));
        Assert.Contains("ДОПК", noCheck.Errors[0]);
        var done = await svc.CompleteReviewAsync(t.Company.Id, expired.Id, true, "Няма производства; ДОПК и КСО проверени", Today);
        Assert.Equal(RetentionStatus.ReleasedAfterReview, done.Status);
        Assert.True(done.SpecialPeriodsChecked);
        Assert.NotNull(done.ReviewedAtUtc);
        Assert.True(await t.Db.RetentionRecords.AnyAsync(r => r.Id == expired.Id));
    }

    [Fact]
    public async Task A_company_under_legal_hold_is_not_deleted_even_with_a_verified_archive()
    {
        await using var t = await CompanyWithDataAsync();
        var svc = new RetentionService(t.Db);
        var records = await svc.SyncAsync(t.Company.Id, Today);
        await svc.SetLegalHoldAsync(t.Company.Id, records[0].Id, "Съдебно производство № 1/2026", null, Today);
        var (file, _) = await CompanyTransfer.ExportVerifiedAsync(t.NewContext(), t.Company.Id);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.DeleteVerifiedAsync(t.NewContext(), t.Company.Id, file));
        Assert.Contains("задържане", ex.Errors[0]);
        Assert.True(await t.NewContext().Companies.AnyAsync(c => c.Id == t.Company.Id));
        // The register travels with the company file.
        var report = await CompanyTransfer.InspectAsync(file);
        Assert.Equal(2, report.Tables.Single(x => x.Table == "RetentionRecords").Rows);
    }
}
