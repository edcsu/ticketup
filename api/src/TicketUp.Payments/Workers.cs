using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TicketUp.Payments.Contracts;
using TicketUp.Payments.Providers;

namespace TicketUp.Payments;

/// <summary>Checks open payments until they finish. Callbacks can get lost, so we never depend on them.</summary>
internal sealed class PaymentWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<PaymentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromMilliseconds(config.GetValue("Payments:PollMilliseconds", 2000));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                List<Guid> due;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
                    var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
                    due = await db.Payments.Where(p => (p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Abandoned) && p.NextCheckAtUtc <= now)
                        .OrderBy(p => p.NextCheckAtUtc).Select(p => p.Id).Take(50).ToListAsync(stop);
                }
                foreach (var id in due)
                {
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<PaymentChecker>().CheckAsync(id, stop);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Could not check payment {PaymentId}. It will be tried again.", id);
                        await PutOffAsync(id, stop);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "The payment worker hit a problem. It will try again."); }

            try { await Task.Delay(pause, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>So one broken payment doesn't hold up the others.</summary>
    private async Task PutOffAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var later = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime.AddMinutes(1);
        // Skips the audit trail, which is fine: this column is only for scheduling.
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Payments.Where(p => p.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.NextCheckAtUtc, later), ct);
    }
}

/// <summary>Sends refunds, one at a time, with retries. Ones that can't go through wait for an admin.</summary>
internal sealed class RefundWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<RefundWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 6;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromMilliseconds(config.GetValue("Payments:PollMilliseconds", 2000));
        while (!stop.IsCancellationRequested)
        {
            try { while (await SendNextAsync(stop)) { } }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "The refund worker hit a problem. It will try again."); }

            try { await Task.Delay(pause, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<bool> SendNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var providers = scope.ServiceProvider.GetRequiredService<ProviderList>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        // The row stays locked while we talk to the provider, so an admin can't mark it paid by hand at the same moment.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var refund = await db.Refunds.FromSql($"""
            select * from payments.refunds where status in ('Pending', 'Sent') and next_attempt_at_utc <= {now}
            order by next_attempt_at_utc limit 1 for update skip locked
            """).FirstOrDefaultAsync(ct);
        if (refund is null) return false;

        var payment = await db.Payments.SingleAsync(p => p.Id == refund.PaymentId, ct);
        RefundAnswer answer;
        try
        {
            var provider = providers.Get(payment.Provider);
            answer = refund.Status == RefundStatus.Sent ? await provider.GetRefundStatusAsync(refund, payment, ct) : await provider.RefundAsync(refund, payment, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Refund {RefundId} failed.", refund.Id);
            answer = new RefundAnswer(MoneyState.Failed, Problem: ex.Message);
        }

        refund.ProviderReference = answer.Reference ?? refund.ProviderReference;
        refund.Problem = answer.Problem?[..Math.Min(answer.Problem.Length, 500)];
        switch (answer.State)
        {
            case MoneyState.Succeeded:
                refund.Finish(now);
                break;
            case MoneyState.Pending:
                refund.Status = RefundStatus.Sent;
                refund.NextAttemptAtUtc = now.AddMinutes(1);
                break;
            default:
                refund.Attempts++;
                refund.NextAttemptAtUtc = now.AddMinutes(Math.Pow(2, refund.Attempts));
                if (!answer.CanRetry || refund.Attempts >= MaxAttempts) refund.Status = RefundStatus.NeedsAttention;
                break;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}

internal static class RefundExtensions
{
    public static void Finish(this Refund refund, DateTime now)
    {
        refund.Status = RefundStatus.Done;
        refund.DoneAtUtc = now;
        refund.Raise(new RefundFinished(refund.Id, refund.OrderId, refund.TicketIds, refund.Amount, refund.Currency));
    }
}
