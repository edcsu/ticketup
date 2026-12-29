using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Events;

internal sealed class EventsDbContext(DbContextOptions<EventsDbContext> options) : ModuleDbContext(options, "events")
{
    public DbSet<Event> Events => Set<Event>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<Event>(b =>
        {
            b.ToTable("events");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(150);
            b.Property(x => x.Description).HasMaxLength(5000);
            b.Property(x => x.Venue).HasMaxLength(200);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.HasIndex(x => new { x.Status, x.StartsAtUtc });
            b.HasIndex(x => x.OrganizerId);
        });
    }
}
