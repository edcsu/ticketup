using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Events.Endpoints;

public enum EventTime { Upcoming, Past, All }

/// <param name="LowestPrice">Empty if there are no ticket types yet.</param>
public sealed record EventListItem(
    Guid Id, Guid OrganizerId, string OrganizerName, string Name, string Venue, DateTime StartsAtUtc, DateTime EndsAtUtc,
    string Currency, EventStatus Status, Guid? CoverId, long? LowestPrice, bool SoldOut);

public sealed record EventResponse(
    Guid Id, Guid OrganizerId, string OrganizerName, string OrganizerEmail, string Name, string Description, string Venue,
    DateTime StartsAtUtc, DateTime EndsAtUtc, string Currency, EventStatus Status, Guid? CoverId);

/// <param name="OrganizerId">Set to list one organizer's events, drafts included. Otherwise only public ones.</param>
internal sealed record ListEventsQuery(Guid? OrganizerId, string? Search, EventTime Time, int? Page, int? PageSize) : IRequest<Result<PagedList<EventListItem>>>;

internal sealed class ListEventsHandler(EventsDbContext db, IOrganizerAccess access, ISender sender, TimeProvider clock)
    : IRequestHandler<ListEventsQuery, Result<PagedList<EventListItem>>>
{
    public async Task<Result<PagedList<EventListItem>>> Handle(ListEventsQuery request, CancellationToken ct)
    {
        var query = db.Events.AsNoTracking();
        if (request.OrganizerId is { } organizerId)
        {
            var allowed = await access.RequireAsync(organizerId, Permission.ViewOrganizer, ct: ct);
            if (!allowed.IsSuccess) return allowed;
            query = query.Where(e => e.OrganizerId == organizerId);
        }
        else query = query.Where(e => e.Status == EventStatus.Published);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var pattern = $"%{LikeText.Escape(request.Search.Trim())}%";
            query = query.Where(e => EF.Functions.ILike(e.Name, pattern) || EF.Functions.ILike(e.Venue, pattern) || EF.Functions.ILike(e.Description, pattern));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        query = request.Time switch
        {
            EventTime.Upcoming => query.Where(e => e.EndsAtUtc > now).OrderBy(e => e.StartsAtUtc).ThenBy(e => e.Id),
            EventTime.Past => query.Where(e => e.EndsAtUtc <= now).OrderByDescending(e => e.StartsAtUtc).ThenBy(e => e.Id),
            _ => query.OrderByDescending(e => e.StartsAtUtc).ThenBy(e => e.Id)
        };

        var page = await query.ToPagedAsync(request.Page, request.PageSize, ct);
        var organizers = await sender.Send(new GetOrganizersQuery([.. page.Items.Select(e => e.OrganizerId).Distinct()]), ct);
        var sales = await sender.Send(new GetSalesInfoQuery([.. page.Items.Select(e => e.Id)]), ct);
        return new PagedList<EventListItem>(
            [.. page.Items.Select(e => new EventListItem(e.Id, e.OrganizerId, organizers.GetValueOrDefault(e.OrganizerId)?.Name ?? "",
                e.Name, e.Venue, e.StartsAtUtc, e.EndsAtUtc, e.Currency, e.Status, e.CoverId,
                sales.GetValueOrDefault(e.Id)?.LowestPrice, sales.GetValueOrDefault(e.Id)?.SoldOut ?? false))],
            page.Page, page.PageSize, page.Total);
    }
}

internal sealed record GetEventQuery(Guid Id) : IRequest<Result<EventResponse>>;

internal sealed class GetEventHandler(EventsDbContext db, IOrganizerAccess access, ISender sender) : IRequestHandler<GetEventQuery, Result<EventResponse>>
{
    public async Task<Result<EventResponse>> Handle(GetEventQuery request, CancellationToken ct)
    {
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.Id, ct);
        if (e is null) return Result.NotFound();

        // Drafts are only for the team.
        if (e.Status == EventStatus.Draft && !(await access.RequireAsync(e.OrganizerId, Permission.ViewOrganizer, ct: ct)).IsSuccess)
            return Result.NotFound();

        var organizer = (await sender.Send(new GetOrganizersQuery([e.OrganizerId]), ct)).GetValueOrDefault(e.OrganizerId);
        return new EventResponse(e.Id, e.OrganizerId, organizer?.Name ?? "", organizer?.ContactEmail ?? "", e.Name, e.Description,
            e.Venue, e.StartsAtUtc, e.EndsAtUtc, e.Currency, e.Status, e.CoverId);
    }
}

internal sealed class BrowseEvents : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/events", async (string? search, EventTime? time, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListEventsQuery(null, search, time ?? EventTime.Upcoming, page, pageSize), ct)).ToApiResult())
            .Returns<PagedList<EventListItem>>()
            .WithName("ListEvents").WithTags("Events").WithSummary("Find public events");

        app.MapGet("/events/{eventId:guid}", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetEventQuery(eventId), ct)).ToApiResult())
            .Returns<EventResponse>()
            .WithName("GetEvent").WithTags("Events").WithSummary("One event");

        app.MapGet("/organizers/{organizerId:guid}/events", async (Guid organizerId, string? search, EventTime? time, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListEventsQuery(organizerId, search, time ?? EventTime.All, page, pageSize), ct)).ToApiResult())
            .RequireAuthorization().Returns<PagedList<EventListItem>>()
            .WithName("ListOrganizerEvents").WithTags("Events").WithSummary("An organizer's events, drafts included");
    }
}
