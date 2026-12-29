using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TicketUp.SharedKernel.Outbox;

/// <summary>Moves events raised by entities into the outbox table, in the same save as the change.</summary>
public sealed class OutboxInterceptor(TimeProvider clock) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        StoreEvents(eventData.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        StoreEvents(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    private void StoreEvents(DbContext db)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        foreach (var entity in db.ChangeTracker.Entries<IRaiseEvents>().Select(e => e.Entity).ToList())
        {
            foreach (var e in entity.PendingEvents)
            {
                db.Set<OutboxMessage>().Add(new OutboxMessage
                {
                    Id = e.MessageId,
                    Type = e.GetType().FullName!,
                    Payload = JsonSerializer.Serialize(e, e.GetType()),
                    OccurredAtUtc = now,
                    NextAttemptAtUtc = now
                });
            }
            entity.ClearEvents();
        }
    }
}
