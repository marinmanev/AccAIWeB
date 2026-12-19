using AccAI.Core.Documents;
using AccAI.Core.Entities;

namespace AccAI.Core.Vat;

/// <summary>A tax period: one calendar month (данъчен период по ЗДДС).</summary>
public readonly record struct VatPeriod(int Year, int Month)
{
    public DateOnly Start => new(Year, Month, 1);
    public DateOnly End => Start.AddMonths(1).AddDays(-1);
    public bool Contains(DateOnly d) => d.Year == Year && d.Month == Month;
    /// <summary>NAP's format, yyyymm.</summary>
    public string Nap => $"{Year:D4}{Month:D2}";
    public VatPeriod Previous => Month == 1 ? new(Year - 1, 12) : new(Year, Month - 1);
    public int Index => Year * 12 + Month - 1;
    public static VatPeriod Of(DateOnly d) => new(d.Year, d.Month);
    public override string ToString() => $"{Month:D2}.{Year}";
}

/// <summary>A row of the sales ledger (дневник за продажбите, PRODAGBI.TXT). Field numbers follow Приложение № 12 ППЗДДС.</summary>
public sealed class SalesLedgerRow
{
    public int Row { get; set; }
    public string DocTypeCode { get; set; } = "01";
    public string Number { get; set; } = "";
    public DateOnly Date { get; set; }
    public string CounterpartyId { get; set; } = "";
    public string CounterpartyName { get; set; } = "";
    public string Goods { get; set; } = "";
    public int? DocumentId { get; set; }

    public decimal Base20 { get; set; }          // 02-11
    public decimal Vat20 { get; set; }           // 02-21
    public decimal BaseIntraEuAcq { get; set; }  // 02-12
    public decimal BaseArt82 { get; set; }       // 02-26
    public decimal VatAcqAnd82 { get; set; }     // 02-22
    public decimal VatPersonalUse { get; set; }  // 02-23
    public decimal Base9 { get; set; }           // 02-13
    public decimal Vat9 { get; set; }            // 02-24
    public decimal BaseExport { get; set; }      // 02-14
    public decimal BaseIntraEuSupply { get; set; } // 02-15
    public decimal BaseArt140 { get; set; }      // 02-16
    public decimal BaseEuServices { get; set; }  // 02-17
    public decimal BaseDistance { get; set; }    // 02-18
    public decimal BaseExempt { get; set; }      // 02-19
    public decimal BaseTriangular { get; set; }  // 02-25

    /// <summary>
    /// 02-10. Per Appendix 12 PPZDDS this is the sum of columns 11, 12, 13, 14, 15, 16 and 26.
    /// Cells 17, 18, 19 and 25 are reported separately and are not included in 02-10.
    /// </summary>
    public decimal TotalBase => Base20 + BaseIntraEuAcq + BaseArt82 + Base9 + BaseExport + BaseIntraEuSupply + BaseArt140;
    /// <summary>02-20.</summary>
    public decimal TotalVat => Vat20 + VatAcqAnd82 + VatPersonalUse + Vat9;

    /// <summary>The 17 amounts in the order of PRODAGBI.TXT.</summary>
    public decimal[] Amounts => new[]
    {
        TotalBase, TotalVat, Base20, Vat20, BaseIntraEuAcq, BaseArt82, VatAcqAnd82, VatPersonalUse,
        Base9, Vat9, BaseExport, BaseIntraEuSupply, BaseArt140, BaseEuServices, BaseDistance, BaseExempt, BaseTriangular,
    };
}

/// <summary>A row of the purchases ledger (дневник за покупките, POKUPKI.TXT).</summary>
public sealed class PurchaseLedgerRow
{
    public int Row { get; set; }
    public string DocTypeCode { get; set; } = "01";
    public string Number { get; set; } = "";
    public DateOnly Date { get; set; }
    public string CounterpartyId { get; set; } = "";
    public string CounterpartyName { get; set; } = "";
    public string Goods { get; set; } = "";
    public int? DocumentId { get; set; }

