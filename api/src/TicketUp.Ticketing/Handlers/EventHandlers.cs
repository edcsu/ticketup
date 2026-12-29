using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;
using TicketUp.Users.Contracts;

namespace TicketUp.Ticketing.Handlers;

/// <summary>Stops sales first, then clears the waiting list, then refunds every ticket. It all saves together or not at all.</summary>
internal sealed class CloseCancelledEvent(TicketingDbContext db, SeatKeeper keeper, ILiveUpdates live) : InboxHandler<EventCancelled, TicketingDbContext>(db)
{
    protected override async Task HandleAsync(EventCancelled e, CancellationToken ct)
    {
        var sales = await keeper.LockAsync(e.EventId, ct);
        sales.Closed = true;

        foreach (var hold in await Db.Orders.Where(o => o.EventId == e.EventId && o.Status == OrderStatus.Held).ToListAsync(ct))
            await keeper.EndHoldAsync(hold, OrderStatus.Cancelled, WaitingStatus.Left, ct);

        var waiting = await Db.Waiting.Where(w => w.EventId == e.EventId && w.Status == WaitingStatus.Waiting).ToListAsync(ct);
        foreach (var entry in waiting) entry.Status = WaitingStatus.Left;

        var orders = await Db.Orders.Include(o => o.Tickets)
            .Where(o => o.EventId == e.EventId && (o.Status == OrderStatus.Completed || o.Status == OrderStatus.PartlyRefunded)).ToListAsync(ct);
        List<Ticket> all = [];
        foreach (var order in orders)
        {
            var tickets = order.Tickets.Where(t => t.Status is TicketStatus.Valid or TicketStatus.Used).ToList();
            all.AddRange(tickets);
            keeper.Refund(order, tickets, "The event was cancelled.");
        }

        sales.Raise(new CancelledEventAudience(e.EventId,
            [.. all.Select(t => t.HolderId).OfType<Guid>().Distinct()],
            [.. all.Where(t => t.HolderId is null).Select(t => t.HolderEmail).Distinct()],
            [.. waiting.Select(w => w.UserId).Distinct()]));
    }

    protected override Task AfterCommitAsync(EventCancelled e, CancellationToken ct) => live.EventChangedAsync(e.EventId);
}

/// <summary>Guests can get tickets before they have an account. Once they prove the email is theirs, the tickets move to it.</summary>
internal sealed class ClaimGuestTickets(TicketingDbContext db) : InboxHandler<EmailConfirmed, TicketingDbContext>(db)
{
    protected override async Task HandleAsync(EmailConfirmed e, CancellationToken ct)
    {
        var email = e.Email.ToLowerInvariant();
        foreach (var ticket in await Db.Tickets.Where(t => t.HolderId == null && t.HolderEmail.ToLower() == email).ToListAsync(ct)) ticket.HolderId = e.UserId;
        foreach (var order in await Db.Orders.Where(o => o.BuyerId == null && o.BuyerEmail.ToLower() == email).ToListAsync(ct)) order.BuyerId = e.UserId;
    }
}
