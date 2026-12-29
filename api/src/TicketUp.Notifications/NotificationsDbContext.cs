using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Notifications;

internal sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : ModuleDbContext(options, "notifications")
{
    public DbSet<Message> Messages => Set<Message>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<Message>(b =>
        {
            b.ToTable("messages");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.To).HasMaxLength(256);
            b.Property(x => x.Subject).HasMaxLength(200);
            b.Property(x => x.Error).HasMaxLength(1000);
            b.HasIndex(x => x.NextAttemptAtUtc).HasFilter("status = 'Pending'");
        });
    }
}
