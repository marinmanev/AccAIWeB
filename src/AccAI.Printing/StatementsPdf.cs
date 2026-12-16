using AccAI.Core.Closing;
using AccAI.Core.Entities;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AccAI.Printing;

/// <summary>Annual financial statements: balance sheet and income statement with the previous year for comparison.</summary>
public static class StatementsPdf
{
    static StatementsPdf() => QuestPDF.Settings.License = LicenseType.Community;

    public static byte[] Render(Company company, int year, IReadOnlyList<StatementLine> balance, IReadOnlyList<StatementLine> income,
        string? preparedBy = null)
    {
        return QuestPDF.Fluent.Document.Create(c =>
        {
            Page(c, company, year, $"СЧЕТОВОДЕН БАЛАНС към 31.12.{year} г.", balance, preparedBy);
            Page(c, company, year, $"ОТЧЕТ ЗА ПРИХОДИТЕ И РАЗХОДИТЕ за {year} г.", income, preparedBy);
        }).GeneratePdf();
    }

    private static void Page(IDocumentContainer c, Company company, int year, string title, IReadOnlyList<StatementLine> lines, string? preparedBy) =>
        c.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(t => t.FontSize(10));
            page.Header().Column(h =>
            {
                h.Item().Text($"{company.Name}, ЕИК {company.Eik}").SemiBold();
                h.Item().PaddingTop(8).AlignCenter().Text(title).FontSize(13).Bold();
                h.Item().AlignRight().Text($"(в {company.BaseCurrency})").FontSize(8);
            });
            page.Content().PaddingTop(10).Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.RelativeColumn(); cd.ConstantColumn(90); cd.ConstantColumn(90); });
                t.Header(hd =>
                {
                    hd.Cell().BorderBottom(1).Padding(3).Text("Раздел, група, статия").SemiBold();
                    hd.Cell().BorderBottom(1).Padding(3).AlignRight().Text($"{year} г.").SemiBold();
                    hd.Cell().BorderBottom(1).Padding(3).AlignRight().Text($"{year - 1} г.").SemiBold();
                });
                foreach (var l in lines)
                {
                    var cell = t.Cell().BorderBottom(0.3f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(3).PaddingLeft(4 + l.Level * 12);
                    var text = cell.Text(l.Title);
                    if (l.IsTotal) text.SemiBold();
                    foreach (var v in new[] { l.Current, l.Previous })
                    {
                        var vt = t.Cell().BorderBottom(0.3f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignRight().Text(v.ToString("N2"));
                        if (l.IsTotal) vt.SemiBold();
                    }
                }
            });
            page.Footer().Row(r =>
            {
                r.RelativeItem().Text($"Съставител: {preparedBy ?? "................"}");
                r.RelativeItem().AlignRight().Text($"Управител: {(string.IsNullOrWhiteSpace(company.Manager) ? "................" : company.Manager)}");
            });
        });
}
