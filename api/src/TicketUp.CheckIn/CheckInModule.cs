using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel.Data;

namespace TicketUp.CheckIn;

public enum ScanResult { Valid, AlreadyUsed, Refunded, WrongEvent, NotFound, Undone }

/// <summary>One line in the gate's log. Every try is kept, not only the good ones.</summary>
internal sealed class Scan
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EventId { get; set; }
    public Guid? TicketId { get; set; }
    public ScanResult Result { get; set; }
    public string? HolderName { get; set; }
    public string? TypeName { get; set; }
    public required string Gate { get; set; }
    public Guid ById { get; set; }
    public DateTime AtUtc { get; set; }
}

internal sealed class CheckInDbContext(DbContextOptions<CheckInDbContext> options) : ModuleDbContext(options, "checkin")
{
    public DbSet<Scan> Scans => Set<Scan>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<Scan>(b =>
        {
            b.ToTable("scans");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.HolderName).HasMaxLength(100);
            b.Property(x => x.TypeName).HasMaxLength(80);
            b.Property(x => x.Gate).HasMaxLength(50);
            b.HasIndex(x => new { x.EventId, x.AtUtc });
            b.HasIndex(x => x.TicketId);
        });
    }
}

public static class CheckInModule
{
    public static IServiceCollection AddCheckInModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
        => services.AddModule<CheckInDbContext>(config, registry, "checkin");
}
