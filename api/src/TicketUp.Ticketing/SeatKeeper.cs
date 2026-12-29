using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;
using TicketUp.Ticketing.Contracts;
using TicketUp.Users.Contracts;

namespace TicketUp.Ticketing;

/// <summary>How many seats are free right now. Only trust it while the event is locked.</summary>
internal sealed class Seats(int? capacity, IReadOnlyDictionary<Guid, TicketType> types, Dictionary<Guid, int> taken)
{
    public IReadOnlyDictionary<Guid, TicketType> Types => types;

    public int Taken(Guid typeId) => taken.GetValueOrDefault(typeId);

    public int Free(Guid typeId)
    {
        var inType = types[typeId].Quantity - Taken(typeId);
        var inEvent = capacity is { } cap ? cap - taken.Values.Sum() : int.MaxValue;
        return Math.Max(0, Math.Min(inType, inEvent));
    }

    public void Take(Guid typeId, int quantity) => taken[typeId] = Taken(typeId) + quantity;
}

/// <summary>An open seat change. Nothing is saved for good until CommitAsync.</summary>
internal sealed class SeatChange(SemaphoreSlim gate, IDbContextTransaction tx, EventSales sales) : IAsyncDisposable
{
    public EventSales Sales => sales;
    public Task CommitAsync(CancellationToken ct) => tx.CommitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        try { await tx.DisposeAsync(); }
        finally { gate.Release(); }
    }
}

/// <summary>
/// Everything that gives out or gives back seats. The rule: call StartAsync, make changes, then commit.
/// That way only one change per event happens at a time.
/// </summary>
internal sealed class SeatKeeper(TicketingDbContext db, SeatQueue queue, ISender sender, TimeProvider clock, IConfiguration config)
{
    public DateTime Now => clock.GetUtcNow().UtcDateTime;
    public TimeSpan HoldTime => TimeSpan.FromMinutes(config.GetValue("Ticketing:HoldMinutes", 30));

    /// <summary>A bit over 30 minutes, because Stripe won't accept less than 30.</summary>
    public TimeSpan CheckoutTime => TimeSpan.FromMinutes(config.GetValue("Ticketing:CheckoutMinutes", 35));

    public async Task<SeatChange> StartAsync(Guid eventId, CancellationToken ct)
    {
        var gate = await queue.EnterAsync(eventId, ct);
        IDbContextTransaction? tx = null;
        try
        {
            tx = await db.Database.BeginTransactionAsync(ct);
            return new SeatChange(gate, tx, await LockAsync(eventId, ct));
        }
        catch
        {
            if (tx is not null) await tx.DisposeAsync();
            gate.Release();
            throw;
        }
    }

    /// <summary>For background event handlers, which already have a transaction and run one at a time.</summary>
    public async Task<EventSales> LockAsync(Guid eventId, CancellationToken ct)
    {
        if (!await db.EventSales.AnyAsync(s => s.EventId == eventId, ct))
        {
            var e = (await sender.Send(new GetEventsQuery([eventId]), ct))[eventId];
            await db.Database.ExecuteSqlAsync($"""
                insert into ticketing.event_sales (id, event_id, currency, closed, created_at_utc, created_by)
                values ({Guid.CreateVersion7()}, {eventId}, {e.Currency}, false, {Now}, 'system')
                on conflict (event_id) do nothing
                """, ct);
        }
        return await db.EventSales.FromSql($"select * from ticketing.event_sales where event_id = {eventId} for update").SingleAsync(ct);
    }

