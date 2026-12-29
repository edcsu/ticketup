using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TicketUp.SharedKernel.Outbox;

/// <summary>Finds an event's .NET type from the name stored in the outbox.</summary>
public sealed class EventTypes(IEnumerable<System.Reflection.Assembly> assemblies)
{
    private readonly Dictionary<string, Type> _types = assemblies
        .SelectMany(a => a.GetTypes())
        .Where(t => t is { IsAbstract: false } && t.IsAssignableTo(typeof(IntegrationEvent)))
        .DistinctBy(t => t.FullName)
        .ToDictionary(t => t.FullName!);

    public Type Find(string name) => _types.TryGetValue(name, out var type)
        ? type
        : throw new InvalidOperationException($"Unknown event type '{name}'.");
}

/// <summary>Sends one module's stored events. Each module gets its own worker.</summary>
public sealed class OutboxWorker<TContext>(
    IServiceScopeFactory scopes, EventTypes types, IConfiguration config, ILogger<OutboxWorker<TContext>> logger)
    : BackgroundService where TContext : DbContext
{
    private const int BatchSize = 20;
    private const int MaxAttempts = 10;
    private DateTimeOffset _nextCleanup = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromMilliseconds(config.GetValue("Outbox:PollMilliseconds", 1000));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // Keep going while there is a full batch waiting, then rest.
                while (await SendBatchAsync(stop) == BatchSize) { }
                await CleanUpAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox worker for {Context} hit a problem. It will try again.", typeof(TContext).Name);
            }

            try { await Task.Delay(pause, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<int> SendBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow().UtcDateTime;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // SKIP LOCKED lets several workers share the table without sending the same row at once.
        var table = OutboxTableName(db);
#pragma warning disable EF1002 // The table name comes from our own model, not from users.
        var batch = await db.Set<OutboxMessage>().FromSqlRaw($$"""
            select * from {{table}}
            where processed_at_utc is null and not parked and next_attempt_at_utc <= {0}
            order by id
            limit {1}
            for update skip locked
            """, now, BatchSize).ToListAsync(ct);
#pragma warning restore EF1002

        foreach (var message in batch)
        {
            try
            {
                var type = types.Find(message.Type);
                var e = (INotification)JsonSerializer.Deserialize(message.Payload, type)!;

                // A fresh scope, so handlers never share our transaction or our tracked rows.
                await using var handlerScope = scopes.CreateAsyncScope();
                await handlerScope.ServiceProvider.GetRequiredService<IPublisher>().Publish(e, ct);

                message.ProcessedAtUtc = clock.GetUtcNow().UtcDateTime;
                message.Error = null;
                if (e is ISensitiveEvent) message.Payload = "{}";
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                message.Attempts++;
                message.Error = ex.ToString()[..Math.Min(ex.ToString().Length, 2000)];
                message.Parked = message.Attempts >= MaxAttempts;
                message.NextAttemptAtUtc = now.AddSeconds(Math.Min(Math.Pow(2, message.Attempts), 600));
                logger.LogError(ex, "Event {Type} {Id} failed on attempt {Attempt}. Parked: {Parked}",
                    message.Type, message.Id, message.Attempts, message.Parked);
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }

    private async Task CleanUpAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow < _nextCleanup) return;
        _nextCleanup = DateTimeOffset.UtcNow.AddDays(1);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var old = DateTime.UtcNow.AddDays(-14);
        await db.Set<OutboxMessage>().Where(m => m.ProcessedAtUtc < old).ExecuteDeleteAsync(ct);
        // Inbox rows are kept longer, so a late repeat is still recognised.
        await db.Set<InboxMessage>().Where(m => m.ProcessedAtUtc < old.AddDays(-30)).ExecuteDeleteAsync(ct);
    }

    private static string OutboxTableName(TContext db)
    {
        var entity = db.Model.FindEntityType(typeof(OutboxMessage))!;
        return $"\"{entity.GetSchema()}\".\"{entity.GetTableName()}\"";
    }
}
