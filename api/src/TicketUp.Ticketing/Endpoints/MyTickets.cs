using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Ticketing.Endpoints;

/// <param name="Code">What the QR shows. Empty once the ticket no longer works.</param>
public sealed record TicketResponse(
    Guid Id, Guid OrderId, Guid EventId, string EventName, string Venue, DateTime StartsAtUtc, DateTime EndsAtUtc, EventStatus EventStatus,
    string TypeName, string HolderName, TicketStatus Status, string? Code);

internal sealed record ListMyTicketsQuery(Guid UserId, Guid? TicketId) : IRequest<Result<List<TicketResponse>>>;

internal sealed class ListMyTicketsHandler(TicketingDbContext db, ISender sender) : IRequestHandler<ListMyTicketsQuery, Result<List<TicketResponse>>>
{
    public async Task<Result<List<TicketResponse>>> Handle(ListMyTicketsQuery request, CancellationToken ct)
    {
        var tickets = await db.Tickets.AsNoTracking().Where(t => t.HolderId == request.UserId && (request.TicketId == null || t.Id == request.TicketId)).ToListAsync(ct);
        var events = await sender.Send(new GetEventsQuery([.. tickets.Select(t => t.EventId).Distinct()]), ct);
        return tickets.Where(t => events.ContainsKey(t.EventId)).Select(t => (Ticket: t, Event: events[t.EventId]))
            .OrderByDescending(x => x.Event.StartsAtUtc).ThenBy(x => x.Ticket.Id)
            .Select(x => new TicketResponse(x.Ticket.Id, x.Ticket.OrderId, x.Event.Id, x.Event.Name, x.Event.Venue, x.Event.StartsAtUtc, x.Event.EndsAtUtc,
                x.Event.Status, x.Ticket.TypeName, x.Ticket.HolderName, x.Ticket.Status,
                x.Ticket.Status is TicketStatus.Valid or TicketStatus.Used ? x.Ticket.Code : null)).ToList();
    }
}

internal sealed class MyTickets : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/me/tickets", async (ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListMyTicketsQuery(user.RequiredId, null), ct)).ToApiResult())
            .RequireAuthorization().Returns<List<TicketResponse>>()
            .WithName("ListMyTickets").WithTags("Tickets").WithSummary("Your tickets");

        app.MapGet("/tickets/{ticketId:guid}", async (Guid ticketId, ICurrentUser user, ISender sender, CancellationToken ct) =>
            {
                var tickets = (await sender.Send(new ListMyTicketsQuery(user.RequiredId, ticketId), ct)).Value;
                return tickets.Count == 1 ? Results.Ok(tickets[0]) : Result.NotFound().ToApiResult();
            })
            .RequireAuthorization().Returns<TicketResponse>()
            .WithName("GetTicket").WithTags("Tickets").WithSummary("One of your tickets");
    }
}
