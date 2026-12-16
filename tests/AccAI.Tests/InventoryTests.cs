using AccAI.Core.Entities;
using AccAI.Data.Services;

namespace AccAI.Tests;

public class InventoryTests
{
    private static readonly DateOnly Day = new(2026, 4, 1);

    [Fact]
    public async Task PurchaseAddsStockAndSaleTakesItOutAtAverageCost()
    {
        await using var t = await TestDb.CreateAsync();
        var inv = new InventoryService(t.Db);
        var item = await inv.SaveItemAsync(new Item { CompanyId = t.Company.Id, Code = "A1", Name = "Тонер", Kind = ItemKind.Goods });
        var contact = await t.AddContactAsync();

        await PostAsync(t, Purchase(t, contact, item, await t.Acc("304"), qty: 10, price: 10m, number: "1"));
        await PostAsync(t, Purchase(t, contact, item, await t.Acc("304"), qty: 10, price: 13m, number: "2"));
        var wh = await inv.DefaultWarehouseAsync(t.Company.Id);
        var (q, v) = await inv.BalanceAsync(item.Id, wh.Id);
        Assert.Equal(20, q);
        Assert.Equal(230m, v);

        var sale = await PostAsync(t, Sale(t, contact, item, await t.Acc("702"), qty: 5, price: 20m));
        (q, v) = await inv.BalanceAsync(item.Id, wh.Id);
        Assert.Equal(15, q);
        Assert.Equal(172.50m, v); // 230 - 5 * 11.50

        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new(2026, 1, 1), new(2026, 12, 31));
        Assert.Equal(172.50m, tb.Single(r => r.Code == "304").ClosingDebit);
        // 702: 100 revenue credited, 57.50 cost debited
        Assert.Equal(42.50m, tb.Single(r => r.Code == "702").ClosingCredit);

        await t.Documents.CancelAsync(sale.Id, Day, "тест");
        (q, v) = await inv.BalanceAsync(item.Id, wh.Id);
        Assert.Equal(20, q);
        Assert.Equal(230m, v);
    }

    [Fact]
    public async Task SaleBeyondStockIsRefusedAndLastUnitClearsValue()
    {
        await using var t = await TestDb.CreateAsync();
        var inv = new InventoryService(t.Db);
        var item = await inv.SaveItemAsync(new Item { CompanyId = t.Company.Id, Code = "B", Name = "Кабел", Kind = ItemKind.Goods });
        var contact = await t.AddContactAsync();
        await PostAsync(t, Purchase(t, contact, item, await t.Acc("304"), qty: 3, price: 3.33m, number: "1"));

        var tooMany = await t.Documents.SaveDraftAsync(Sale(t, contact, item, await t.Acc("702"), qty: 4, price: 5m));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(tooMany.Id));
        Assert.Contains(ex.Errors, e => e.Contains("наличност"));

        await PostAsync(t, Sale(t, contact, item, await t.Acc("702"), qty: 1, price: 5m));
        await PostAsync(t, Sale(t, contact, item, await t.Acc("702"), qty: 2, price: 5m));
        var (q, v) = await inv.BalanceAsync(item.Id, (await inv.DefaultWarehouseAsync(t.Company.Id)).Id);
        Assert.Equal(0, q);
        Assert.Equal(0, v);
    }

    [Fact]
    public async Task PurchaseOfStockedItemMustUseInventoryAccount()
    {
        await using var t = await TestDb.CreateAsync();
        var inv = new InventoryService(t.Db);
        var item = await inv.SaveItemAsync(new Item { CompanyId = t.Company.Id, Code = "M", Name = "Хартия", Kind = ItemKind.Material });
        var contact = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(Purchase(t, contact, item, await t.Acc("602"), 1, 5m, "9"));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(doc.Id));
        Assert.Contains(ex.Errors, e => e.Contains("302"));
    }

    [Fact]
    public async Task IssueAndTransfer()
    {
        await using var t = await TestDb.CreateAsync();
        var inv = new InventoryService(t.Db);
        var item = await inv.SaveItemAsync(new Item { CompanyId = t.Company.Id, Code = "M", Name = "Хартия", Kind = ItemKind.Material });
        var contact = await t.AddContactAsync();
        await PostAsync(t, Purchase(t, contact, item, await t.Acc("302"), qty: 10, price: 2m, number: "1"));
        var main = await inv.DefaultWarehouseAsync(t.Company.Id);
        var second = new Warehouse { CompanyId = t.Company.Id, Name = "Офис" };
        t.Db.Warehouses.Add(second);
        await t.Db.SaveChangesAsync();

        await inv.TransferAsync(t.Company.Id, main.Id, second.Id, item.Id, 4, Day);
        await inv.IssueAsync(t.Company.Id, second.Id, item.Id, 1, Day, (await t.Acc("601")).Id, t.Ledger, "офис");

        Assert.Equal((6m, 12m), await inv.BalanceAsync(item.Id, main.Id));
        Assert.Equal((3m, 6m), await inv.BalanceAsync(item.Id, second.Id));
        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new(2026, 1, 1), new(2026, 12, 31));
        Assert.Equal(18m, tb.Single(r => r.Code == "302").ClosingDebit);
        Assert.Equal(2m, tb.Single(r => r.Code == "601").ClosingDebit);
        Assert.Equal(2, (await inv.BalancesAsync(t.Company.Id, Day)).Count);
    }

    private static async Task<Document> PostAsync(TestDb t, Document doc)
    {
        await t.Documents.SaveDraftAsync(doc);
        await t.Documents.PostAsync(doc.Id);
        return doc;
    }

    private static Document Purchase(TestDb t, Contact c, Item item, Account account, decimal qty, decimal price, string number) => new()
    {
        CompanyId = t.Company.Id, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = number,
        IssueDate = Day, TaxEventDate = Day, ContactId = c.Id,
        Lines = { new DocumentLine { ItemId = item.Id, Description = item.Name, Quantity = qty, UnitPrice = price, VatRate = 20, AccountId = account.Id } },
    };

    private static Document Sale(TestDb t, Contact c, Item item, Account account, decimal qty, decimal price) => new()
    {
        CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice,
        IssueDate = Day, TaxEventDate = Day, ContactId = c.Id,
        Lines = { new DocumentLine { ItemId = item.Id, Description = item.Name, Quantity = qty, UnitPrice = price, VatRate = 20, AccountId = account.Id } },
    };
}
