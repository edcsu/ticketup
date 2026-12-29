using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Exports;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Ticketing.Endpoints;

public sealed record EventOrderItem(
    Guid Id, string Reference, string BuyerName, string BuyerEmail, SalesChannel Channel, OrderStatus Status, int TicketCount, string Currency, long Total,
    string? PromoCode, DateTime CreatedAtUtc, DateTime? CompletedAtUtc);

public sealed record AttendeeItem(Guid TicketId, Guid OrderId, string OrderReference, string Name, string Email, string TypeName, TicketStatus Status, string CodeEnding);

public sealed record TypeSales(Guid Id, string Name, long Price, int Quantity, int Sold, int Held, int Waiting);
public sealed record SalesSummary(string Currency, int? Capacity, int Sold, int Held, int Used, int Waiting, List<TypeSales> Types);

/// <param name="TicketIds">Leave empty to refund every ticket in the order.</param>
public sealed record RefundRequest(List<Guid>? TicketIds, string Reason);

internal static class OrderSearch
{
    public static IQueryable<Order> ForEvent(this IQueryable<Order> orders, Guid eventId, string? search, OrderStatus? status)
    {
        var query = orders.Where(o => o.EventId == eventId);
        if (status is not null) query = query.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{LikeText.Escape(search.Trim())}%";
            query = query.Where(o => EF.Functions.ILike(o.BuyerName, pattern) || EF.Functions.ILike(o.BuyerEmail, pattern) || EF.Functions.ILike(o.Reference, pattern));
        }
        return query.OrderByDescending(o => o.CreatedAtUtc).ThenBy(o => o.Id);
    }

    public static IQueryable<EventOrderItem> ToItems(this IQueryable<Order> orders) => orders.Select(o => new EventOrderItem(
        o.Id, o.Reference, o.BuyerName, o.BuyerEmail, o.Channel, o.Status, o.Lines.Sum(l => l.Quantity), o.Currency,
        o.Lines.Sum(l => l.Quantity * l.UnitPrice - l.Discount), o.PromoCode, o.CreatedAtUtc, o.CompletedAtUtc));

    public static IQueryable<AttendeeItem> Attendees(this TicketingDbContext db, Guid eventId, string? search)
    {
        var query = from t in db.Tickets.AsNoTracking()
                    join o in db.Orders on t.OrderId equals o.Id
                    where t.EventId == eventId && (t.Status == TicketStatus.Valid || t.Status == TicketStatus.Used)
                    select new { t, o.Reference };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{LikeText.Escape(search.Trim())}%";
            query = query.Where(x => EF.Functions.ILike(x.t.HolderName, pattern) || EF.Functions.ILike(x.t.HolderEmail, pattern) || EF.Functions.ILike(x.Reference, pattern));
        }
        return query.OrderBy(x => x.t.HolderName).ThenBy(x => x.t.Id)
            .Select(x => new AttendeeItem(x.t.Id, x.t.OrderId, x.Reference, x.t.HolderName, x.t.HolderEmail, x.t.TypeName, x.t.Status, x.t.Code.Substring(12)));
    }
}

internal sealed record RefundOrderCommand(Guid OrderId, List<Guid> TicketIds, string Reason) : IRequest<Result>;

internal sealed class RefundOrderValidator : AbstractValidator<RefundOrderCommand>
{
    public RefundOrderValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(300);
}

