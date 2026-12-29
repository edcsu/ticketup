namespace TicketUp.SharedKernel;

/// <summary>Tells open browser pages that something changed. The page then fetches fresh data.</summary>
public interface ILiveUpdates
{
    Task EventChangedAsync(Guid eventId);
    Task OrderChangedAsync(Guid userId, Guid orderId);
}
