using Microsoft.AspNetCore.SignalR;
using TicketUp.SharedKernel;

namespace TicketUp.Web;

/// <summary>Pages join an event's group. We only say "this changed", never what changed.</summary>
internal sealed class LiveHub : Hub
{
    public Task WatchEvent(Guid eventId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupOf(eventId));
    public Task StopWatchingEvent(Guid eventId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupOf(eventId));

    internal static string GroupOf(Guid eventId) => $"event:{eventId}";
}

internal sealed class LiveUpdates(IHubContext<LiveHub> hub, ILogger<LiveUpdates> logger) : ILiveUpdates
{
    public Task EventChangedAsync(Guid eventId)
        => SendAsync(hub.Clients.Group(LiveHub.GroupOf(eventId)).SendAsync("eventChanged", eventId));

    public Task OrderChangedAsync(Guid userId, Guid orderId)
        => SendAsync(hub.Clients.User(userId.ToString()).SendAsync("orderChanged", orderId));

    // The data is already saved by now, so a failed nudge must not fail the request.
    private async Task SendAsync(Task send)
    {
        try { await send; }
        catch (Exception ex) { logger.LogWarning(ex, "Could not send a live update."); }
    }
}
