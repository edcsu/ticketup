using Ardalis.Result;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Organizers.Contracts;

namespace TicketUp.Events;

internal sealed class EventAccess(EventsDbContext db, IOrganizerAccess organizers) : IEventAccess
{
    public async Task<Result<EventInfo>> RequireAsync(Guid eventId, Permission permission, CancellationToken ct)
    {
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e is null) return Result.NotFound();
        var allowed = await organizers.RequireAsync(e.OrganizerId, permission, eventId, ct);
        return allowed.IsSuccess ? e.ToInfo() : allowed;
    }
}

internal sealed class GetEventsHandler(EventsDbContext db) : IRequestHandler<GetEventsQuery, IReadOnlyDictionary<Guid, EventInfo>>
{
    public async Task<IReadOnlyDictionary<Guid, EventInfo>> Handle(GetEventsQuery request, CancellationToken ct)
        => await db.Events.AsNoTracking().Where(e => request.Ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.ToInfo(), ct);
}

internal sealed class SetEventCoverHandler(EventsDbContext db) : IRequestHandler<SetEventCoverCommand>
{
    public async Task Handle(SetEventCoverCommand request, CancellationToken ct)
    {
        var e = await db.Events.SingleAsync(x => x.Id == request.EventId, ct);
        e.CoverId = request.CoverId;
        await db.SaveChangesAsync(ct);
    }
}
