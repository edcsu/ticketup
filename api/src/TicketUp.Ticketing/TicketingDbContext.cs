using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Ticketing;

internal sealed class TicketingDbContext(DbContextOptions<TicketingDbContext> options) : ModuleDbContext(options, "ticketing")
{
    public DbSet<EventSales> EventSales => Set<EventSales>();
    public DbSet<TicketType> TicketTypes => Set<TicketType>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<WaitingEntry> Waiting => Set<WaitingEntry>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<EventSales>(b =>
        {
            b.ToTable("event_sales");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Currency).HasMaxLength(3);
            b.HasIndex(x => x.EventId).IsUnique();
        });
        model.Entity<TicketType>(b =>
        {
            b.ToTable("ticket_types");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(80);
            b.Property(x => x.Description).HasMaxLength(500);
            b.HasIndex(x => x.EventId);
        });
        model.Entity<Order>(b =>
        {
            b.ToTable("orders");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Reference).HasMaxLength(20);
            b.Property(x => x.BuyerName).HasMaxLength(100);
            b.Property(x => x.BuyerEmail).HasMaxLength(256);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.PromoCode).HasMaxLength(30);
            b.Ignore(x => x.Total);
            b.HasIndex(x => x.Reference).IsUnique();
            b.HasIndex(x => x.BuyerId);
            b.HasIndex(x => x.HoldExpiresAtUtc).HasFilter("status = 'Held'");
            // One open hold per person per event.
            b.HasIndex(x => new { x.EventId, x.BuyerId }).IsUnique().HasFilter("status = 'Held'").HasDatabaseName("ix_orders_one_hold");
            b.HasIndex(x => new { x.EventId, x.Status });
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.OrderId);
            b.HasMany(x => x.Tickets).WithOne().HasForeignKey(x => x.OrderId);
        });
        model.Entity<OrderLine>(b =>
        {
            b.ToTable("order_lines");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.TypeName).HasMaxLength(80);
            b.HasIndex(x => x.TicketTypeId);
        });
        model.Entity<Ticket>(b =>
        {
            b.ToTable("tickets");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.TypeName).HasMaxLength(80);
            b.Property(x => x.HolderName).HasMaxLength(100);
            b.Property(x => x.HolderEmail).HasMaxLength(256);
            b.Property(x => x.Code).HasMaxLength(32);
            b.HasIndex(x => x.Code).IsUnique();
            b.HasIndex(x => x.HolderId);
            b.HasIndex(x => new { x.EventId, x.Status });
        });
        model.Entity<WaitingEntry>(b =>
        {
            b.ToTable("waiting_entries");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new { x.TicketTypeId, x.UserId }).IsUnique().HasFilter("status = 'Waiting'");
            b.HasIndex(x => new { x.EventId, x.Status });
            b.HasIndex(x => x.OrderId);
        });
    }
}
