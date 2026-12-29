using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketUp.Payments.Contracts;
using TicketUp.Promotions.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Ticketing.Handlers;

/// <summary>Money arrived, so make the tickets. If that's no longer possible, ask for the money to go back.</summary>
internal sealed class CompletePaidOrder(TicketingDbContext db, SeatKeeper keeper, ISender sender, ILiveUpdates live) : InboxHandler<PaymentSucceeded, TicketingDbContext>(db)
{
    private Order? _order;

    protected override async Task HandleAsync(PaymentSucceeded e, CancellationToken ct)
    {
        var eventId = await Db.Orders.Where(o => o.Id == e.OrderId).Select(o => o.EventId).SingleAsync(ct);
        var sales = await keeper.LockAsync(eventId, ct);
        var order = _order = await Db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == e.OrderId, ct);

        if (order.Status == OrderStatus.Held && !sales.Closed)
        {
            await keeper.CompleteAsync(order, ct);
            return;
        }

        if (order.Status is OrderStatus.Expired or OrderStatus.Cancelled or OrderStatus.Held)
        {
            if (!sales.Closed && await CanStillHaveSeatsAsync(order, sales, ct))
            {
                await keeper.CompleteAsync(order, ct);
                return;
            }
            order.Status = OrderStatus.Refunding;
            order.Raise(new PaymentNotNeeded(e.PaymentId, order.Id, sales.Closed ? "The event was cancelled." : "The payment came after the hold ended and the seats were gone."));
            return;
        }

        order.Raise(new PaymentNotNeeded(e.PaymentId, order.Id, "This order was already paid."));
    }

    private async Task<bool> CanStillHaveSeatsAsync(Order order, EventSales sales, CancellationToken ct)
    {
        var seats = await keeper.CountAsync(sales, ct);
        if (order.Lines.Any(l => seats.Free(l.TicketTypeId) < l.Quantity)) return false;
        // Types can share one overall limit, so check them together too.
        foreach (var line in order.Lines)
        {
            if (seats.Free(line.TicketTypeId) < line.Quantity) return false;
            seats.Take(line.TicketTypeId, line.Quantity);
        }
        return order.PromoCode is null || await sender.Send(new ReclaimPromoCommand(order.Id), ct);
    }

    protected override async Task AfterCommitAsync(PaymentSucceeded e, CancellationToken ct)
    {
        await live.EventChangedAsync(_order!.EventId);
        if (_order.BuyerId is { } buyer) await live.OrderChangedAsync(buyer, _order.Id);
    }
}

internal sealed class MarkRefundFinished(TicketingDbContext db, SeatKeeper keeper, ILiveUpdates live) : InboxHandler<RefundFinished, TicketingDbContext>(db)
{
    private Order? _order;

    protected override async Task HandleAsync(RefundFinished e, CancellationToken ct)
    {
        var eventId = await Db.Orders.Where(o => o.Id == e.OrderId).Select(o => o.EventId).SingleAsync(ct);
        await keeper.LockAsync(eventId, ct);
        var order = _order = await Db.Orders.Include(o => o.Tickets).SingleAsync(o => o.Id == e.OrderId, ct);

        if (order.Tickets.Count == 0)
        {
            order.Status = OrderStatus.Refunded;
            return;
        }
        foreach (var ticket in order.Tickets.Where(t => e.TicketIds.Contains(t.Id) && t.Status == TicketStatus.Refunding)) ticket.Status = TicketStatus.Refunded;
        SeatKeeper.UpdateStatus(order);
    }

    protected override async Task AfterCommitAsync(RefundFinished e, CancellationToken ct)
    {
        if (_order?.BuyerId is { } buyer) await live.OrderChangedAsync(buyer, _order.Id);
    }
}
