using CsvHelper;
using TicketUp.SharedKernel;

namespace TicketUp.Exports;

internal static class CsvFileWriter
{
    private const int FlushEvery = 200;

    private static readonly CsvWriterOptions Options = new()
    {
        // Stops text like "=1+1" from running as a formula in Excel.
        Injection = CsvInjection.Escape,
        // Helps Excel read names with accents.
        WriteByteOrderMark = true
    };

    public static async Task WriteAsync<T>(
        Stream stream, ExportTable<T> table, IAsyncEnumerable<T> rows, LocalTime time, CancellationToken ct)
    {
        await using var csv = CsvWriter.Create(stream, Options, leaveOpen: true);
        foreach (var column in table.Columns) csv.WriteField(column.Title);
        await csv.EndRecordAsync(ct);

        var count = 0;
        await foreach (var row in rows.WithCancellation(ct))
        {
            foreach (var column in table.Columns)
            {
                switch (column.Value(row))
                {
                    case null: csv.WriteField(""); break;
                    case long n: csv.WriteField(n, default); break;
                    case int n: csv.WriteField(n, default); break;
                    case decimal n: csv.WriteField(n, default); break;
                    case DateOnly d: csv.WriteField(d, "yyyy-MM-dd"); break;
                    case DateTime d: csv.WriteField(time.ToLocal(d), "yyyy-MM-dd HH:mm"); break;
                    case var other: csv.WriteField(other.ToString()); break;
                }
            }
            await csv.EndRecordAsync(ct);
            if (++count % FlushEvery == 0) await csv.FlushAsync(ct);
        }
        await csv.FlushAsync(ct);
    }
}
