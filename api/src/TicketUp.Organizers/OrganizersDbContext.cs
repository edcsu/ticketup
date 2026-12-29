using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Organizers;

internal sealed class OrganizersDbContext(DbContextOptions<OrganizersDbContext> options) : ModuleDbContext(options, "organizers")
{
    public DbSet<Organizer> Organizers => Set<Organizer>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Invite> Invites => Set<Invite>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<Organizer>(b =>
        {
            b.ToTable("organizers");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.ContactEmail).HasMaxLength(256);
        });
        model.Entity<Member>(b =>
        {
            b.ToTable("members");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new { x.OrganizerId, x.UserId }).IsUnique();
            b.HasIndex(x => x.UserId);
            b.HasOne<Organizer>().WithMany().HasForeignKey(x => x.OrganizerId);
        });
        model.Entity<Invite>(b =>
        {
            b.ToTable("invites");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Email).HasMaxLength(256);
            b.Property(x => x.TokenHash).HasMaxLength(64);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasOne<Organizer>().WithMany().HasForeignKey(x => x.OrganizerId);
        });
    }

    /// <summary>Lets one team change happen at a time, so a team can't end up without an owner.</summary>
    public Task LockTeamAsync(Guid organizerId, CancellationToken ct)
        => Database.ExecuteSqlAsync($"select 1 from organizers.organizers where id = {organizerId} for update", ct);
}
