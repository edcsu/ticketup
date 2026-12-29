using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Organizers.Contracts;
using TicketUp.Promotions.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;
using TicketUp.Users.Contracts;

namespace TicketUp.Ticketing.Endpoints;

public sealed record OrderItemRequest(Guid TicketTypeId, int Quantity);
public sealed record CreateOrderRequest(List<OrderItemRequest> Items);
public sealed record PromoRequest(string Code);

public sealed record OrderLineResponse(Guid TicketTypeId, string TypeName, int Quantity, long UnitPrice, long Discount);
public sealed record OrderTicketResponse(Guid Id, string TypeName, string HolderName, TicketStatus Status, long PricePaid);
public sealed record OrderResponse(
    Guid Id, string Reference, Guid EventId, string EventName, DateTime EventStartsAtUtc, string BuyerName, string BuyerEmail, SalesChannel Channel,
    OrderStatus Status, DateTime? HoldExpiresAtUtc, bool CheckoutStarted, bool FromWaitingList, string Currency, long Subtotal, long Discount, long Total,
    string? PromoCode, DateTime CreatedAtUtc, DateTime? CompletedAtUtc, List<OrderLineResponse> Lines, List<OrderTicketResponse> Tickets)
{
    internal static OrderResponse From(Order o, EventInfo? e) => new(
        o.Id, o.Reference, o.EventId, e?.Name ?? "", e?.StartsAtUtc ?? default, o.BuyerName, o.BuyerEmail, o.Channel, o.Status,
        o.Status == OrderStatus.Held ? o.HoldExpiresAtUtc : null, o.CheckoutStarted, o.FromWaitingList, o.Currency,
        o.Lines.Sum(l => l.Quantity * l.UnitPrice), o.Lines.Sum(l => l.Discount), o.Total, o.PromoCode, o.CreatedAtUtc, o.CompletedAtUtc,
        [.. o.Lines.Select(l => new OrderLineResponse(l.TicketTypeId, l.TypeName, l.Quantity, l.UnitPrice, l.Discount))],
        [.. o.Tickets.OrderBy(t => t.Id).Select(t => new OrderTicketResponse(t.Id, t.TypeName, t.HolderName, t.Status, t.PricePaid))]);
}

internal sealed record CreateOrderCommand(Guid EventId, Guid UserId, List<OrderItemRequest> Items) : IRequest<Result<Guid>>;

internal sealed class CreateOrderValidator : AbstractValidator<CreateOrderCommand>
{
    public CreateOrderValidator()
    {
        RuleFor(x => x.Items).NotEmpty().WithMessage("Pick at least one ticket.");
        RuleFor(x => x.Items).Must(i => i.Count <= 20).WithMessage("That is too many ticket types for one order.");
        RuleForEach(x => x.Items).Must(i => i.Quantity is > 0 and <= 50).WithMessage("Pick between 1 and 50.").OverridePropertyName("items");
        RuleFor(x => x.Items).Must(i => i.DistinctBy(x => x.TicketTypeId).Count() == i.Count).WithMessage("List each ticket type once.");
    }
}

/// <summary>Holds seats for a while so the buyer can pay in peace.</summary>
internal sealed class CreateOrderHandler(TicketingDbContext db, SeatKeeper keeper, ISender sender, ILiveUpdates live) : IRequestHandler<CreateOrderCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateOrderCommand request, CancellationToken ct)
    {
        var e = (await sender.Send(new GetEventsQuery([request.EventId]), ct)).GetValueOrDefault(request.EventId);
        if (e is null || e.Status == EventStatus.Draft) return Result.NotFound();
        var buyer = (await sender.Send(new GetUsersQuery([request.UserId]), ct))[request.UserId];

        await using var change = await keeper.StartAsync(request.EventId, ct);
        var sales = change.Sales;

        // Read the event again now that we have the lock, in case it was cancelled a moment ago.
        e = (await sender.Send(new GetEventsQuery([request.EventId]), ct))[request.EventId];
        if (sales.Closed || e.Status == EventStatus.Cancelled) return Result.Conflict("This event was cancelled.");
        if (e.EndsAtUtc <= keeper.Now) return Result.Conflict("This event is over.");

        if (await keeper.ExpireAsync(request.EventId, ct)) await keeper.AdvanceLineAsync(sales, ct);
        if (await db.Orders.AnyAsync(o => o.EventId == request.EventId && o.BuyerId == request.UserId && o.Status == OrderStatus.Held, ct))
            return Result.Conflict("You already have tickets on hold for this event. Finish or cancel that order first.");

        var seats = await keeper.CountAsync(sales, ct);
        var lines = (await db.Waiting.Where(w => w.EventId == request.EventId && w.Status == WaitingStatus.Waiting).Select(w => w.TicketTypeId).Distinct().ToListAsync(ct)).ToHashSet();
        List<(TicketType, int)> items = [];
        foreach (var item in request.Items)
        {
            if (!seats.Types.TryGetValue(item.TicketTypeId, out var type) || type.Archived)
                return Result.Invalid(ResultMapping.Error("items", "One of these ticket types isn't for this event."));
            if (!type.IsOnSale(keeper.Now)) return Result.Conflict($"{type.Name} is not on sale right now.");
            if (item.Quantity > type.MaxPerOrder) return Result.Invalid(ResultMapping.Error("items", $"You can buy up to {type.MaxPerOrder} {type.Name} tickets in one order."));

            // People already waiting go first, even if a seat just became free.
            var free = lines.Contains(type.Id) ? 0 : seats.Free(type.Id);
            if (free == 0) return Result.Conflict($"{type.Name} is sold out. You can join the waiting list.");
            if (free < item.Quantity) return Result.Conflict($"Only {free} left for {type.Name}.");
            seats.Take(type.Id, item.Quantity);
            items.Add((type, item.Quantity));
        }

        var order = keeper.NewHold(sales, buyer, items);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return Result.Created(order.Id, $"/api/v1/orders/{order.Id}");
    }
}

