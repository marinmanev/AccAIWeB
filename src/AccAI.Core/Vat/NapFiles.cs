using System.Globalization;
using System.Text;
using AccAI.Core.Entities;

namespace AccAI.Core.Vat;

/// <summary>
/// The text files NAP accepts for the VAT return: DEKLAR.TXT, POKUPKI.TXT, PRODAGBI.TXT (Приложение № 12 ППЗДДС)
/// and VIES.TXT (Приложение № 15). Fixed-width records, Windows-1251, CRLF line ends, no separators.
/// Text fields are left aligned and padded with spaces; numbers are right aligned without leading zeros;
/// amounts use a dot and two decimals.
/// </summary>
public static class NapFiles
{
    private static readonly Encoding Cp1251;

    static NapFiles()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp1251 = Encoding.GetEncoding(1251, new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);
    }

    public static byte[] Deklar(Company company, VatPeriod period, VatReturnFigures f)
    {
        var w = new Writer();
        w.Sym(Vat(company), 15).Sym(company.Name, 50).Sym(period.Nap, 6).Sym(SubmitterText(company), 50)
         .Num(f.SalesCount, 15).Num(f.PurchaseCount, 15);
        foreach (var a in f.SalesAndPurchases) w.Amt(a, 15);
        w.Sym(f.Coefficient.ToString("0.00", CultureInfo.InvariantCulture), 4);
        foreach (var a in f.Result) w.Amt(a, 15);
        return w.Line().ToArray();
    }

    public static byte[] Prodagbi(Company company, VatPeriod period, IEnumerable<SalesLedgerRow> rows)
    {
        var w = new Writer();
        foreach (var r in rows)
        {
            Head(w, company, period).Num(r.Row, 15).Sym(r.DocTypeCode, 2).Sym(r.Number, 20).Sym(Date(r.Date), 10)
                .Sym(r.CounterpartyId, 15).Sym(r.CounterpartyName, 50).Sym(r.Goods, 30);
            foreach (var a in r.Amounts) w.Amt(a, 15);
            w.Sym("", 2).Line();
        }
        return w.ToArray();
    }

    public static byte[] Pokupki(Company company, VatPeriod period, IEnumerable<PurchaseLedgerRow> rows)
    {
        var w = new Writer();
        foreach (var r in rows)
        {
            Head(w, company, period).Num(r.Row, 15).Sym(r.DocTypeCode, 2).Sym(r.Number, 20).Sym(Date(r.Date), 10)
                .Sym(r.CounterpartyId, 15).Sym(r.CounterpartyName, 50).Sym(r.Goods, 30);
            foreach (var a in r.Amounts) w.Amt(a, 15);
            w.Sym("", 2).Line();
        }
        return w.ToArray();
    }

    /// <summary>VIES declaration: VHR header, VDR declarant, VTR company, TTR totals and one VIR row per counterparty.</summary>
    public static byte[] Vies(Company company, VatPeriod period, IReadOnlyList<ViesRow> rows)
    {
        var w = new Writer();
        w.Raw("VHR").Sym($"{period.Month:D2}/{period.Year:D4}", 7).Num(rows.Count, 5).Line();
        w.Raw("VDR").Sym(company.VatSubmitterEgn, 15).Sym(company.VatSubmitterName, 150).Sym(company.City, 50)
         .NumText(company.PostCode, 4).Sym(company.Address, 150).Sym(company.VatSubmitterIsManager ? "R" : "A", 1).Line();
        w.Raw("VTR").Sym(Vat(company), 15).Sym(company.Name, 150).Sym($"{company.City} {company.Address}".Trim(), 200).Line();
        w.Raw("TTR").Amt(rows.Sum(r => r.Goods + r.Triangular + r.Services), 12).Amt(rows.Sum(r => r.Goods), 12).Line();
        foreach (var r in rows)
            w.Raw("VIR").Num(r.Row, 5).Sym(r.VatNumber, 15).Amt(r.Goods, 12).Amt(r.Triangular, 12).Amt(r.Services, 12).Sym("", 7).Line();
        return w.ToArray();
    }

    public static string Decode(byte[] data) => Cp1251.GetString(data);

    private static Writer Head(Writer w, Company company, VatPeriod period) =>
        w.Sym(Vat(company), 15).Sym(period.Nap, 6).Num(0, 4);

    private static string Vat(Company company)
    {
        var v = (company.VatNumber ?? "").Trim().ToUpperInvariant();
        return v == "" || v.StartsWith("BG") ? v : "BG" + v;
    }

    private static string SubmitterText(Company company)
    {
        var egn = company.VatSubmitterEgn.Trim();
        var name = (company.VatSubmitterName.Trim() is { Length: > 0 } n ? n : company.Manager).Trim();
        return egn != "" && name != "" ? $"{egn}/{name}" : name != "" ? name : egn;
    }

    private static string Date(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private sealed class Writer
    {
        private readonly MemoryStream _out = new();

        public Writer Raw(string s) { var b = Cp1251.GetBytes(s); _out.Write(b); return this; }

        /// <summary>Text field: left aligned, cut or padded with spaces to <paramref name="width"/> bytes.</summary>
        public Writer Sym(string? s, int width)
        {
            var clean = new string((s ?? "").Select(c => c < ' ' || c == '\x7f' ? ' ' : c).ToArray());
            var b = Cp1251.GetBytes(clean);
            var len = Math.Min(b.Length, width);
            _out.Write(b, 0, len);
            for (int i = len; i < width; i++) _out.WriteByte((byte)' ');
            return this;
        }

        /// <summary>Numeric field: right aligned, padded on the left with spaces.</summary>
        public Writer NumText(string? s, int width)
        {
            var b = Cp1251.GetBytes((s ?? "").Trim());
            if (b.Length >= width) _out.Write(b, b.Length - width, width);
            else
            {
                for (int i = b.Length; i < width; i++) _out.WriteByte((byte)' ');
                _out.Write(b);
            }
            return this;
        }

        public Writer Num(long n, int width) => NumText(n.ToString(CultureInfo.InvariantCulture), width);
        public Writer Amt(decimal a, int width) => NumText(decimal.Round(a, 2).ToString("0.00", CultureInfo.InvariantCulture), width);
        public Writer Line() { _out.WriteByte(13); _out.WriteByte(10); return this; }
        public byte[] ToArray() => _out.ToArray();
    }
}
