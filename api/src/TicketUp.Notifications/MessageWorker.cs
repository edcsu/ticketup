using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TicketUp.Notifications;

/// <summary>Sends waiting messages and tries failed ones again, with longer and longer waits.</summary>
internal sealed class MessageWorker(
    IServiceScopeFactory scopes, IEnumerable<IMessageSender> senders, TimeProvider clock, IConfiguration config, ILogger<MessageWorker> logger)
    : BackgroundService
{
    private const int MaxAttempts = 6;
    private readonly Dictionary<Channel, IMessageSender> _senders = senders.ToDictionary(s => s.Channel);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromMilliseconds(config.GetValue("Outbox:PollMilliseconds", 1000));
        while (!stop.IsCancellationRequested)
        {
            try { while (await SendNextAsync(stop)) { } }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "The message worker hit a problem. It will try again."); }

            try { await Task.Delay(pause, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<bool> SendNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var message = await db.Messages.FromSql($"""
            select * from notifications.messages
            where status = 'Pending' and next_attempt_at_utc <= {now}
            order by id limit 1 for update skip locked
            """).FirstOrDefaultAsync(ct);
        if (message is null) return false;

        var sender = _senders[message.Channel];
        message.Attempts++;
        try
        {
            await sender.SendAsync(message, ct);
            message.Status = MessageStatus.Sent;
            message.SentAtUtc = now;
            message.Error = null;
            if (message.Sensitive && !sender.IsMock) message.Body = "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            message.Error = ex.Message[..Math.Min(ex.Message.Length, 1000)];
            message.Status = message.Attempts >= MaxAttempts ? MessageStatus.Failed : MessageStatus.Pending;
            message.NextAttemptAtUtc = now.AddMinutes(Math.Pow(3, message.Attempts - 1));
            logger.LogWarning(ex, "{Channel} message {Id} failed on attempt {Attempt}", message.Channel, message.Id, message.Attempts);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
