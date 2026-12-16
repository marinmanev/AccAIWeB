using AccAI.Core.Documents;
using AccAI.Core.Entities;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Document = AccAI.Core.Entities.Document;

namespace AccAI.Printing;

/// <summary>
/// Renders sales documents as A4 PDFs with the details required by чл. 114 ЗДДС:
/// number, dates, both parties with ЕИК and VAT number, lines, tax base and VAT per rate, and the reason for 0% VAT.
/// </summary>
public static class InvoicePdf
{
    static InvoicePdf()
    {
        // Lato ships with QuestPDF and covers Cyrillic, so the PDF looks the same on every PC.
        // Free Community license: companies under 1M USD annual revenue. Review before selling the app.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public sealed record Options(bool Original = true, string? IssuedBy = null, Document? Related = null);

    public static byte[] Render(Document doc, Company seller, Contact buyer, Options? options = null)
    {
        options ??= new Options();
        return QuestPDF.Fluent.Document.Create(c => c.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(t => t.FontSize(9.5f));
            page.Header().Element(h => Header(h, doc, options));
            page.Content().PaddingTop(12).Column(col =>
            {
                col.Spacing(12);
                col.Item().Row(row =>
                {
                    row.RelativeItem().Element(e => Party(e, "Получател", buyer.Name, buyer.Eik, buyer.VatNumber, Join(buyer.City, buyer.Address), buyer.Manager));
                    row.ConstantItem(16);
                    row.RelativeItem().Element(e => Party(e, "Доставчик", seller.Name, seller.Eik, seller.VatNumber, Join(seller.City, seller.Address), seller.Manager));
                });
                col.Item().Element(e => Lines(e, doc));
                col.Item().Row(row =>
                {
                    row.RelativeItem().Element(e => Notes(e, doc, seller));
                    row.ConstantItem(16);
                    row.ConstantItem(230).Element(e => Totals(e, doc));
                });
                col.Item().Text(t =>
                {
                    t.Span("Словом: ").SemiBold();
                    t.Span(AmountInWords.Euro(doc.TotalAmount));
                });
            });
            page.Footer().Element(f => Footer(f, options));
        })).GeneratePdf();
    }

    private static string Join(string city, string address) =>
        string.Join(", ", new[] { city, address }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public static string Title(DocumentType type) => type switch
    {
        DocumentType.Invoice => "ФАКТУРА",
        DocumentType.DebitNote => "ДЕБИТНО ИЗВЕСТИЕ",
        DocumentType.CreditNote => "КРЕДИТНО ИЗВЕСТИЕ",
        DocumentType.Protocol => "ПРОТОКОЛ",
        _ => type.ToString(),
    };

    private static void Header(IContainer c, Document doc, Options o) => c.Column(col =>
    {
        col.Item().AlignCenter().Text(Title(doc.Type)).FontSize(20).Bold();
        col.Item().AlignCenter().Text(o.Original ? "ОРИГИНАЛ" : "КОПИЕ").FontSize(10).SemiBold();
        col.Item().PaddingTop(6).AlignCenter().Text(t =>
        {
            t.Span("№ ").SemiBold();
            t.Span(doc.Number);
            t.Span("   Дата на издаване: ").SemiBold();
            t.Span(doc.IssueDate.ToString("dd.MM.yyyy"));
            if (doc.TaxEventDate != doc.IssueDate)
            {
                t.Span("   Дата на данъчното събитие: ").SemiBold();
                t.Span(doc.TaxEventDate.ToString("dd.MM.yyyy"));
            }
        });
        if (o.Related is { } rel)
            col.Item().AlignCenter().Text($"Към фактура № {rel.Number} от {rel.IssueDate:dd.MM.yyyy}");
    });

    private static void Party(IContainer c, string title, string name, string? eik, string? vat, string address, string manager) =>
        c.Border(0.75f).BorderColor(Colors.Grey.Lighten1).Padding(8).Column(col =>
        {
            col.Spacing(2);
            col.Item().Text(title).FontSize(8).FontColor(Colors.Grey.Darken1);
            col.Item().Text(name).Bold().FontSize(11);
            col.Item().Text($"ЕИК: {eik}");
            if (!string.IsNullOrEmpty(vat)) col.Item().Text($"ДДС №: {vat}");
            col.Item().Text($"Адрес: {address}");
            if (!string.IsNullOrEmpty(manager)) col.Item().Text($"МОЛ: {manager}");
        });

    private static void Lines(IContainer c, Document doc) => c.Table(table =>
    {
        table.ColumnsDefinition(cols =>
        {
            cols.ConstantColumn(24);
            cols.RelativeColumn();
            cols.ConstantColumn(40);
            cols.ConstantColumn(55);
            cols.ConstantColumn(65);
            cols.ConstantColumn(45);
            cols.ConstantColumn(40);
            cols.ConstantColumn(70);
        });
        table.Header(h =>
        {
            foreach (var title in new[] { "№", "Наименование", "Мярка", "Кол.", "Ед. цена", "Отст. %", "ДДС %", "Стойност" })
                h.Cell().Background(Colors.Grey.Lighten3).Padding(4).Text(title).SemiBold();
        });
        int n = 1;
        foreach (var l in doc.Lines)
        {
            Cell(table).Text((n++).ToString());
            Cell(table).Text(l.Description);
            Cell(table).Text(l.Unit);
            Cell(table).AlignRight().Text(l.Quantity.ToString("0.###"));
            Cell(table).AlignRight().Text(l.UnitPrice.ToString("N2"));
            Cell(table).AlignRight().Text(l.DiscountPercent == 0 ? "" : l.DiscountPercent.ToString("0.##"));
            Cell(table).AlignRight().Text(l.VatRate.ToString("0"));
            Cell(table).AlignRight().Text(DocumentCalculator.LineNet(l).ToString("N2"));
        }
    });

    private static IContainer Cell(TableDescriptor t) =>
        t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(4);

    private static void Totals(IContainer c, Document doc) => c.Column(col =>
    {
        foreach (var b in DocumentCalculator.Breakdown(doc))
        {
            Row(col, $"Данъчна основа {b.Rate:0}%", b.NetAmount);
            Row(col, $"ДДС {b.Rate:0}%", b.VatAmount);
        }
        col.Item().PaddingTop(4).BorderTop(1).PaddingTop(4).Row(r =>
        {
            r.RelativeItem().Text("Сума за плащане").Bold();
            r.AutoItem().Text($"{doc.TotalAmount:N2} {doc.Currency}").Bold();
        });
    });

    private static void Row(ColumnDescriptor col, string label, decimal value) => col.Item().Row(r =>
    {
        r.RelativeItem().Text(label);
        r.AutoItem().Text(value.ToString("N2"));
    });

    private static void Notes(IContainer c, Document doc, Company seller) => c.Column(col =>
    {
        col.Spacing(2);
        col.Item().Text(t => { t.Span("Начин на плащане: ").SemiBold(); t.Span(PaymentName(doc.PaymentMethod)); });
        if (doc.DueDate is { } due) col.Item().Text(t => { t.Span("Падеж: ").SemiBold(); t.Span(due.ToString("dd.MM.yyyy")); });
        if (!string.IsNullOrEmpty(doc.VatExemptionReason))
            col.Item().Text(t => { t.Span("Основание за неначисляване на ДДС: ").SemiBold(); t.Span(doc.VatExemptionReason); });
        if (!string.IsNullOrEmpty(doc.Note)) col.Item().Text(doc.Note);
    });

    private static void Footer(IContainer c, Options o) => c.Column(col =>
    {
        col.Item().Row(r =>
        {
            r.RelativeItem().Text("Получател: ..............................");
            r.RelativeItem().AlignRight().Text($"Съставил: {o.IssuedBy ?? ".............................."}");
        });
        col.Item().PaddingTop(8).AlignCenter().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(7).FontColor(Colors.Grey.Medium));
            t.Span("Страница ");
            t.CurrentPageNumber();
            t.Span(" от ");
            t.TotalPages();
        });
    });

    public static string PaymentName(PaymentMethod m) => m switch
    {
        PaymentMethod.BankTransfer => "по банков път",
        PaymentMethod.Cash => "в брой",
        PaymentMethod.Card => "с карта",
        PaymentMethod.Offset => "прихващане",
        _ => m.ToString(),
    };
}
