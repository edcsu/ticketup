using Ardalis.Result;
using MediatR;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;

namespace TicketUp.Events.Contracts;

public enum EventStatus { Draft, Published, Cancelled }

public sealed record EventInfo(
    Guid Id, Guid OrganizerId, string Name, string Venue, DateTime StartsAtUtc, DateTime EndsAtUtc, string Currency, EventStatus Status);

public sealed record GetEventsQuery(IReadOnlyCollection<Guid> Ids) : IRequest<IReadOnlyDictionary<Guid, EventInfo>>;

public interface IEventAccess
{
    /// <summary>Finds an event and checks the signed-in user may do this with it.</summary>
    Task<Result<EventInfo>> RequireAsync(Guid eventId, Permission permission, CancellationToken ct = default);
}

/// <summary>Links an uploaded cover image to its event. The caller has already checked permission.</summary>
public sealed record SetEventCoverCommand(Guid EventId, Guid? CoverId) : IRequest;

/// <summary>Created or changed. Ask for the event again to get its latest details.</summary>
/// <param name="PlansChanged">True if it was already public and its time or place moved.</param>
public sealed record EventSaved(Guid EventId, bool PlansChanged) : IntegrationEvent;

public sealed record EventCancelled(Guid EventId) : IntegrationEvent;
