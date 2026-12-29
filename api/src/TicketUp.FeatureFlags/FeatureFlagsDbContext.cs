using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel.Data;

namespace TicketUp.FeatureFlags;

internal sealed class FeatureFlagsDbContext(DbContextOptions<FeatureFlagsDbContext> options) : ModuleDbContext(options, "features")
{
    public DbSet<FeatureFlag> Flags => Set<FeatureFlag>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<FeatureFlag>(b =>
        {
            b.ToTable("flags");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(100);
            b.HasIndex(x => x.Name).IsUnique();
        });
    }
}
