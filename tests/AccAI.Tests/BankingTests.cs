using System.Text;
using AccAI.Core.Banking;
using AccAI.Core.Entities;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

public class BankingTests
{
    private static readonly DateOnly Day = new(2026, 3, 10);

    private const string Camt = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <Stmt>
              <Id>STMT-1</Id>
              <FrToDt><FrDtTm>2026-03-01T00:00:00</FrDtTm><ToDtTm>2026-03-31T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>BG80BNBG96611020345678</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Ntry>
                <Amt Ccy="EUR">120.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-03-12</Dt></BookgDt>
                <NtryDtls><TxDtls>
                  <Refs><AcctSvcrRef>TX-001</AcctSvcrRef></Refs>
                  <RltdPties><Dbtr><Nm>КЛИЕНТ АД</Nm></Dbtr><DbtrAcct><Id><IBAN>BG18RZBB91550123456789</IBAN></Id></DbtrAcct></RltdPties>
                  <RmtInf><Ustrd>Плащане по фактура 0000000001</Ustrd></RmtInf>
                </TxDtls></NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">35.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-03-13</Dt></BookgDt>
                <NtryDtls><TxDtls>
                  <Refs><AcctSvcrRef>TX-002</AcctSvcrRef></Refs>
                  <RltdPties><Cdtr><Nm>Непознат ЕООД</Nm></Cdtr></RltdPties>
                  <RmtInf><Ustrd>такса</Ustrd></RmtInf>
                </TxDtls></NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">10.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Sts>PDNG</Sts>
                <BookgDt><Dt>2026-03-14</Dt></BookgDt>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;

