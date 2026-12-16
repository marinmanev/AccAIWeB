using AccAI.Core.Entities;
using AccAI.Core.Ledger;

namespace AccAI.Core.Documents;

/// <summary>
/// Turns a sales or purchase document into journal lines.
/// Sale:      Dt 411 / Ct revenue accounts, Ct 4532.
/// Purchase:  Dt expense or asset accounts, Dt 4531 / Ct 401.
/// Credit notes post the same lines with debit and credit swapped.
/// </summary>
public static class PostingRules
{
    public static List<JournalLine> BuildLines(Document doc, Company company, Func<string, Account> accountByCode)
    {
        var lines = new List<JournalLine>();
        var costs = LineCosts(doc, company);
        var byAccount = doc.Lines.Select((l, i) => (l.AccountId, Amount: costs[i]))
            .GroupBy(x => x.AccountId)
            .Select(g => (AccountId: g.Key, Amount: g.Sum(x => x.Amount)))
            .Where(x => x.Amount != 0)
            .ToList();

        if (doc.Direction == DocumentDirection.Sale)
        {
            var customers = accountByCode(ChartOfAccountsTemplate.Codes.Customers);
            lines.Add(Dr(customers.Id, doc.TotalAmount, doc.ContactId));
            lines.AddRange(byAccount.Select(x => Cr(x.AccountId, x.Amount)));
            if (doc.VatAmount != 0)
                lines.Add(Cr(accountByCode(ChartOfAccountsTemplate.Codes.VatOnSales).Id, doc.VatAmount));
        }
        else
        {
            lines.AddRange(byAccount.Select(x => Dr(x.AccountId, x.Amount)));
            if (HasTaxCredit(doc, company) && doc.VatAmount != 0)
                lines.Add(Dr(accountByCode(ChartOfAccountsTemplate.Codes.VatOnPurchases).Id, doc.VatAmount));
            var suppliers = accountByCode(ChartOfAccountsTemplate.Codes.Suppliers);
            lines.Add(Cr(suppliers.Id, doc.TotalAmount, doc.ContactId));
            // Reverse charge: the VAT is charged by the buyer with a protocol (чл. 117 ЗДДС).
            if (doc.IsSelfAssessed && doc.VatAmount != 0)
                lines.Add(Cr(accountByCode(ChartOfAccountsTemplate.Codes.VatOnSales).Id, doc.VatAmount));
        }

        if (doc.Type == DocumentType.CreditNote)
            foreach (var l in lines) (l.Debit, l.Credit) = (l.Credit, l.Debit);

        return lines;
    }

    /// <summary>
    /// The amount each line posts to its account. Usually the line's net amount; for purchases of a company
    /// that is not VAT registered the VAT has no credit right, so it is spread over the lines as part of the cost.
    /// Stock receipts use the same amounts, so inventory and the ledger always agree.
    /// </summary>
    public static decimal[] LineCosts(Document doc, Company company)
    {
        var nets = doc.Lines.Select(DocumentCalculator.LineNet).ToArray();
        if (doc.Direction == DocumentDirection.Sale || HasTaxCredit(doc, company) || doc.VatAmount == 0) return nets;

        var totalNet = nets.Sum();
        var result = new decimal[nets.Length];
        decimal allocated = 0;
        int last = Array.FindLastIndex(nets, n => n != 0);
        for (int i = 0; i < nets.Length; i++)
        {
            var share = i == last ? doc.VatAmount - allocated
                : DocumentCalculator.Round(totalNet == 0 ? 0 : doc.VatAmount * nets[i] / totalNet);
            allocated += share;
            result[i] = nets[i] + share;
        }
        return result;
    }

    /// <summary>Purchase VAT goes to 4531 unless the company is not registered or the purchase gives no credit right.</summary>
    public static bool HasTaxCredit(Document doc, Company company) =>
        company.IsVatRegistered && doc.VatTreatment != VatTreatment.NoCredit;

    private static JournalLine Dr(int accountId, decimal amount, int? contactId = null) =>
        new() { AccountId = accountId, Debit = amount, ContactId = contactId };

    private static JournalLine Cr(int accountId, decimal amount, int? contactId = null) =>
        new() { AccountId = accountId, Credit = amount, ContactId = contactId };
}