internal sealed record GetOrderQuery(Guid OrderId, Guid UserId) : IRequest<Result<OrderResponse>>;

internal sealed class GetOrderHandler(TicketingDbContext db, IEventAccess access, ISender sender) : IRequestHandler<GetOrderQuery, Result<OrderResponse>>
{
    public async Task<Result<OrderResponse>> Handle(GetOrderQuery request, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.Lines).Include(o => o.Tickets).FirstOrDefaultAsync(o => o.Id == request.OrderId, ct);
        if (order is null) return Result.NotFound();
        if (order.BuyerId != request.UserId && !(await access.RequireAsync(order.EventId, Permission.ViewOrders, ct)).IsSuccess) return Result.NotFound();
        var e = (await sender.Send(new GetEventsQuery([order.EventId]), ct)).GetValueOrDefault(order.EventId);
        return OrderResponse.From(order, e);
    }
}

internal sealed record ListMyOrdersQuery(Guid UserId, int? Page, int? PageSize) : IRequest<Result<PagedList<OrderResponse>>>;

internal sealed class ListMyOrdersHandler(TicketingDbContext db, ISender sender) : IRequestHandler<ListMyOrdersQuery, Result<PagedList<OrderResponse>>>
{
    public async Task<Result<PagedList<OrderResponse>>> Handle(ListMyOrdersQuery request, CancellationToken ct)
    {
        var page = await db.Orders.AsNoTracking().Include(o => o.Lines).Include(o => o.Tickets)
            .Where(o => o.BuyerId == request.UserId).OrderByDescending(o => o.CreatedAtUtc).ThenBy(o => o.Id).ToPagedAsync(request.Page, request.PageSize, ct);
        var events = await sender.Send(new GetEventsQuery([.. page.Items.Select(o => o.EventId).Distinct()]), ct);
        return new PagedList<OrderResponse>([.. page.Items.Select(o => OrderResponse.From(o, events.GetValueOrDefault(o.EventId)))], page.Page, page.PageSize, page.Total);
    }
}

/// <summary>Shared start for changes to your own hold: wait your turn, load it, and check it's still open.</summary>
internal sealed class OpenHold(TicketingDbContext db, SeatKeeper keeper)
{
    public async Task<Result<(SeatChange Change, Order Order)>> StartAsync(Guid orderId, Guid userId, CancellationToken ct)
    {
        var eventId = await db.Orders.Where(o => o.Id == orderId && o.BuyerId == userId).Select(o => (Guid?)o.EventId).FirstOrDefaultAsync(ct);
        if (eventId is null) return Result.NotFound();

        var change = await keeper.StartAsync(eventId.Value, ct);
        var handedOver = false;
        try
        {
            var order = await db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == orderId, ct);
            if (order.Status != OrderStatus.Held || order.HoldExpiresAtUtc <= keeper.Now) return Result.Conflict("Your hold has ended. Please start again.");
            handedOver = true;
            return (change, order);
        }
        finally
        {
            // If the caller doesn't get the change, nobody else would let the next person in.
            if (!handedOver) await change.DisposeAsync();
        }
    }
}

internal sealed record CancelOrderCommand(Guid OrderId, Guid UserId) : IRequest<Result>;

