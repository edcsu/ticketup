using MediatR;
using Microsoft.EntityFrameworkCore;

namespace TicketUp.SharedKernel.Outbox;

/// <summary>
/// Base for handlers of integration events. It runs the work once per event:
/// the "done" note is saved in the same transaction as the handler's own changes.
/// </summary>
public abstract class InboxHandler<TEvent, TContext>(TContext db) : INotificationHandler<TEvent>
    where TEvent : IntegrationEvent
    where TContext : DbContext
{
    protected TContext Db { get; } = db;

    public async Task Handle(TEvent e, CancellationToken ct)
    {
        // Another handler in this scope may have failed and left changes behind.
        Db.ChangeTracker.Clear();
        var name = GetType().Name;

        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        if (await Db.Set<InboxMessage>().AnyAsync(m => m.MessageId == e.MessageId && m.Handler == name, ct)) return;

        await HandleAsync(e, ct);

        Db.Set<InboxMessage>().Add(new InboxMessage { MessageId = e.MessageId, Handler = name, ProcessedAtUtc = DateTime.UtcNow });
        await Db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await AfterCommitAsync(e, ct);
    }

    protected abstract Task HandleAsync(TEvent e, CancellationToken ct);

    /// <summary>For things like live updates that should only happen once the data is really saved.</summary>
    protected virtual Task AfterCommitAsync(TEvent e, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Runs every handler even if one fails, one at a time, then reports all failures together.</summary>
public sealed class RunAllPublisher : INotificationPublisher
{
    public async Task Publish(IEnumerable<NotificationHandlerExecutor> handlers, INotification notification, CancellationToken ct)
    {
        List<Exception> failures = [];
        foreach (var handler in handlers)
        {
            try { await handler.HandlerCallback(notification, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { failures.Add(ex); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }
}
