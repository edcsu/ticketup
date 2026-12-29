using Ardalis.Result;
using MediatR;
using TicketUp.SharedKernel;

namespace TicketUp.Ticketing.Contracts;

public enum SalesChannel { Online, GuestList, BoxOffice }
public enum TicketStatus { Valid, Used, Refunding, Refunded, Cancelled }

// ---- Events ----

/// <param name="Gross">Price before discount.</param>
public sealed record SoldLine(Guid TicketTypeId, string TypeName, int Quantity, long Gross, long Discount);

/// <summary>An order is paid or free, and its tickets exist.</summary>
public sealed record OrderCompleted(
    Guid OrderId, string Reference, Guid EventId, Guid? BuyerId, string BuyerEmail, string BuyerName, SalesChannel Channel, string Currency,
    IReadOnlyList<SoldLine> Lines, string? PromoCode, DateTime CompletedAtUtc) : IntegrationEvent
{
    public long Total => Lines.Sum(l => l.Gross - l.Discount);
}

/// <summary>A hold ended without a sale.</summary>
public sealed record OrderEnded(Guid OrderId, Guid EventId) : IntegrationEvent;

public sealed record RefundedTicket(Guid TicketId, Guid TicketTypeId, long Amount);

/// <summary>These tickets no longer work and their money should go back.</summary>
public sealed record TicketsRefunded(
    Guid RefundId, Guid OrderId, Guid EventId, SalesChannel Channel, string Currency, IReadOnlyList<RefundedTicket> Tickets, string Reason,
    DateTime RequestedAtUtc) : IntegrationEvent
{
    public long Total => Tickets.Sum(t => t.Amount);
}

/// <summary>Money arrived that can't be used: the seats are gone, or the order was already paid.</summary>
public sealed record PaymentNotNeeded(Guid PaymentId, Guid OrderId, string Reason) : IntegrationEvent;

public sealed record WaitingListOffer(Guid OrderId, Guid EventId, Guid UserId, string TypeName, int Quantity, DateTime ExpiresAtUtc) : IntegrationEvent;

/// <summary>Everyone to tell when an event is cancelled.</summary>
public sealed record CancelledEventAudience(
    Guid EventId, IReadOnlyList<Guid> HolderIds, IReadOnlyList<string> GuestEmails, IReadOnlyList<Guid> WaitingIds) : IntegrationEvent;

// ---- Requests from other modules ----

public sealed record CheckoutOrder(Guid OrderId, string Reference, Guid EventId, long Total, string Currency, DateTime ExpiresAtUtc);

/// <summary>Checks an order can be paid by this person, and gives them more time once.</summary>
public sealed record PrepareCheckoutCommand(Guid OrderId, Guid UserId) : IRequest<Result<CheckoutOrder>>;

/// <summary>The same details without starting checkout. Null if this person has no order with that ID.</summary>
public sealed record GetCheckoutOrderQuery(Guid OrderId, Guid UserId) : IRequest<CheckoutOrder?>;

public sealed record OrderBuyer(Guid? BuyerId, string Name, string Email, string Reference, Guid EventId);
public sealed record GetOrderBuyersQuery(IReadOnlyCollection<Guid> OrderIds) : IRequest<IReadOnlyDictionary<Guid, OrderBuyer>>;

/// <summary>Changes an event's currency, unless someone has already started an order.</summary>
public sealed record SetEventCurrencyCommand(Guid EventId, string Currency) : IRequest<Result>;

public sealed record EventSalesInfo(long? LowestPrice, bool SoldOut);
public sealed record GetSalesInfoQuery(IReadOnlyCollection<Guid> EventIds) : IRequest<IReadOnlyDictionary<Guid, EventSalesInfo>>;

/// <summary>True if they hold a ticket that still works or was already used at the gate.</summary>
public sealed record HoldsTicketQuery(Guid EventId, Guid UserId) : IRequest<bool>;

public sealed record TicketHolders(IReadOnlyList<Guid> UserIds, IReadOnlyList<string> GuestEmails);
public sealed record GetTicketHoldersQuery(Guid EventId) : IRequest<TicketHolders>;

/// <summary>Gives free tickets that come out of the same seats as normal sales.</summary>
public sealed record IssueGuestTicketsCommand(Guid EventId, Guid TicketTypeId, string Name, string Email, int Quantity) : IRequest<Result<Guid>>;

public sealed record TicketTypeInfo(Guid Id, string Name, long Price);
public sealed record GetTicketTypesQuery(Guid EventId) : IRequest<IReadOnlyList<TicketTypeInfo>>;

public sealed record TicketInfo(Guid Id, Guid EventId, Guid TicketTypeId, string TypeName, string HolderName, string HolderEmail, TicketStatus Status, string Code);
public sealed record FindTicketQuery(string Code) : IRequest<TicketInfo?>;

/// <summary>Marks a valid ticket as used. Returns false if it isn't valid any more, so only one gate can win.</summary>
public sealed record UseTicketCommand(Guid TicketId) : IRequest<bool>;
public sealed record UndoUseTicketCommand(Guid TicketId) : IRequest<bool>;

public sealed record TicketCounts(int Sold, int Used);
public sealed record CountTicketsQuery(Guid EventId) : IRequest<TicketCounts>;