internal sealed class CancelOrderHandler(TicketingDbContext db, SeatKeeper keeper, OpenHold holds, ILiveUpdates live) : IRequestHandler<CancelOrderCommand, Result>
{
    public async Task<Result> Handle(CancelOrderCommand request, CancellationToken ct)
    {
        var hold = await holds.StartAsync(request.OrderId, request.UserId, ct);
        if (!hold.IsSuccess) return hold.Map();
        await using var change = hold.Value.Change;
        await keeper.EndHoldAsync(hold.Value.Order, OrderStatus.Cancelled, WaitingStatus.Left, ct);
        await db.SaveChangesAsync(ct);
        await keeper.AdvanceLineAsync(change.Sales, ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(hold.Value.Order.EventId);
        return Result.Success();
    }
}

internal sealed record ConfirmFreeOrderCommand(Guid OrderId, Guid UserId) : IRequest<Result>;

internal sealed class ConfirmFreeOrderHandler(TicketingDbContext db, SeatKeeper keeper, OpenHold holds, ILiveUpdates live) : IRequestHandler<ConfirmFreeOrderCommand, Result>
{
    public async Task<Result> Handle(ConfirmFreeOrderCommand request, CancellationToken ct)
    {
        var hold = await holds.StartAsync(request.OrderId, request.UserId, ct);
        if (!hold.IsSuccess) return hold.Map();
        await using var change = hold.Value.Change;
        if (change.Sales.Closed) return Result.Conflict("This event was cancelled.");
        if (hold.Value.Order.Total > 0) return Result.Conflict("This order isn't free. Please pay for it.");
        await keeper.CompleteAsync(hold.Value.Order, ct);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(hold.Value.Order.EventId);
        return Result.Success();
    }
}

/// <param name="Code">Empty to take the code off.</param>
internal sealed record ApplyPromoCommand(Guid OrderId, Guid UserId, string? Code) : IRequest<Result>;

internal sealed class ApplyPromoHandler(TicketingDbContext db, SeatKeeper keeper, OpenHold holds, ISender sender) : IRequestHandler<ApplyPromoCommand, Result>
{
    public async Task<Result> Handle(ApplyPromoCommand request, CancellationToken ct)
    {
        var hold = await holds.StartAsync(request.OrderId, request.UserId, ct);
        if (!hold.IsSuccess) return hold.Map();
        await using var change = hold.Value.Change;
        var order = hold.Value.Order;
        if (order.CheckoutStarted) return Result.Conflict("You already started paying, so the price can't change.");

        if (string.IsNullOrWhiteSpace(request.Code))
        {
            await sender.Send(new ReleasePromoCommand(order.Id), ct);
            order.PromoCode = null;
            foreach (var line in order.Lines) line.Discount = 0;
        }
        else
        {
            // The hold may be extended once at checkout, so the code is kept for the longest it could last.
            var reserved = await sender.Send(new ReservePromoCommand(order.EventId, order.Id, request.UserId, request.Code.Trim(),
                [.. order.Lines.Select(l => new PromoLine(l.TicketTypeId, l.Quantity, l.UnitPrice))], order.HoldExpiresAtUtc + keeper.CheckoutTime), ct);
            if (!reserved.IsSuccess) return reserved.Map();
            order.PromoCode = reserved.Value.Code;
            for (var i = 0; i < order.Lines.Count; i++) order.Lines[i].Discount = reserved.Value.Discounts[i];
        }
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Result.Success();
    }
}

internal sealed class OrderEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/events/{eventId:guid}/orders", async (Guid eventId, CreateOrderRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CreateOrderCommand(eventId, user.RequiredId, body.Items ?? []), ct)).ToApiResult())
            .RequireAuthorization().RequireRateLimiting(RateLimits.Checkout).RequireFeature(Features.NewOrders).Returns<Guid>(201).ProducesProblem(409)
            .WithName("CreateOrder").WithTags("Orders").WithSummary("Hold tickets for 30 minutes");

        app.MapGet("/orders/{orderId:guid}", async (Guid orderId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetOrderQuery(orderId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().Returns<OrderResponse>()
            .WithName("GetOrder").WithTags("Orders").WithSummary("One order");

        app.MapGet("/me/orders", async (int? page, int? pageSize, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListMyOrdersQuery(user.RequiredId, page, pageSize), ct)).ToApiResult())
            .RequireAuthorization().Returns<PagedList<OrderResponse>>()
            .WithName("ListMyOrders").WithTags("Orders").WithSummary("Your orders");

        app.MapPost("/orders/{orderId:guid}/cancel", async (Guid orderId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CancelOrderCommand(orderId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("CancelOrder").WithTags("Orders").WithSummary("Give up a hold");

        app.MapPost("/orders/{orderId:guid}/confirm", async (Guid orderId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ConfirmFreeOrderCommand(orderId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("ConfirmFreeOrder").WithTags("Orders").WithSummary("Get your tickets when the total is zero");

        app.MapPut("/orders/{orderId:guid}/promo", async (Guid orderId, PromoRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ApplyPromoCommand(orderId, user.RequiredId, body.Code), ct)).ToApiResult())
            .RequireAuthorization().RequireRateLimiting(RateLimits.Checkout).RequireFeature(Features.PromoCodes).ReturnsNothing().ProducesProblem(409)
            .WithName("ApplyPromo").WithTags("Orders").WithSummary("Use a promo code. Send an empty code to remove it");
    }
}
