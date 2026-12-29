using SpreadCheetah;
using SpreadCheetah.Styling;
using SpreadCheetah.Worksheets;
using TicketUp.SharedKernel;

namespace TicketUp.Exports;

internal static class ExcelWriter
{
    private const int MaxSheetName = 31;

    public static async Task WriteAsync<T>(
        Stream stream, ExportTable<T> table, IAsyncEnumerable<T> rows, LocalTime time, CancellationToken ct)
    {
        await using var safeStream = new NoBlockingStream(stream);
        await using var sheet = await Spreadsheet.CreateNewAsync(safeStream, cancellationToken: ct);

        var header = sheet.AddStyle(new Style { Font = { Bold = true } });
        var whole = sheet.AddStyle(new Style { Format = NumberFormat.Custom("#,##0") });
        var cents = sheet.AddStyle(new Style { Format = NumberFormat.Custom("#,##0.00") });
        var day = sheet.AddStyle(new Style { Format = NumberFormat.Custom("yyyy-mm-dd") });
        var moment = sheet.AddStyle(new Style { Format = NumberFormat.Custom("yyyy-mm-dd hh:mm") });

        var options = new WorksheetOptions { FrozenRows = 1 };
        for (var i = 0; i < table.Columns.Count; i++) options.Column(i + 1).Width = 14 * table.Columns[i].Width + 4;

        await sheet.StartWorksheetAsync(table.Name[..Math.Min(table.Name.Length, MaxSheetName)], options, ct);
        await sheet.AddHeaderRowAsync(table.Columns.Select(c => c.Title).ToArray(), header, ct);

        var cells = new Cell[table.Columns.Count];
        await foreach (var row in rows.WithCancellation(ct))
        {
            for (var i = 0; i < cells.Length; i++)
            {
                // Text cells are always plain text here, so "=1+1" stays as typed.
                cells[i] = table.Columns[i].Value(row) switch
                {
                    null => new Cell((string?)null),
                    long n => new Cell(n, whole),
                    int n => new Cell(n, whole),
                    decimal n => new Cell(n, decimal.IsInteger(n) ? whole : cents),
                    DateOnly d => new Cell(d.ToDateTime(TimeOnly.MinValue), day),
                    DateTime d => new Cell(time.ToLocal(d), moment),
                    var other => new Cell(other.ToString())
                };
            }
            await sheet.AddRowAsync(cells, ct);
        }
        await sheet.FinishAsync(ct);
    }
}
