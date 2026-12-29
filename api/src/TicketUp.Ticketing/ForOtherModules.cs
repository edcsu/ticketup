using Ardalis.Result;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;
using TicketUp.Ticketing.Contracts;
using TicketUp.Users.Contracts;

namespace TicketUp.Ticketing;

internal sealed class PrepareCheckoutHandler(TicketingDbContext db, SeatKeeper keeper) : IRequestHandler<PrepareCheckoutCommand, Result<CheckoutOrder>>
{
    public async Task<Result<CheckoutOrder>> Handle(PrepareCheckoutCommand request, CancellationToken ct)
    {
        var eventId = await db.Orders.Where(o => o.Id == request.OrderId && o.BuyerId == request.UserId).Select(o => (Guid?)o.EventId).FirstOrDefaultAsync(ct);
        if (eventId is null) return Result.NotFound();

        await using var change = await keeper.StartAsync(eventId.Value, ct);
        var sales = change.Sales;
        var order = await db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == request.OrderId, ct);

        if (order.Status != OrderStatus.Held || order.HoldExpiresAtUtc <= keeper.Now || sales.Closed)
            return Result.Conflict(order.Status == OrderStatus.Completed ? "This order is already paid." : "Your hold has ended. Please start again.");
        if (order.Total == 0) return Result.Conflict("This order is free, so there is nothing to pay.");

        if (!order.CheckoutStarted)
        {
            order.CheckoutStarted = true;
            order.HoldExpiresAtUtc = keeper.Now + keeper.CheckoutTime;
            await db.SaveChangesAsync(ct);
        }
        await change.CommitAsync(ct);
        return new CheckoutOrder(order.Id, order.Reference, order.EventId, order.Total, order.Currency, order.HoldExpiresAtUtc);
    }
}

internal sealed class OrderLookups(TicketingDbContext db)
    : IRequestHandler<GetCheckoutOrderQuery, CheckoutOrder?>, IRequestHandler<GetOrderBuyersQuery, IReadOnlyDictionary<Guid, OrderBuyer>>
{
    public async Task<CheckoutOrder?> Handle(GetCheckoutOrderQuery request, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == request.OrderId && o.BuyerId == request.UserId, ct);
        return order is null ? null : new CheckoutOrder(order.Id, order.Reference, order.EventId, order.Total, order.Currency, order.HoldExpiresAtUtc);
    }

    public async Task<IReadOnlyDictionary<Guid, OrderBuyer>> Handle(GetOrderBuyersQuery request, CancellationToken ct)
        => await db.Orders.AsNoTracking().Where(o => request.OrderIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => new OrderBuyer(o.BuyerId, o.BuyerName, o.BuyerEmail, o.Reference, o.EventId), ct);
}

internal sealed class SetEventCurrencyHandler(TicketingDbContext db, SeatKeeper keeper) : IRequestHandler<SetEventCurrencyCommand, Result>
{
    public async Task<Result> Handle(SetEventCurrencyCommand request, CancellationToken ct)
    {
        await using var change = await keeper.StartAsync(request.EventId, ct);
        var sales = change.Sales;
        if (sales.Currency != request.Currency)
        {
            if (await db.Orders.AnyAsync(o => o.EventId == request.EventId, ct))
                return Result.Conflict("People have already ordered tickets, so the currency can't change.");
            sales.Currency = request.Currency;
            await db.SaveChangesAsync(ct);
        }
        await change.CommitAsync(ct);
        return Result.Success();
    }
}

internal sealed class GetSalesInfoHandler(TicketingDbContext db) : IRequestHandler<GetSalesInfoQuery, IReadOnlyDictionary<Guid, EventSalesInfo>>
{
    public async Task<IReadOnlyDictionary<Guid, EventSalesInfo>> Handle(GetSalesInfoQuery request, CancellationToken ct)
    {
        var types = await db.TicketTypes.AsNoTracking().Where(t => request.EventIds.Contains(t.EventId) && !t.Archived).ToListAsync(ct);
        var caps = await db.EventSales.AsNoTracking().Where(s => request.EventIds.Contains(s.EventId)).ToDictionaryAsync(s => s.EventId, s => s.Capacity, ct);
        var sold = await db.Tickets.Where(t => request.EventIds.Contains(t.EventId) && (t.Status == TicketStatus.Valid || t.Status == TicketStatus.Used))
            .GroupBy(t => t.TicketTypeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        return types.GroupBy(t => t.EventId).ToDictionary(g => g.Key, g =>
        {
            var cap = caps.GetValueOrDefault(g.Key);
            var full = g.All(t => sold.GetValueOrDefault(t.Id) >= t.Quantity) || (cap is not null && g.Sum(t => sold.GetValueOrDefault(t.Id)) >= cap);
            return new EventSalesInfo(g.Min(t => t.Price), full);
        });
    }
}

internal sealed class HoldsTicketHandler(TicketingDbContext db) : IRequestHandler<HoldsTicketQuery, bool>
{
    public Task<bool> Handle(HoldsTicketQuery request, CancellationToken ct) => db.Tickets.AnyAsync(t =>
        t.EventId == request.EventId && t.HolderId == request.UserId && (t.Status == TicketStatus.Valid || t.Status == TicketStatus.Used), ct);
}

internal sealed class GetTicketHoldersHandler(TicketingDbContext db) : IRequestHandler<GetTicketHoldersQuery, TicketHolders>
{
    public async Task<TicketHolders> Handle(GetTicketHoldersQuery request, CancellationToken ct)
    {
        var holders = await db.Tickets.Where(t => t.EventId == request.EventId && t.Status == TicketStatus.Valid)
            .Select(t => new { t.HolderId, t.HolderEmail }).Distinct().ToListAsync(ct);
        return new TicketHolders([.. holders.Select(h => h.HolderId).OfType<Guid>().Distinct()], [.. holders.Where(h => h.HolderId is null).Select(h => h.HolderEmail)]);
    }
}

internal sealed class IssueGuestTicketsHandler(TicketingDbContext db, SeatKeeper keeper, ISender sender, ILiveUpdates live) : IRequestHandler<IssueGuestTicketsCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(IssueGuestTicketsCommand request, CancellationToken ct)
    {
        var user = await sender.Send(new FindUserByEmailQuery(request.Email), ct);
        await using var change = await keeper.StartAsync(request.EventId, ct);
        var sales = change.Sales;
        if (sales.Closed) return Result.Conflict("This event was cancelled.");
        await keeper.ExpireAsync(request.EventId, ct);