    public decimal NoCredit { get; set; }        // 03-30 (base and VAT)
    public decimal BaseFull { get; set; }        // 03-31
    public decimal VatFull { get; set; }         // 03-41
    public decimal BasePartial { get; set; }     // 03-32
    public decimal VatPartial { get; set; }      // 03-42
    public decimal AnnualAdjustment { get; set; } // 03-43
    public decimal BaseTriangular { get; set; }  // 03-44

    public decimal[] Amounts => new[] { NoCredit, BaseFull, VatFull, BasePartial, VatPartial, AnnualAdjustment, BaseTriangular };
}

/// <summary>One counterparty in the VIES declaration (Приложение № 15): K3 goods, K4 triangular, K5 services.</summary>
public sealed record ViesRow(int Row, string VatNumber, decimal Goods, decimal Triangular, decimal Services);

/// <summary>Builds the VAT ledgers of one period from posted and cancelled documents.</summary>
public static class VatLedgerBuilder
{
    /// <summary>Placeholder for a counterparty without an identification number (spec, ДВ 59/2022).</summary>
    public const string NoId = "999999999999999";

    public static (List<SalesLedgerRow> Sales, List<PurchaseLedgerRow> Purchases) Build(IEnumerable<Document> documents, VatPeriod period)
    {
        var sales = new List<SalesLedgerRow>();
        var purchases = new List<PurchaseLedgerRow>();

        foreach (var doc in documents.Where(d => d.Status != DocumentStatus.Draft)
                                     .OrderBy(d => d.IssueDate).ThenBy(d => d.Number, StringComparer.Ordinal).ThenBy(d => d.Id))
        {
            // Which multiplier this period gets: 1 for the original, 0 when cancelled in the same period
            // (the row stays with zero values), -1 when a document of an earlier period was cancelled now.
            int factor;
            if (period.Contains(doc.TaxEventDate))
                factor = doc.Status == DocumentStatus.Cancelled && doc.CancelledOn is { } c && period.Contains(c) ? 0 : 1;
            else if (doc.Status == DocumentStatus.Cancelled && doc.CancelledOn is { } c2 && period.Contains(c2) && doc.TaxEventDate < period.Start)
                factor = -1;
            else continue;

            if (doc.Direction == DocumentDirection.Sale)
                sales.Add(SalesRow(doc, factor));
            else
            {
                // A supplier's cancelled document simply drops out of the purchases ledger in the same period.
                if (factor == 0) continue;
                purchases.Add(PurchaseRow(doc, factor));
                if (doc.IsSelfAssessed) sales.Add(SelfAssessedRow(doc, factor));
            }
        }

        for (int i = 0; i < sales.Count; i++) sales[i].Row = i + 1;
        for (int i = 0; i < purchases.Count; i++) purchases[i].Row = i + 1;
        return (sales, purchases);
    }

    public static List<ViesRow> Vies(IEnumerable<SalesLedgerRow> sales) =>
        sales.Where(r => r.BaseIntraEuSupply != 0 || r.BaseTriangular != 0 || r.BaseEuServices != 0)
            .GroupBy(r => r.CounterpartyId)
            .Select(g => (Id: g.Key, Goods: g.Sum(r => r.BaseIntraEuSupply), Tri: g.Sum(r => r.BaseTriangular), Svc: g.Sum(r => r.BaseEuServices)))
            .Where(x => x.Goods != 0 || x.Tri != 0 || x.Svc != 0)
            .OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select((x, i) => new ViesRow(i + 1, x.Id, x.Goods, x.Tri, x.Svc))
            .ToList();

    public static string DocTypeCode(DocumentType type) => type switch
    {
        DocumentType.Invoice => "01",
        DocumentType.DebitNote => "02",
        DocumentType.CreditNote => "03",
        DocumentType.Protocol => "09",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Невалиден вид документ."),
    };

