namespace TicketUp.Exports;

/// <summary>Notes who exported what. The Auditing module writes it to the audit trail.</summary>
public interface IExportLog
{
    Task RecordAsync(string exportName, string format, string? about, CancellationToken ct);
}
