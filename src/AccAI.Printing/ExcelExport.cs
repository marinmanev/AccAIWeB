using System.Reflection;
using ClosedXML.Excel;

namespace AccAI.Printing;

/// <summary>Writes any list of records to an .xlsx sheet with a bold header row, number formats and a totals row.</summary>
public static class ExcelExport
{
    public sealed record Column(string Header, string Property);

    public static byte[] Write<T>(string title, IEnumerable<T> rows, IReadOnlyList<Column>? columns = null)
    {
        var props = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).ToDictionary(p => p.Name);
        columns ??= props.Values.Select(p => new Column(p.Name, p.Name)).ToList();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(SheetName(title));
        ws.Cell(1, 1).Value = title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;

        const int headerRow = 3;
        for (int c = 0; c < columns.Count; c++)
        {
            var cell = ws.Cell(headerRow, c + 1);
            cell.Value = columns[c].Header;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EEEEEE");
        }

        int r = headerRow + 1;
        var list = rows.ToList();
        foreach (var row in list)
        {
            for (int c = 0; c < columns.Count; c++)
                SetValue(ws.Cell(r, c + 1), props.TryGetValue(columns[c].Property, out var p) ? p.GetValue(row) : null);
            r++;
        }

        // Totals for money columns.
        if (list.Count > 0)
        {
            ws.Cell(r, 1).Value = "Общо";
            ws.Cell(r, 1).Style.Font.Bold = true;
            for (int c = 0; c < columns.Count; c++)
            {
                if (!props.TryGetValue(columns[c].Property, out var p) || p.PropertyType != typeof(decimal) || c == 0) continue;
                var cell = ws.Cell(r, c + 1);
                cell.FormulaA1 = $"SUM({ws.Cell(headerRow + 1, c + 1).Address}:{ws.Cell(r - 1, c + 1).Address})";
                cell.Style.Font.Bold = true;
                cell.Style.NumberFormat.Format = "#,##0.00";
            }
        }

        ws.SheetView.FreezeRows(headerRow);
        ws.Columns().AdjustToContents(headerRow, r, 8, 60);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void SetValue(IXLCell cell, object? v)
    {
        switch (v)
        {
            case null: break;
            case decimal d: cell.Value = d; cell.Style.NumberFormat.Format = "#,##0.00"; break;
            case int i: cell.Value = i; break;
            case long l: cell.Value = l; break;
            case bool b: cell.Value = b ? "да" : ""; break;
            case DateOnly date: cell.Value = date.ToDateTime(TimeOnly.MinValue); cell.Style.DateFormat.Format = "dd.MM.yyyy"; break;
            case DateTime dt: cell.Value = dt; cell.Style.DateFormat.Format = "dd.MM.yyyy"; break;
            default: cell.Value = v.ToString(); break;
        }
    }

    private static string SheetName(string title)
    {
        var clean = new string(title.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
        return clean.Length > 31 ? clean[..31] : clean.Length == 0 ? "Справка" : clean;
    }
}
