using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel.Data;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Reporting;

/// <summary>Totals for one ticket type on one local day. Refunds count on the day they were asked for.</summary>
internal sealed class DailySales
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EventId { get; set; }
    public Guid TicketTypeId { get; set; }
    public string TypeName { get; set; } = "";
    public DateOnly Day { get; set; }
    public SalesChannel Channel { get; set; }
    public required string Currency { get; set; }
    public int Sold { get; set; }
    public int Refunded { get; set; }
    public long Gross { get; set; }
    public long Discount { get; set; }
    public long RefundTotal { get; set; }
}

/// <summary>Our fees per event and day. A returned fee makes it smaller.</summary>
internal sealed class DailyFees
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EventId { get; set; }
    public DateOnly Day { get; set; }
    public required string Currency { get; set; }
    public long Amount { get; set; }
}

internal sealed class PromoTotals
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EventId { get; set; }
    public required string Code { get; set; }
    public required string Currency { get; set; }
    public int Orders { get; set; }
    public long Discount { get; set; }
}

/// <summary>Our own copy of event names, so reports never read another module's tables.</summary>
internal sealed class ReportedEvent
{
    public Guid Id { get; set; }
    public Guid OrganizerId { get; set; }
    public required string Name { get; set; }
    public DateTime StartsAtUtc { get; set; }
}

internal sealed class ReportingDbContext(DbContextOptions<ReportingDbContext> options) : ModuleDbContext(options, "reporting")
{
    public DbSet<DailySales> Sales => Set<DailySales>();
    public DbSet<DailyFees> Fees => Set<DailyFees>();
    public DbSet<PromoTotals> Promos => Set<PromoTotals>();
    public DbSet<ReportedEvent> Events => Set<ReportedEvent>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<DailySales>(b =>
        {
            b.ToTable("daily_sales");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.TypeName).HasMaxLength(80);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.HasIndex(x => new { x.EventId, x.TicketTypeId, x.Day, x.Channel, x.Currency }).IsUnique();
            b.HasIndex(x => x.Day);
        });
        model.Entity<DailyFees>(b =>
        {
            b.ToTable("daily_fees");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Currency).HasMaxLength(3);
            b.HasIndex(x => new { x.EventId, x.Day, x.Currency }).IsUnique();
        });
        model.Entity<PromoTotals>(b =>
        {
            b.ToTable("promo_totals");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Code).HasMaxLength(30);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.HasIndex(x => new { x.EventId, x.Code, x.Currency }).IsUnique();
        });
        model.Entity<ReportedEvent>(b =>
        {
            b.ToTable("events");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(150);
            b.HasIndex(x => x.OrganizerId);
        });
    }
}

public static class ReportingModule
{
    public static IServiceCollection AddReportingModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
        => services.AddModule<ReportingDbContext>(config, registry, "reporting").AddScoped<Reports>();
}
