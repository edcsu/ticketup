using TicketUp.Exports;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;

namespace TicketUp.Auditing;

internal sealed class ExportLog(AuditingDbContext db, ICurrentUser user, TimeProvider clock) : IExportLog
{
    public async Task RecordAsync(string exportName, string format, string? about, CancellationToken ct)
    {
        db.Trails.Add(new AuditTrail
        {
            EntityName = exportName,
            PrimaryKey = about,
            TrailType = TrailType.Export,
            UserId = user.Id,
            DateUtc = clock.GetUtcNow().UtcDateTime,
            NewValues = { ["format"] = format }
        });
        await db.SaveChangesAsync(ct);
    }
}