    private static BankStatement Statement() => Camt053Parser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Camt.Trim())));

    [Fact]
    public void ParsesCamt053AndSkipsPendingEntries()
    {
        var s = Statement();
        Assert.Equal("BG80BNBG96611020345678", s.AccountIban);
        Assert.Equal(2, s.Transactions.Count);
        var inflow = s.Transactions[0];
        Assert.Equal(120m, inflow.Amount);
        Assert.Equal("КЛИЕНТ АД", inflow.CounterpartyName);
        Assert.Equal("BG18RZBB91550123456789", inflow.CounterpartyIban);
        Assert.Equal("Плащане по фактура 0000000001", inflow.Reference);
        Assert.Equal(-35.50m, s.Transactions[1].Amount);
        Assert.Equal("Непознат ЕООД", s.Transactions[1].CounterpartyName);
    }

    [Fact]
    public void MatcherPrefersInvoiceNumberAndSplitsAcrossInvoices()
    {
        var items = new List<OpenItem>
        {
            new(1, "0000000007", Day, 5, "Клиент АД", null, "831641791", 100m, 0),
            new(2, "0000000008", Day.AddDays(1), 5, "Клиент АД", null, "831641791", 50m, 0),
            new(3, "0000000009", Day, 6, "Друг ООД", null, null, 100m, 0),
        };
        var tx = new BankTransaction("x", Day, 150m, "EUR", "KLIENT", null, "ф-ри 0000000007 и 0000000008, ЕИК 831641791");
        var s = PaymentMatcher.Suggest(tx, items);
        Assert.Equal(new[] { 1, 2 }, s.Select(m => m.Item.DocumentId).OrderBy(i => i));
        Assert.Equal(150m, s.Sum(m => m.Amount));
        Assert.All(s, m => Assert.True(m.Score >= PaymentMatcher.AutoAcceptScore));
    }

    [Fact]
    public void MatcherIgnoresAmountOnlyHitsFromOtherParties()
    {
        var items = new List<OpenItem> { new(1, "0000000007", Day, 5, "Клиент АД", null, null, 100m, 0) };
        var tx = new BankTransaction("x", Day, 100m, "EUR", "Съвсем друг", null, "наем");
        Assert.Empty(PaymentMatcher.Suggest(tx, items));
    }

    [Fact]
    public async Task ReceiptPostsToBankAndSettlesInvoice()
    {
        await using var t = await TestDb.CreateAsync();
        var (customer, invoice) = await PostedSaleAsync(t, 100m);
        var payments = new PaymentService(t.Db, t.Ledger);
        Assert.Equal(120m, (await payments.OpenItemsAsync(t.Company.Id, PaymentDirection.Receipt)).Single().Open);

        var p = await payments.SaveDraftAsync(await Receipt(t, customer, 70m, (invoice.Id, 70m)));
        await payments.PostAsync(p.Id);

        var open = (await payments.OpenItemsAsync(t.Company.Id, PaymentDirection.Receipt)).Single();
        Assert.Equal(50m, open.Open);
        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new(2026, 1, 1), new(2026, 12, 31));
        Assert.Equal(70m, tb.Single(r => r.Code == "503").ClosingDebit);
        Assert.Equal(50m, tb.Single(r => r.Code == "411").ClosingDebit);

        var over = await payments.SaveDraftAsync(await Receipt(t, customer, 60m, (invoice.Id, 60m)));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => payments.PostAsync(over.Id));
        Assert.Contains(ex.Errors, e => e.Contains("остатъкът е 50,00") || e.Contains("остатъкът е 50.00"));
    }

    [Fact]
    public async Task CancelledPaymentReopensInvoice()
    {
        await using var t = await TestDb.CreateAsync();
        var (customer, invoice) = await PostedSaleAsync(t, 100m);
        var payments = new PaymentService(t.Db, t.Ledger);
        var p = await payments.SaveDraftAsync(await Receipt(t, customer, 120m, (invoice.Id, 120m)));
        await payments.PostAsync(p.Id);
        Assert.Empty(await payments.OpenItemsAsync(t.Company.Id, PaymentDirection.Receipt));

        await payments.CancelAsync(p.Id, Day, "грешка");
        Assert.Single(await payments.OpenItemsAsync(t.Company.Id, PaymentDirection.Receipt));
    }

    [Fact]
    public async Task CashOrdersGetSequentialNumbers()
    {
        await using var t = await TestDb.CreateAsync();
        var (customer, _) = await PostedSaleAsync(t, 100m);
        var payments = new PaymentService(t.Db, t.Ledger);
        var cash = await t.Acc("501");
        var first = await Receipt(t, customer, 10m);
        first.MoneyAccountId = cash.Id;
        await payments.SaveDraftAsync(first);
        await payments.PostAsync(first.Id);
        var second = await Receipt(t, customer, 5m);
        second.MoneyAccountId = cash.Id;
        await payments.SaveDraftAsync(second);
        await payments.PostAsync(second.Id);
        Assert.Equal("ПКО-000001", first.Number);
        Assert.Equal("ПКО-000002", second.Number);
    }

    [Fact]
    public async Task StatementImportMatchesAndSkipsDuplicates()
    {
        await using var t = await TestDb.CreateAsync();
        var (customer, invoice) = await PostedSaleAsync(t, 100m);
        customer.Iban = "BG18RZBB91550123456789";
        await t.Db.SaveChangesAsync();

        var payments = new PaymentService(t.Db, t.Ledger);
        var bank = await t.Acc("503");
        var lines = await payments.ImportStatementAsync(t.Company.Id, bank.Id, Statement());

        var matched = lines[0];
        Assert.True(matched.FullyMatched);
        Assert.Equal(customer.Id, matched.Payment!.ContactId);
        Assert.Equal(invoice.Id, matched.Payment.Allocations.Single().DocumentId);
        await payments.PostAsync(matched.Payment.Id);
        Assert.Empty(await payments.OpenItemsAsync(t.Company.Id, PaymentDirection.Receipt));

        var unknown = lines[1];
        Assert.False(unknown.FullyMatched);
        Assert.Equal(PaymentDirection.Disbursement, unknown.Payment!.Direction);
        Assert.Null(unknown.Payment.ContactId);

        var again = await payments.ImportStatementAsync(t.Company.Id, bank.Id, Statement());
        Assert.All(again, l => Assert.True(l.AlreadyImported));
        Assert.Equal(2, await t.Db.Payments.CountAsync());
    }

    private static async Task<(Contact, Document)> PostedSaleAsync(TestDb t, decimal net)
    {
        var customer = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(new Document
        {
            CompanyId = t.Company.Id,
            Direction = DocumentDirection.Sale,
            Type = DocumentType.Invoice,
            IssueDate = Day,
            TaxEventDate = Day,
            ContactId = customer.Id,
            Lines = { new DocumentLine { Description = "Услуга", UnitPrice = net, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
        });
        await t.Documents.PostAsync(doc.Id);
        return (customer, doc);
    }

    private static async Task<Payment> Receipt(TestDb t, Contact c, decimal amount, params (int DocId, decimal Amount)[] alloc) => new()
    {
        CompanyId = t.Company.Id,
        Direction = PaymentDirection.Receipt,
        Date = Day.AddDays(5),
        MoneyAccountId = (await t.Acc("503")).Id,
        CounterAccountId = (await t.Acc("411")).Id,
        ContactId = c.Id,
        Amount = amount,
        Allocations = alloc.Select(a => new PaymentAllocation { DocumentId = a.DocId, Amount = a.Amount }).ToList(),
    };
}
