using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TicketUp.SharedKernel;

namespace TicketUp.Ticketing;

/// <summary>Every few seconds: ends old holds and offers the seats to people waiting. It works from the database, so restarts are safe.</summary>
internal sealed class HoldSweeper(IServiceScopeFactory scopes, ILiveUpdates live, IConfiguration config, ILogger<HoldSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromMilliseconds(config.GetValue("Ticketing:SweepMilliseconds", 5000));
        while (!stop.IsCancellationRequested)
        {
            try { await SweepAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Could not end old holds. It will try again."); }

            try { await Task.Delay(pause, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        List<Guid> events;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            events = await db.Orders.Where(o => o.Status == OrderStatus.Held && o.HoldExpiresAtUtc <= now).Select(o => o.EventId).Distinct().ToListAsync(ct);
        }

        foreach (var eventId in events)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var keeper = scope.ServiceProvider.GetRequiredService<SeatKeeper>();

            await using var change = await keeper.StartAsync(eventId, ct);
            var sales = change.Sales;
            if (await keeper.ExpireAsync(eventId, ct)) await keeper.AdvanceLineAsync(sales, ct);
            var changed = db.ChangeTracker.Entries<Order>().Select(e => e.Entity).Where(o => o.BuyerId is not null).Select(o => (o.BuyerId!.Value, o.Id)).ToList();
            await change.CommitAsync(ct);

            await live.EventChangedAsync(eventId);
            foreach (var (buyer, order) in changed) await live.OrderChangedAsync(buyer, order);
        }
    }
}
