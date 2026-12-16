using AccAI.Core.Entities;
using AccAI.Data.Services;
using AccAI.Printing;
using ClosedXML.Excel;

namespace AccAI.Tests;

public class ReportTests
{
    [Fact]
    public async Task AgingBucketsByDueDateAndBalancesByContact()
    {
        await using var t = await TestDb.CreateAsync();
        var c = await t.AddContactAsync();
        foreach (var (issue, due) in new[] { (new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 15)), (new DateOnly(2026, 3, 20), new DateOnly(2026, 4, 5)) })
        {
            var d = await t.Documents.SaveDraftAsync(new Document
            {
                CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice,
                IssueDate = issue, TaxEventDate = issue, DueDate = due, ContactId = c.Id,
                Lines = { new DocumentLine { Description = "x", UnitPrice = 100m, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
            });
            await t.Documents.PostAsync(d.Id);
        }

        var reports = new ReportService(t.Db);
        var aging = await reports.AgingAsync(t.Company.Id, PaymentDirection.Receipt, new DateOnly(2026, 4, 1));
        Assert.Equal(120m, aging[0].Days61To90); // 76 days overdue
        Assert.Equal(76, aging[0].DaysOverdue);
        Assert.Equal(120m, aging[1].NotDue);

        var balances = await reports.ContactBalancesAsync(t.Company.Id, "411", new DateOnly(2026, 12, 31));
        Assert.Equal(240m, balances.Single().Balance);

        var register = await reports.DocumentRegisterAsync(t.Company.Id, DocumentDirection.Sale, new(2026, 1, 1), new(2026, 12, 31));
        Assert.Equal(2, register.Count);
        Assert.Equal(40m, register.Sum(r => r.Vat));
        Assert.Equal(6, (await reports.GeneralJournalAsync(t.Company.Id, new(2026, 1, 1), new(2026, 12, 31))).Count);
    }

    [Fact]
    public void ExcelExportWritesHeaderRowsAndTotals()
    {
        var rows = new[] { new ContactBalanceRow("А", "1", 10m, 0, 10m), new ContactBalanceRow("Б", null, 5.5m, 0, 5.5m) };
        var bytes = ExcelExport.Write("Салда", rows, new[] { new ExcelExport.Column("Контрагент", "Contact"), new ExcelExport.Column("Салдо", "Balance") });
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet(1);
        Assert.Equal("Контрагент", ws.Cell(3, 1).GetString());
        Assert.Equal(10m, ws.Cell(4, 2).GetValue<decimal>());
        Assert.Equal("Общо", ws.Cell(6, 1).GetString());
        Assert.Equal("SUM(B4:B5)", ws.Cell(6, 2).FormulaA1);
    }
}
