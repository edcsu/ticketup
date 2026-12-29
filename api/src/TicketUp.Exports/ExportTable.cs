namespace TicketUp.Exports;

/// <summary>
/// One column. Values can be text, whole numbers, decimals, dates or times.
/// UTC times are shown in local time. Width only matters for PDF.
/// </summary>
public sealed record ExportColumn<T>(string Title, Func<T, object?> Value, double Width = 1);

/// <summary>Lists an export's columns once. All three formats use the same list.</summary>
public sealed record ExportTable<T>(string Name, string Title, IReadOnlyList<ExportColumn<T>> Columns)
{
    public string? Subtitle { get; init; }
}