internal sealed class RefundOrderHandler(TicketingDbContext db, SeatKeeper keeper, IEventAccess access, ILiveUpdates live) : IRequestHandler<RefundOrderCommand, Result>
{
    public async Task<Result> Handle(RefundOrderCommand request, CancellationToken ct)
    {
        var eventId = await db.Orders.Where(o => o.Id == request.OrderId).Select(o => (Guid?)o.EventId).FirstOrDefaultAsync(ct);
        if (eventId is null) return Result.NotFound();
        var allowed = await access.RequireAsync(eventId.Value, Permission.Refund, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        await using var change = await keeper.StartAsync(eventId.Value, ct);
        var sales = change.Sales;
        var order = await db.Orders.Include(o => o.Tickets).SingleAsync(o => o.Id == request.OrderId, ct);
        var tickets = order.Tickets.Where(t => (request.TicketIds.Count == 0 || request.TicketIds.Contains(t.Id))
            && t.Status is TicketStatus.Valid or TicketStatus.Used).ToList();
        if (tickets.Count == 0 || (request.TicketIds.Count > 0 && tickets.Count != request.TicketIds.Distinct().Count()))
            return Result.Conflict("Some of these tickets were already refunded or don't belong to this order.");

        keeper.Refund(order, tickets, request.Reason.Trim());
        await db.SaveChangesAsync(ct);
        await keeper.AdvanceLineAsync(sales, ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(order.EventId);
        if (order.BuyerId is { } buyer) await live.OrderChangedAsync(buyer, order.Id);
        return Result.Success();
    }
}

internal sealed record GetSalesSummaryQuery(Guid EventId) : IRequest<Result<SalesSummary>>;

internal sealed class GetSalesSummaryHandler(TicketingDbContext db, IEventAccess access) : IRequestHandler<GetSalesSummaryQuery, Result<SalesSummary>>
{
    public async Task<Result<SalesSummary>> Handle(GetSalesSummaryQuery request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ViewOrders, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var sales = await db.EventSales.AsNoTracking().FirstOrDefaultAsync(s => s.EventId == request.EventId, ct);
        var types = await db.TicketTypes.AsNoTracking().Where(t => t.EventId == request.EventId && !t.Archived).OrderBy(t => t.Position)
            .Select(t => new TypeSales(t.Id, t.Name, t.Price, t.Quantity,
                db.Tickets.Count(k => k.TicketTypeId == t.Id && (k.Status == TicketStatus.Valid || k.Status == TicketStatus.Used)),
                db.Orders.Where(o => o.EventId == request.EventId && o.Status == OrderStatus.Held).SelectMany(o => o.Lines).Where(l => l.TicketTypeId == t.Id).Sum(l => l.Quantity),
                db.Waiting.Count(w => w.TicketTypeId == t.Id && w.Status == WaitingStatus.Waiting))).ToListAsync(ct);
        var used = await db.Tickets.CountAsync(t => t.EventId == request.EventId && t.Status == TicketStatus.Used, ct);
        return new SalesSummary(sales?.Currency ?? allowed.Value.Currency, sales?.Capacity, types.Sum(t => t.Sold), types.Sum(t => t.Held), used, types.Sum(t => t.Waiting), types);
    }
}

internal sealed class EventOrders : IEndpoint
{
    private static readonly ExportTable<EventOrderItem> OrdersTable = new("orders", "Orders",
    [
        new("Order", o => o.Reference, 1.1), new("Buyer", o => o.BuyerName, 1.4), new("Email", o => o.BuyerEmail, 1.8), new("Channel", o => o.Channel),
        new("Status", o => o.Status), new("Tickets", o => o.TicketCount, 0.7), new("Total", o => Money.ToMajor(o.Total, o.Currency)), new("Currency", o => o.Currency, 0.8),
        new("Promo code", o => o.PromoCode), new("Ordered", o => o.CreatedAtUtc, 1.3)
    ]);

    private static readonly ExportTable<AttendeeItem> AttendeesTable = new("attendees", "Attendees",
    [
        new("Name", a => a.Name, 1.5), new("Email", a => a.Email, 2), new("Ticket", a => a.TypeName),
        new("Order", a => a.OrderReference), new("Checked in", a => a.Status == TicketStatus.Used ? "Yes" : "No", 0.8)
    ]);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/events/{eventId:guid}/orders", async (Guid eventId, string? search, OrderStatus? status, int? page, int? pageSize, IEventAccess access, TicketingDbContext db, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ViewOrders, ct);
                return allowed.IsSuccess
                    ? Results.Ok(await db.Orders.AsNoTracking().ForEvent(eventId, search, status).ToItems().ToPagedAsync(page, pageSize, ct))
                    : allowed.ToApiResult();
            })
            .RequireAuthorization().Returns<PagedList<EventOrderItem>>()
            .WithName("ListEventOrders").WithTags("Event sales").WithSummary("Orders for an event");

        app.MapGet("/events/{eventId:guid}/orders/export", async (Guid eventId, string? search, OrderStatus? status, string? format, IEventAccess access, TicketingDbContext db, Exporter exporter, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ViewOrders, ct);
                return allowed.IsSuccess
                    ? await exporter.CreateAsync(format, OrdersTable with { Subtitle = allowed.Value.Name },
                        db.Orders.AsNoTracking().ForEvent(eventId, search, status).ToItems().AsAsyncEnumerable(), eventId.ToString(), ct)
                    : allowed.ToApiResult();
            })
            .RequireAuthorization().IsExport()
            .WithName("ExportEventOrders").WithTags("Event sales").WithSummary("Download the orders");

        app.MapGet("/events/{eventId:guid}/attendees", async (Guid eventId, string? search, int? page, int? pageSize, IEventAccess access, TicketingDbContext db, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ViewAttendees, ct);
                return allowed.IsSuccess ? Results.Ok(await db.Attendees(eventId, search).ToPagedAsync(page, pageSize, ct)) : allowed.ToApiResult();
            })
            .RequireAuthorization().Returns<PagedList<AttendeeItem>>()
            .WithName("ListAttendees").WithTags("Event sales").WithSummary("Everyone with a working ticket");

        app.MapGet("/events/{eventId:guid}/attendees/export", async (Guid eventId, string? search, string? format, IEventAccess access, TicketingDbContext db, Exporter exporter, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ViewAttendees, ct);
                return allowed.IsSuccess
                    ? await exporter.CreateAsync(format, AttendeesTable with { Subtitle = allowed.Value.Name }, db.Attendees(eventId, search).AsAsyncEnumerable(), eventId.ToString(), ct)
                    : allowed.ToApiResult();
            })
            .RequireAuthorization().IsExport()
            .WithName("ExportAttendees").WithTags("Event sales").WithSummary("Download the attendee list");

        app.MapGet("/events/{eventId:guid}/sales", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetSalesSummaryQuery(eventId), ct)).ToApiResult())
            .RequireAuthorization().Returns<SalesSummary>()
            .WithName("GetSalesSummary").WithTags("Event sales").WithSummary("Sold, held and waiting, per ticket type");

        app.MapPost("/orders/{orderId:guid}/refund", async (Guid orderId, RefundRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new RefundOrderCommand(orderId, body.TicketIds ?? [], body.Reason), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("RefundOrder").WithTags("Event sales").WithSummary("Refund a whole order or some of its tickets");
    }
}
