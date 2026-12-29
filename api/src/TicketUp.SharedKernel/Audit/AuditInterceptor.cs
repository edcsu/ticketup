using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TicketUp.SharedKernel.Audit;

/// <summary>
/// Fills in the created/updated columns and adds an audit row for every change.
/// It runs just before saving, so the change and its audit row commit together.
/// </summary>
public sealed class AuditInterceptor(ICurrentUser currentUser, TimeProvider clock) : SaveChangesInterceptor
{
    // Identity's own columns can't carry our attributes, so they are listed here.
    private static readonly HashSet<string> AlwaysIgnored = ["PasswordHash", "SecurityStamp", "ConcurrencyStamp"];
    private static readonly HashSet<string> AlwaysMasked = ["PhoneNumber"];

    private static readonly HashSet<string> AuditColumns =
        [nameof(IAuditableEntity.CreatedAtUtc), nameof(IAuditableEntity.UpdatedAtUtc), nameof(IAuditableEntity.CreatedBy), nameof(IAuditableEntity.UpdatedBy)];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        AddTrails(eventData.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        AddTrails(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    private void AddTrails(DbContext db)
    {
        db.ChangeTracker.DetectChanges();
        var now = clock.GetUtcNow().UtcDateTime;
        var who = currentUser.Id?.ToString() ?? "system";

        var changed = db.ChangeTracker.Entries<IAuditableEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        foreach (var entry in changed)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAtUtc = now;
                entry.Entity.CreatedBy = who;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAtUtc = now;
                entry.Entity.UpdatedBy = who;
            }

            var trail = CreateTrail(entry, now);
            if (trail is not null) db.Set<AuditTrail>().Add(trail);
        }
    }

    private AuditTrail? CreateTrail(EntityEntry entry, DateTime now)
    {
        var trail = new AuditTrail
        {
            EntityName = entry.Metadata.ClrType.Name,
            UserId = currentUser.Id,
            DateUtc = now,
            TrailType = entry.State switch
            {
                EntityState.Added => TrailType.Create,
                EntityState.Deleted => TrailType.Delete,
                _ => TrailType.Update
            }
        };

        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (property.Metadata.IsPrimaryKey())
            {
                trail.PrimaryKey = property.CurrentValue?.ToString();
                continue;
            }

            var info = property.Metadata.PropertyInfo;
            if (AuditColumns.Contains(name) || AlwaysIgnored.Contains(name) || info?.GetCustomAttribute<AuditIgnoreAttribute>() is not null)
                continue;

            var mask = AlwaysMasked.Contains(name) || info?.GetCustomAttribute<AuditMaskAttribute>() is not null;
            object? Show(object? value) => mask ? Mask(value) : value is Enum ? value.ToString() : value;

            switch (entry.State)
            {
                case EntityState.Added:
                    trail.NewValues[name] = Show(property.CurrentValue);
                    break;
                case EntityState.Deleted:
                    trail.OldValues[name] = Show(property.OriginalValue);
                    break;
                case EntityState.Modified when property.IsModified && !Equals(property.OriginalValue, property.CurrentValue):
                    trail.ChangedColumns.Add(name);
                    trail.OldValues[name] = Show(property.OriginalValue);
                    trail.NewValues[name] = Show(property.CurrentValue);
                    break;
            }
        }

        // An "update" where nothing we track changed is just noise.
        return trail.TrailType == TrailType.Update && trail.ChangedColumns.Count == 0 ? null : trail;
    }

    public static string? Mask(object? value)
    {
        var text = value?.ToString();
        if (string.IsNullOrEmpty(text)) return text;
        return text.Length <= 3 ? "***" : "***" + text[^3..];
    }
}
