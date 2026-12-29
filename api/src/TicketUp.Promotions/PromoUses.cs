using Ardalis.Result;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketUp.Promotions.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Promotions;

internal static class Discounts
{
    /// <summary>Works out the discount per line. An amount off is shared by price, and never goes below zero.</summary>
    public static List<long> For(PromoCode code, IReadOnlyList<PromoLine> lines)
    {
        var totals = lines.Select(l => code.TicketTypeIds.Count == 0 || code.TicketTypeIds.Contains(l.TicketTypeId) ? l.Quantity * l.UnitPrice : 0).ToList();
        if (code.Kind == DiscountKind.Percent) return totals.Select(t => Money.Share(t, (int)code.Value * 100)).ToList();

        var sum = totals.Sum();
        var off = Math.Min(code.Value, sum);
        List<long> discounts = [];
        long before = 0;
        foreach (var total in totals)
        {
            // Rounding each running total keeps the parts adding up to exactly the full discount.
            var after = before + total;
            discounts.Add(sum == 0 ? 0 : (long)((decimal)off * after / sum) - (long)((decimal)off * before / sum));
            before = after;
        }
        return discounts;
    }
}

internal sealed class PromoUseHandlers(PromotionsDbContext db, TimeProvider clock)
    : IRequestHandler<ReservePromoCommand, Result<PromoReserved>>, IRequestHandler<ReleasePromoCommand>, IRequestHandler<ReclaimPromoCommand, bool>
{
    public async Task<Result<PromoReserved>> Handle(ReservePromoCommand request, CancellationToken ct)
    {
        static Result<PromoReserved> No(string why) => Result.Invalid(ResultMapping.Error("code", why));
        var now = clock.GetUtcNow().UtcDateTime;
        var text = request.Code.ToUpperInvariant();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Locking the code means two people can't both take its last use.
        var code = await db.Codes.FromSql($"select * from promotions.promo_codes where event_id = {request.EventId} and code = {text} for update").SingleOrDefaultAsync(ct);
        if (code is null || !code.Active || code.StartsAtUtc > now) return No("This code doesn't work for this event.");
        if (code.EndsAtUtc <= now) return No("This code has expired.");

        var discounts = Discounts.For(code, request.Lines);
        if (discounts.Sum() == 0) return No("This code doesn't apply to the tickets you picked.");
        if (await FullForAsync(code, request.OrderId, request.UserId, now, ct) is { } reason) return No(reason);

        var use = await db.Uses.FirstOrDefaultAsync(u => u.OrderId == request.OrderId, ct);
        if (use is null)
        {
            use = new PromoUse { OrderId = request.OrderId };
            db.Uses.Add(use);
        }
        use.PromoCodeId = code.Id;
        use.UserId = request.UserId;
        use.Status = UseStatus.Reserved;
        use.ExpiresAtUtc = request.ExpiresAtUtc;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new PromoReserved(code.Code, discounts);
    }

    public async Task Handle(ReleasePromoCommand request, CancellationToken ct)
    {
        var use = await db.Uses.FirstOrDefaultAsync(u => u.OrderId == request.OrderId && u.Status == UseStatus.Reserved, ct);
        if (use is null) return;
        use.Status = UseStatus.Released;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> Handle(ReclaimPromoCommand request, CancellationToken ct)
    {
        var use = await db.Uses.FirstOrDefaultAsync(u => u.OrderId == request.OrderId, ct);
        if (use is null) return false;
        if (use.Status == UseStatus.Used) return true;

        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var code = await db.Codes.FromSql($"select * from promotions.promo_codes where id = {use.PromoCodeId} for update").SingleAsync(ct);
        if (await FullForAsync(code, request.OrderId, use.UserId, now, ct) is not null) return false;
        use.Status = UseStatus.Used;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Says why the code has no room for this order, or null if it does.</summary>
    private async Task<string?> FullForAsync(PromoCode code, Guid orderId, Guid userId, DateTime now, CancellationToken ct)
    {
        var others = db.Uses.Where(u => u.PromoCodeId == code.Id && u.OrderId != orderId
            && (u.Status == UseStatus.Used || (u.Status == UseStatus.Reserved && u.ExpiresAtUtc > now)));
        if (code.MaxUses is { } max && await others.CountAsync(ct) >= max) return "This code has been used up.";
        if (code.MaxUsesPerPerson is { } each && await others.CountAsync(u => u.UserId == userId, ct) >= each) return "You have already used this code.";
        return null;
    }
}

internal sealed class ConfirmPromoUse(PromotionsDbContext db) : InboxHandler<OrderCompleted, PromotionsDbContext>(db)
{
    protected override async Task HandleAsync(OrderCompleted e, CancellationToken ct)
    {
        if (e.PromoCode is not null && await Db.Uses.FirstOrDefaultAsync(u => u.OrderId == e.OrderId, ct) is { } use) use.Status = UseStatus.Used;
    }
}

internal sealed class ReleasePromoUse(PromotionsDbContext db) : InboxHandler<OrderEnded, PromotionsDbContext>(db)
{
    protected override async Task HandleAsync(OrderEnded e, CancellationToken ct)
    {
        if (await Db.Uses.FirstOrDefaultAsync(u => u.OrderId == e.OrderId && u.Status == UseStatus.Reserved, ct) is { } use) use.Status = UseStatus.Released;
    }
}
