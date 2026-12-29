using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Ticketing.Endpoints;

public sealed record WaitingPlace(Guid Id, Guid TicketTypeId, string TypeName, int Quantity, int Position);

/// <summary>Where you stand with one event: an open hold, and any places in line.</summary>
public sealed record MyEventStatus(Guid? OpenOrderId, DateTime? HoldExpiresAtUtc, bool OfferedFromWaitingList, List<WaitingPlace> Waiting, int TicketCount);

internal sealed record JoinWaitingListCommand(Guid EventId, Guid UserId, Guid TicketTypeId, int Quantity) : IRequest<Result>;

internal sealed class JoinWaitingListValidator : AbstractValidator<JoinWaitingListCommand>
{
    public JoinWaitingListValidator() => RuleFor(x => x.Quantity).InclusiveBetween(1, 50);
}

internal sealed class JoinWaitingListHandler(TicketingDbContext db, SeatKeeper keeper, ISender sender, ILiveUpdates live) : IRequestHandler<JoinWaitingListCommand, Result>
{
    public async Task<Result> Handle(JoinWaitingListCommand request, CancellationToken ct)
    {
        var e = (await sender.Send(new GetEventsQuery([request.EventId]), ct)).GetValueOrDefault(request.EventId);
        if (e is null || e.Status == EventStatus.Draft) return Result.NotFound();
        if (e.Status == EventStatus.Cancelled || e.EndsAtUtc <= keeper.Now) return Result.Conflict("This event is over or was cancelled.");

        await using var change = await keeper.StartAsync(request.EventId, ct);
        var sales = change.Sales;
        if (sales.Closed) return Result.Conflict("This event was cancelled.");
        if (await keeper.ExpireAsync(request.EventId, ct)) await keeper.AdvanceLineAsync(sales, ct);

        var seats = await keeper.CountAsync(sales, ct);
        if (!seats.Types.TryGetValue(request.TicketTypeId, out var type) || type.Archived) return Result.Invalid(ResultMapping.Error("ticketTypeId", "Pick a ticket type from this event."));
        if (!type.IsOnSale(keeper.Now)) return Result.Conflict($"{type.Name} is not on sale right now.");
        if (request.Quantity > type.MaxPerOrder) return Result.Invalid(ResultMapping.Error("quantity", $"You can ask for up to {type.MaxPerOrder}."));
        if (await db.Waiting.AnyAsync(w => w.TicketTypeId == type.Id && w.UserId == request.UserId && w.Status == WaitingStatus.Waiting, ct))
            return Result.Conflict("You are already on this waiting list.");

        var someoneWaits = await db.Waiting.AnyAsync(w => w.TicketTypeId == type.Id && w.Status == WaitingStatus.Waiting, ct);
        if (!someoneWaits && seats.Free(type.Id) >= request.Quantity) return Result.Conflict("Tickets are available now, so you don't need to wait.");

        db.Waiting.Add(new WaitingEntry { EventId = request.EventId, TicketTypeId = type.Id, UserId = request.UserId, Quantity = request.Quantity });
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return Result.Success();
    }
}

internal sealed record LeaveWaitingListCommand(Guid EntryId, Guid UserId) : IRequest<Result>;

internal sealed class LeaveWaitingListHandler(TicketingDbContext db, SeatKeeper keeper, ILiveUpdates live) : IRequestHandler<LeaveWaitingListCommand, Result>
{
    public async Task<Result> Handle(LeaveWaitingListCommand request, CancellationToken ct)
    {
        var eventId = await db.Waiting.Where(w => w.Id == request.EntryId && w.UserId == request.UserId).Select(w => (Guid?)w.EventId).FirstOrDefaultAsync(ct);
        if (eventId is null) return Result.NotFound();

        await using var change = await keeper.StartAsync(eventId.Value, ct);
        var entry = await db.Waiting.SingleAsync(w => w.Id == request.EntryId, ct);
        if (entry.Status == WaitingStatus.Waiting) entry.Status = WaitingStatus.Left;
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(eventId.Value);
        return Result.Success();
    }
}

internal sealed record GetMyEventStatusQuery(Guid EventId, Guid UserId) : IRequest<Result<MyEventStatus>>;

internal sealed class GetMyEventStatusHandler(TicketingDbContext db, SeatKeeper keeper) : IRequestHandler<GetMyEventStatusQuery, Result<MyEventStatus>>
{
    public async Task<Result<MyEventStatus>> Handle(GetMyEventStatusQuery request, CancellationToken ct)
    {
        var hold = await db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.EventId == request.EventId && o.BuyerId == request.UserId && o.Status == OrderStatus.Held && o.HoldExpiresAtUtc > keeper.Now, ct);
        var waiting = await db.Waiting.Where(w => w.EventId == request.EventId && w.UserId == request.UserId && w.Status == WaitingStatus.Waiting)
            .Select(w => new WaitingPlace(w.Id, w.TicketTypeId, db.TicketTypes.Single(t => t.Id == w.TicketTypeId).Name, w.Quantity,
                1 + db.Waiting.Count(o => o.TicketTypeId == w.TicketTypeId && o.Status == WaitingStatus.Waiting && o.CreatedAtUtc < w.CreatedAtUtc)))
            .ToListAsync(ct);
        var tickets = await db.Tickets.CountAsync(t => t.EventId == request.EventId && t.HolderId == request.UserId
            && (t.Status == Contracts.TicketStatus.Valid || t.Status == Contracts.TicketStatus.Used), ct);
        return new MyEventStatus(hold?.Id, hold?.HoldExpiresAtUtc, hold?.FromWaitingList ?? false, waiting, tickets);
    }
}

internal sealed class WaitingListEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/events/{eventId:guid}/waiting-list", async (Guid eventId, OrderItemRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new JoinWaitingListCommand(eventId, user.RequiredId, body.TicketTypeId, body.Quantity), ct)).ToApiResult())
            .RequireAuthorization().RequireRateLimiting(RateLimits.WaitingList).RequireFeature(Features.NewOrders).ReturnsNothing().ProducesProblem(409)
            .WithName("JoinWaitingList").WithTags("Waiting list").WithSummary("Join the line for a sold out ticket type");

        app.MapDelete("/waiting-list/{entryId:guid}", async (Guid entryId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new LeaveWaitingListCommand(entryId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("LeaveWaitingList").WithTags("Waiting list").WithSummary("Leave the line");

        app.MapGet("/events/{eventId:guid}/me", async (Guid eventId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetMyEventStatusQuery(eventId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().Returns<MyEventStatus>()
            .WithName("GetMyEventStatus").WithTags("Waiting list").WithSummary("Your hold and places in line for an event");
    }
}
