using Ardalis.Result;
using MediatR;

namespace TicketUp.Promotions.Contracts;

public sealed record PromoLine(Guid TicketTypeId, int Quantity, long UnitPrice);

/// <summary>
/// Holds one use of a code for an order, so limits can't be beaten by paying at the same time.
/// Returns the discount for each line, in the same order.
/// </summary>
public sealed record ReservePromoCommand(
    Guid EventId, Guid OrderId, Guid UserId, string Code, IReadOnlyList<PromoLine> Lines, DateTime ExpiresAtUtc) : IRequest<Result<PromoReserved>>;

public sealed record PromoReserved(string Code, IReadOnlyList<long> Discounts);

public sealed record ReleasePromoCommand(Guid OrderId) : IRequest;

/// <summary>For a payment that came late: takes the use back if the code still has room.</summary>
public sealed record ReclaimPromoCommand(Guid OrderId) : IRequest<bool>;
