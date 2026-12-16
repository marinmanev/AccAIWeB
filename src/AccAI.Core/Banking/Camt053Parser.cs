using System.Globalization;
using System.Xml.Linq;

namespace AccAI.Core.Banking;

/// <summary>
/// Reads ISO 20022 camt.053 (bank to customer statement) XML, the export format Bulgarian banks offer for accounting software.
/// Works with any camt.053 version because elements are matched by local name.
/// </summary>
public static class Camt053Parser
{
    public static BankStatement Parse(Stream xml)
    {
        var doc = XDocument.Load(xml);
        var stmt = Desc(doc.Root!, "Stmt").FirstOrDefault()
                   ?? throw new FormatException("Файлът не е банково извлечение във формат camt.053.");

        var acct = Child(stmt, "Acct");
        var iban = Path(acct, "Id", "IBAN") ?? "";
        var currency = Path(acct, "Ccy") ?? "EUR";
        var from = Date(Path(stmt, "FrToDt", "FrDtTm") ?? Path(stmt, "FrToDt", "FrDt"));
        var to = Date(Path(stmt, "FrToDt", "ToDtTm") ?? Path(stmt, "FrToDt", "ToDt"));

        var list = new List<BankTransaction>();
        int n = 0;
        foreach (var ntry in Children(stmt, "Ntry"))
        {
            n++;
            var status = Path(ntry, "Sts", "Cd") ?? Path(ntry, "Sts");
            if (status is not null && status != "BOOK") continue; // skip pending entries

            var amtEl = Child(ntry, "Amt")!;
            var amount = decimal.Parse(amtEl.Value, CultureInfo.InvariantCulture);
            var credit = Path(ntry, "CdtDbtInd") == "CRDT";
            var booking = Date(Path(ntry, "BookgDt", "Dt") ?? Path(ntry, "BookgDt", "DtTm")) ?? to ?? DateOnly.FromDateTime(DateTime.Today);

            var tx = Desc(ntry, "TxDtls").FirstOrDefault();
            // The counterparty is the debtor for money in and the creditor for money out.
            var party = credit ? "Dbtr" : "Cdtr";
            string? name = null, cpIban = null, reference = null, id = null;
            if (tx != null)
            {
                name = Path(tx, "RltdPties", party, "Nm") ?? Path(tx, "RltdPties", party, "Pty", "Nm");
                cpIban = Path(tx, "RltdPties", party + "Acct", "Id", "IBAN");
                var unstructured = string.Join(" ", Desc(tx, "Ustrd").Select(e => e.Value.Trim())).Trim();
                reference = unstructured.Length > 0 ? unstructured : Path(tx, "RmtInf", "Strd", "CdtrRefInf", "Ref");
                id = Path(tx, "Refs", "AcctSvcrRef") ?? Path(tx, "Refs", "EndToEndId");
            }
            reference ??= Path(ntry, "AddtlNtryInf");
            id ??= Path(ntry, "AcctSvcrRef") ?? Path(ntry, "NtryRef") ?? $"{iban}-{booking:yyyyMMdd}-{n}-{amount}";

            list.Add(new BankTransaction(id, booking, credit ? amount : -amount, amtEl.Attribute("Ccy")?.Value ?? currency,
                name, cpIban, reference));
        }
        return new BankStatement(iban, currency, from, to, list);
    }

    private static IEnumerable<XElement> Children(XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name);
    private static XElement? Child(XElement? e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
    private static IEnumerable<XElement> Desc(XElement e, string name) => e.Descendants().Where(x => x.Name.LocalName == name);

    private static string? Path(XElement? e, params string[] names)
    {
        foreach (var n in names) e = Child(e, n);
        return e?.Value.Trim();
    }

    private static DateOnly? Date(string? value) =>
        value is { Length: >= 10 } ? DateOnly.ParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
}
