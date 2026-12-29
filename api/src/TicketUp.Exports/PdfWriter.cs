using System.Drawing;
using System.Globalization;
using NetPdf.Fluent;
using NetPdf.Layout;
using TicketUp.SharedKernel;

namespace TicketUp.Exports;

internal static class PdfWriter
{
    private const int MaxPortraitColumns = 5;
    private static readonly Color Muted = Color.FromArgb(100, 116, 139);
    private static readonly Color Line = Color.FromArgb(226, 232, 240);
    private static readonly Color HeaderFill = Color.FromArgb(241, 245, 249);

    public static byte[] Write<T>(ExportTable<T> table, IReadOnlyList<T> rows, LocalTime time, DateTime nowUtc)
    {
        var a4 = PageSizes.A4;
        var wide = table.Columns.Count > MaxPortraitColumns;

        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(wide ? a4.Height : a4.Width, wide ? a4.Width : a4.Height).Margin(36);
            page.Header(h => h.Column(c =>
            {
                c.Item().Text(table.Title, new TextStyle { FontSize = 16, Bold = true });
                var made = $"Made {time.ToLocal(nowUtc):d MMM yyyy HH:mm}. {rows.Count:N0} rows.";
                c.Item().Text(table.Subtitle is null ? made : $"{table.Subtitle}. {made}", new TextStyle { FontSize = 9, Color = Muted });
                c.Item().Height(10);
            }));
            page.Content(content => content.Table(t =>
            {
                t.ColumnsDefinition(c => { foreach (var column in table.Columns) c.RelativeColumn(column.Width); });
                t.Header(h =>
                {
                    foreach (var column in table.Columns)
                        h.Cell().Element().Background(HeaderFill, 0).Padding(4).Text(column.Title, new TextStyle { FontSize = 8, Bold = true });
                });
                foreach (var row in rows)
                {
                    foreach (var column in table.Columns)
                    {
                        var value = column.Value(row);
                        var cell = t.Cell().Element().Border(0, 0, 0, 0.5, Line).Padding(4);
                        if (value is long or int or decimal) cell = cell.AlignRight();
                        cell.Text(Show(value, time), new TextStyle { FontSize = 8 });
                    }
                }
            }));
            page.Footer(f => f.AlignCenter().PageNumber("Page {number} of {total}", new TextStyle { FontSize = 8, Color = Muted }));
        })).ToBytes();
    }

    private static string Show(object? value, LocalTime time) => value switch
    {
        null => "",
        long n => n.ToString("N0", CultureInfo.InvariantCulture),
        int n => n.ToString("N0", CultureInfo.InvariantCulture),
        decimal n => n.ToString(decimal.IsInteger(n) ? "N0" : "N2", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
        DateTime d => time.ToLocal(d).ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
