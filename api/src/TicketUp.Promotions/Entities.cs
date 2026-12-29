using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Promotions;

public enum DiscountKind { Percent, Amount }

internal sealed class PromoCode : Entity
{
    public Guid EventId { get; set; }
    public required string Code { get; set; }
    public DiscountKind Kind { get; set; }

    /// <summary>A percentage from 1 to 100, or an amount off the whole order in the smallest unit.</summary>
    public long Value { get; set; }
    public DateTime? StartsAtUtc { get; set; }
    public DateTime? EndsAtUtc { get; set; }
    public int? MaxUses { get; set; }
    public int? MaxUsesPerPerson { get; set; }

    /// <summary>Empty means every ticket type.</summary>
    public List<Guid> TicketTypeIds { get; set; } = [];
    public bool Active { get; set; } = true;
}

internal enum UseStatus { Reserved, Used, Released }

/// <summary>One order using one code.</summary>
internal sealed class PromoUse : Entity
{
    public Guid PromoCodeId { get; set; }
    public Guid OrderId { get; set; }
    public Guid UserId { get; set; }
    public UseStatus Status { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

internal sealed class Guest : Entity
{
    public Guid EventId { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    public Guid TicketTypeId { get; set; }
    public required string TypeName { get; set; }
    public int Quantity { get; set; }
    public Guid OrderId { get; set; }
}

internal sealed class PromotionsDbContext(DbContextOptions<PromotionsDbContext> options) : ModuleDbContext(options, "promotions")
{
    public DbSet<PromoCode> Codes => Set<PromoCode>();
    public DbSet<PromoUse> Uses => Set<PromoUse>();
    public DbSet<Guest> Guests => Set<Guest>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<PromoCode>(b =>
        {
            b.ToTable("promo_codes");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Code).HasMaxLength(30);
            b.HasIndex(x => new { x.EventId, x.Code }).IsUnique();
        });
        model.Entity<PromoUse>(b =>
        {
            b.ToTable("promo_uses");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => x.OrderId).IsUnique();
            b.HasIndex(x => new { x.PromoCodeId, x.Status });
            b.HasOne<PromoCode>().WithMany().HasForeignKey(x => x.PromoCodeId);
        });
        model.Entity<Guest>(b =>
        {
            b.ToTable("guests");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.Email).HasMaxLength(256);
            b.Property(x => x.TypeName).HasMaxLength(80);
            b.HasIndex(x => x.EventId);
        });
    }
}
