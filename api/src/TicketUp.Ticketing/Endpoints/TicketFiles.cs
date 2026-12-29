using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Exports;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Ticketing.Endpoints;

internal sealed class TicketFiles : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/tickets/{ticketId:guid}/pdf", (Guid ticketId, ICurrentUser user, TicketingDbContext db, ISender sender, LocalTime time, CancellationToken ct) =>
                CreateAsync(db.Tickets.Where(t => t.Id == ticketId && t.HolderId == user.RequiredId), db, sender, time, ct))
            .RequireAuthorization().Produces(200, contentType: "application/pdf").ProducesProblem(404)
            .WithName("DownloadTicket").WithTags("Tickets").WithSummary("One ticket as a PDF");

        app.MapGet("/orders/{orderId:guid}/tickets/pdf", (Guid orderId, ICurrentUser user, TicketingDbContext db, ISender sender, LocalTime time, CancellationToken ct) =>
                CreateAsync(db.Tickets.Where(t => t.OrderId == orderId && t.HolderId == user.RequiredId), db, sender, time, ct))
            .RequireAuthorization().Produces(200, contentType: "application/pdf").ProducesProblem(404)
            .WithName("DownloadOrderTickets").WithTags("Tickets").WithSummary("Every working ticket in an order as one PDF");
    }

    private static async Task<Microsoft.AspNetCore.Http.IResult> CreateAsync(IQueryable<Ticket> query, TicketingDbContext db, ISender sender, LocalTime time, CancellationToken ct)
    {
        var tickets = await query.AsNoTracking().Where(t => t.Status == TicketStatus.Valid || t.Status == TicketStatus.Used).OrderBy(t => t.Id)
            .Select(t => new { Ticket = t, db.Orders.Single(o => o.Id == t.OrderId).Reference }).ToListAsync(ct);
        if (tickets.Count == 0) return Result.NotFound().ToApiResult();

        var eventId = tickets[0].Ticket.EventId;
        var e = (await sender.Send(new GetEventsQuery([eventId]), ct))[eventId];
        var when = time.ToLocal(e.StartsAtUtc).ToString("dddd d MMMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var pdf = TicketPdf.Write([.. tickets.Select(t => new PdfTicket(e.Name, when, e.Venue, t.Ticket.TypeName, t.Ticket.HolderName, t.Reference, t.Ticket.Code))]);
        return Results.File(pdf, "application/pdf", tickets.Count == 1 ? "ticket.pdf" : "tickets.pdf");
    }
}
