using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Auditing;

/// <summary>Owns the audit table that every module writes to.</summary>
internal sealed class AuditingDbContext(DbContextOptions<AuditingDbContext> options) : ModuleDbContext(options, "audit")
{
    public DbSet<AuditTrail> Trails => Set<AuditTrail>();

    protected override void OnModelCreating(ModelBuilder model) => model.AddSharedTables("audit", ownsAuditTable: true);
}