    public static string CounterpartyId(Contact? c)
    {
        if (c is null) return NoId;
        var vat = (c.VatNumber ?? "").Trim().ToUpperInvariant().Replace(" ", "");
        if (vat != "") return vat.All(char.IsDigit) ? "BG" + vat : vat;
        var eik = (c.Eik ?? "").Trim();
        // An individual's ЕГН is personal data and is not an identification number for the ledgers.
        return eik != "" && !c.IsPerson ? eik : NoId;
    }

    private static IEnumerable<(decimal Rate, decimal Base, decimal Vat)> Parts(Document doc, int factor) =>
        DocumentCalculator.Breakdown(doc).Select(b => (b.Rate, b.NetAmount * doc.Sign * factor, b.VatAmount * doc.Sign * factor));

    private static SalesLedgerRow Header(Document doc, string typeCode) => new()
    {
        DocTypeCode = typeCode,
        Number = doc.Number,
        Date = doc.IssueDate,
        CounterpartyId = CounterpartyId(doc.Contact),
        CounterpartyName = doc.Contact?.Name ?? "",
        Goods = doc.Lines.FirstOrDefault()?.Description ?? "",
        DocumentId = doc.Id,
    };

    private static SalesLedgerRow SalesRow(Document doc, int factor)
    {
        var row = Header(doc, DocTypeCode(doc.Type));
        foreach (var (rate, b, v) in Parts(doc, factor))
        {
            switch (doc.VatTreatment)
            {
                case VatTreatment.Export: row.BaseExport += b; break;
                case VatTreatment.IntraEuSupply: row.BaseIntraEuSupply += b; break;
                case VatTreatment.Article140: row.BaseArt140 += b; break;
                case VatTreatment.EuServices: row.BaseEuServices += b; break;
                case VatTreatment.DistanceSales: row.BaseDistance += b; break;
                case VatTreatment.Exempt: row.BaseExempt += b; break;
                case VatTreatment.TriangularSupply: row.BaseTriangular += b; break;
                default:
                    if (rate == 20) { row.Base20 += b; row.Vat20 += v; }
                    else if (rate == 9) { row.Base9 += b; row.Vat9 += v; }
                    else row.BaseExempt += b;
                    break;
            }
        }
        return row;
    }

    /// <summary>The protocol under чл. 117 that charges reverse charge VAT goes to the sales ledger as document type 09.</summary>
    private static SalesLedgerRow SelfAssessedRow(Document doc, int factor)
    {
        var row = Header(doc, "09");
        foreach (var (_, b, v) in Parts(doc, factor))
        {
            if (doc.VatTreatment == VatTreatment.IntraEuAcquisition) row.BaseIntraEuAcq += b; else row.BaseArt82 += b;
            row.VatAcqAnd82 += v;
        }
        return row;
    }

    private static PurchaseLedgerRow PurchaseRow(Document doc, int factor)
    {
        var row = new PurchaseLedgerRow
        {
            DocTypeCode = DocTypeCode(doc.Type),
            Number = doc.Number,
            Date = doc.IssueDate,
            CounterpartyId = CounterpartyId(doc.Contact),
            CounterpartyName = doc.Contact?.Name ?? "",
            Goods = doc.Lines.FirstOrDefault()?.Description ?? "",
            DocumentId = doc.Id,
        };
        foreach (var (rate, b, v) in Parts(doc, factor))
        {
            switch (doc.VatTreatment)
            {
                case VatTreatment.NoCredit: row.NoCredit += b + v; break;
                case VatTreatment.PartialCredit when rate > 0: row.BasePartial += b; row.VatPartial += v; break;
                case VatTreatment.TriangularAcquisition: row.BaseTriangular += b; break;
                default:
                    if (rate > 0) { row.BaseFull += b; row.VatFull += v; }
                    else row.NoCredit += b;
                    break;
            }
        }
        return row;
    }
}