        var seats = await keeper.CountAsync(sales, ct);
        if (!seats.Types.TryGetValue(request.TicketTypeId, out var type) || type.Archived) return Result.Invalid(ResultMapping.Error("ticketTypeId", "Pick a ticket type from this event."));
        if (seats.Free(type.Id) < request.Quantity) return Result.Conflict($"Only {seats.Free(type.Id)} seats are free for {type.Name}.");

        // Only link the account if they proved the email is theirs. Otherwise anyone could sign up with it and take the tickets.
        var order = new Order
        {
            Reference = $"TU-{Tokens.Create(8)}",
            EventId = request.EventId,
            BuyerId = user is { EmailConfirmed: true } ? user.Id : null,
            BuyerName = request.Name,
            BuyerEmail = request.Email,
            Channel = SalesChannel.GuestList,
            HoldExpiresAtUtc = keeper.Now,
            Currency = sales.Currency,
            Lines = [new OrderLine { TicketTypeId = type.Id, TypeName = type.Name, Quantity = request.Quantity, UnitPrice = 0 }]
        };
        db.Orders.Add(order);
        await keeper.CompleteAsync(order, ct);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return order.Id;
    }
}

internal sealed class GetTicketTypesHandler(TicketingDbContext db) : IRequestHandler<GetTicketTypesQuery, IReadOnlyList<TicketTypeInfo>>
{
    public async Task<IReadOnlyList<TicketTypeInfo>> Handle(GetTicketTypesQuery request, CancellationToken ct)
        => await db.TicketTypes.AsNoTracking().Where(t => t.EventId == request.EventId).OrderBy(t => t.Position)
            .Select(t => new TicketTypeInfo(t.Id, t.Name, t.Price)).ToListAsync(ct);
}

internal sealed class FindTicketHandler(TicketingDbContext db) : IRequestHandler<FindTicketQuery, TicketInfo?>
{
    public async Task<TicketInfo?> Handle(FindTicketQuery request, CancellationToken ct)
        => await db.Tickets.AsNoTracking().Where(t => t.Code == request.Code)
            .Select(t => new TicketInfo(t.Id, t.EventId, t.TicketTypeId, t.TypeName, t.HolderName, t.HolderEmail, t.Status, t.Code)).FirstOrDefaultAsync(ct);
}

/// <summary>Locks the ticket row, so two gates scanning at once get one pass and one "already used".</summary>
internal sealed class UseTicketHandler(TicketingDbContext db) : IRequestHandler<UseTicketCommand, bool>, IRequestHandler<UndoUseTicketCommand, bool>
{
    public Task<bool> Handle(UseTicketCommand request, CancellationToken ct) => SwitchAsync(request.TicketId, TicketStatus.Valid, TicketStatus.Used, ct);
    public Task<bool> Handle(UndoUseTicketCommand request, CancellationToken ct) => SwitchAsync(request.TicketId, TicketStatus.Used, TicketStatus.Valid, ct);

    private async Task<bool> SwitchAsync(Guid ticketId, TicketStatus from, TicketStatus to, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ticket = await db.Tickets.FromSql($"select * from ticketing.tickets where id = {ticketId} for update").SingleOrDefaultAsync(ct);
        if (ticket?.Status != from) return false;
        ticket.Status = to;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}

internal sealed class CountTicketsHandler(TicketingDbContext db) : IRequestHandler<CountTicketsQuery, TicketCounts>
{
    public async Task<TicketCounts> Handle(CountTicketsQuery request, CancellationToken ct)
    {
        var used = await db.Tickets.CountAsync(t => t.EventId == request.EventId && t.Status == TicketStatus.Used, ct);
        var valid = await db.Tickets.CountAsync(t => t.EventId == request.EventId && t.Status == TicketStatus.Valid, ct);
        return new TicketCounts(used + valid, used);
    }
}