    /// <summary>Counts from the database, so save any changes first.</summary>
    public async Task<Seats> CountAsync(EventSales sales, CancellationToken ct)
    {
        var types = await db.TicketTypes.Where(t => t.EventId == sales.EventId).ToDictionaryAsync(t => t.Id, ct);
        var taken = await db.Tickets
            .Where(t => t.EventId == sales.EventId && (t.Status == TicketStatus.Valid || t.Status == TicketStatus.Used))
            .GroupBy(t => t.TicketTypeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var held = await db.Orders.Where(o => o.EventId == sales.EventId && o.Status == OrderStatus.Held)
            .SelectMany(o => o.Lines).GroupBy(l => l.TicketTypeId).Select(g => new { g.Key, Count = g.Sum(l => l.Quantity) }).ToListAsync(ct);
        foreach (var h in held) taken[h.Key] = taken.GetValueOrDefault(h.Key) + h.Count;
        return new Seats(sales.Capacity, types, taken);
    }

    /// <summary>Ends holds that ran out of time. Returns true if any did.</summary>
    public async Task<bool> ExpireAsync(Guid eventId, CancellationToken ct)
    {
        var overdue = await db.Orders.Include(o => o.Lines)
            .Where(o => o.EventId == eventId && o.Status == OrderStatus.Held && o.HoldExpiresAtUtc <= Now).ToListAsync(ct);
        foreach (var order in overdue) await EndHoldAsync(order, OrderStatus.Expired, WaitingStatus.Missed, ct);
        await db.SaveChangesAsync(ct);
        return overdue.Count > 0;
    }

    public async Task EndHoldAsync(Order order, OrderStatus status, WaitingStatus waiting, CancellationToken ct)
    {
        order.Status = status;
        order.Raise(new OrderEnded(order.Id, order.EventId));
        if (order.FromWaitingList && await db.Waiting.FirstOrDefaultAsync(w => w.OrderId == order.Id, ct) is { } entry) entry.Status = waiting;
    }

    /// <summary>
    /// Offers free seats to people waiting, first come first served. Someone who wants four
    /// is offered two if that's all there is. Save any changes before calling this.
    /// </summary>
    public async Task AdvanceLineAsync(EventSales sales, CancellationToken ct)
    {
        if (sales.Closed) return;
        var line = await db.Waiting.Where(w => w.EventId == sales.EventId && w.Status == WaitingStatus.Waiting).OrderBy(w => w.CreatedAtUtc).ThenBy(w => w.Id).ToListAsync(ct);
        if (line.Count == 0) return;

        var e = (await sender.Send(new GetEventsQuery([sales.EventId]), ct))[sales.EventId];
        if (e.Status != EventStatus.Published || e.EndsAtUtc <= Now) return;

        var seats = await CountAsync(sales, ct);
        var busy = (await db.Orders.Where(o => o.EventId == sales.EventId && o.Status == OrderStatus.Held && o.BuyerId != null)
            .Select(o => o.BuyerId!.Value).ToListAsync(ct)).ToHashSet();

        List<(WaitingEntry Entry, int Quantity)> offers = [];
        foreach (var entry in line)
        {
            var type = seats.Types[entry.TicketTypeId];
            // Someone with an open hold keeps their place and gets the next free seat.
            if (!type.IsOnSale(Now) || busy.Contains(entry.UserId)) continue;
            var quantity = Math.Min(Math.Min(entry.Quantity, type.MaxPerOrder), seats.Free(type.Id));
            if (quantity == 0) continue;
            seats.Take(type.Id, quantity);
            busy.Add(entry.UserId);
            offers.Add((entry, quantity));
        }
        if (offers.Count == 0) return;

        var users = await sender.Send(new GetUsersQuery([.. offers.Select(o => o.Entry.UserId)]), ct);
        foreach (var (entry, quantity) in offers)
        {
            var type = seats.Types[entry.TicketTypeId];
            var order = NewHold(sales, users[entry.UserId], [(type, quantity)]);
            order.FromWaitingList = true;
            order.Raise(new WaitingListOffer(order.Id, sales.EventId, entry.UserId, type.Name, quantity, order.HoldExpiresAtUtc));
            entry.Status = WaitingStatus.Offered;
            entry.OrderId = order.Id;
        }
        await db.SaveChangesAsync(ct);
    }

    public Order NewHold(EventSales sales, UserInfo buyer, IEnumerable<(TicketType Type, int Quantity)> items)
    {
        var order = new Order
        {
            Reference = $"TU-{Tokens.Create(8)}",
            EventId = sales.EventId,
            BuyerId = buyer.Id,
            BuyerName = buyer.Name,
            BuyerEmail = buyer.Email,
            Status = OrderStatus.Held,
            HoldExpiresAtUtc = Now + HoldTime,
            Currency = sales.Currency,
            Lines = [.. items.Select(i => new OrderLine { TicketTypeId = i.Type.Id, TypeName = i.Type.Name, Quantity = i.Quantity, UnitPrice = i.Type.Price })]
        };
        db.Orders.Add(order);
        return order;
    }

    /// <summary>Turns an order into real tickets, one per seat.</summary>
    public async Task CompleteAsync(Order order, CancellationToken ct)
    {
        order.Status = OrderStatus.Completed;
        order.CompletedAtUtc = Now;
        foreach (var line in order.Lines)
        {
            var paid = line.Quantity * line.UnitPrice - line.Discount;
            for (var i = 0; i < line.Quantity; i++)
            {
                // Split the amount so the tickets always add up to exactly what was paid.
                var share = paid * (i + 1) / line.Quantity - paid * i / line.Quantity;
                db.Tickets.Add(new Ticket
                {
                    OrderId = order.Id,
                    EventId = order.EventId,
                    TicketTypeId = line.TicketTypeId,
                    TypeName = line.TypeName,
                    HolderId = order.BuyerId,
                    HolderName = order.BuyerName,
                    HolderEmail = order.BuyerEmail,
                    Code = Tokens.Create(16),
                    PricePaid = share
                });
            }
        }
        if (order.FromWaitingList && await db.Waiting.FirstOrDefaultAsync(w => w.OrderId == order.Id, ct) is { } entry) entry.Status = WaitingStatus.Bought;

        order.Raise(new OrderCompleted(order.Id, order.Reference, order.EventId, order.BuyerId, order.BuyerEmail, order.BuyerName, order.Channel, order.Currency,
            [.. order.Lines.Select(l => new SoldLine(l.TicketTypeId, l.TypeName, l.Quantity, l.Quantity * l.UnitPrice, l.Discount))], order.PromoCode, Now));
    }

    /// <summary>Stops tickets from working and asks Payments to send the money back. The seats are free again.</summary>
    public void Refund(Order order, IReadOnlyList<Ticket> tickets, string reason)
    {
        foreach (var ticket in tickets) ticket.Status = ticket.PricePaid > 0 ? TicketStatus.Refunding : TicketStatus.Cancelled;
        order.Raise(new TicketsRefunded(Guid.CreateVersion7(), order.Id, order.EventId, order.Channel, order.Currency,
            [.. tickets.Select(t => new RefundedTicket(t.Id, t.TicketTypeId, t.PricePaid))], reason, Now));
        UpdateStatus(order);
    }

    /// <summary>Works out an order's status from its tickets.</summary>
    public static void UpdateStatus(Order order)
    {
        var gone = order.Tickets.Count(t => t.Status is not (TicketStatus.Valid or TicketStatus.Used));
        order.Status = gone == 0 ? OrderStatus.Completed
            : gone < order.Tickets.Count ? OrderStatus.PartlyRefunded
            : order.Tickets.Any(t => t.Status == TicketStatus.Refunding) ? OrderStatus.Refunding
            : OrderStatus.Refunded;
    }
}
