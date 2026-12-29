using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Ticketing;

/// <summary>One row per event. Locking it is how we stop two people buying the same seat.</summary>
internal sealed class EventSales : Entity
{
    public Guid EventId { get; set; }

    /// <summary>A limit across all ticket types, or null for no extra limit.</summary>
    public int? Capacity { get; set; }
    public required string Currency { get; set; }

    /// <summary>True once the event is cancelled. Nothing can be sold after that.</summary>
    public bool Closed { get; set; }
}

internal sealed class TicketType : Entity
{
    public Guid EventId { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public long Price { get; set; }
    public int Quantity { get; set; }
    public int MaxPerOrder { get; set; }
    public DateTime? SalesStartUtc { get; set; }
    public DateTime? SalesEndUtc { get; set; }
    public int Position { get; set; }

    /// <summary>Taken off sale. We keep it because old tickets still point to it.</summary>
    public bool Archived { get; set; }

    public bool IsOnSale(DateTime now) => !Archived && (SalesStartUtc is null || SalesStartUtc <= now) && (SalesEndUtc is null || SalesEndUtc > now);
}

public enum OrderStatus { Held, Completed, Expired, Cancelled, PartlyRefunded, Refunding, Refunded }

internal sealed class Order : Entity
{
    public required string Reference { get; set; }
    public Guid EventId { get; set; }

    /// <summary>Empty for guests who don't have an account yet.</summary>
    public Guid? BuyerId { get; set; }
    public required string BuyerName { get; set; }
    public required string BuyerEmail { get; set; }
    public SalesChannel Channel { get; set; }
    public OrderStatus Status { get; set; }
    public DateTime HoldExpiresAtUtc { get; set; }

    /// <summary>True once the buyer started to pay. The price is fixed from then on.</summary>
    public bool CheckoutStarted { get; set; }
    public bool FromWaitingList { get; set; }
    public required string Currency { get; set; }
    public string? PromoCode { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
    public List<Ticket> Tickets { get; set; } = [];

    public long Total => Lines.Sum(l => l.Quantity * l.UnitPrice - l.Discount);
}

internal sealed class OrderLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrderId { get; set; }
    public Guid TicketTypeId { get; set; }
    public required string TypeName { get; set; }
    public int Quantity { get; set; }
    public long UnitPrice { get; set; }
    public long Discount { get; set; }
}

internal sealed class Ticket : Entity
{
    public Guid OrderId { get; set; }
    public Guid EventId { get; set; }
    public Guid TicketTypeId { get; set; }
    public required string TypeName { get; set; }
    public Guid? HolderId { get; set; }
    public required string HolderName { get; set; }
    public required string HolderEmail { get; set; }

    /// <summary>What the QR shows. Anyone who has it can get in, so it stays out of the audit trail.</summary>
    [AuditMask]
    public required string Code { get; set; }
    public long PricePaid { get; set; }
    public TicketStatus Status { get; set; }
}

internal enum WaitingStatus { Waiting, Offered, Bought, Missed, Left }

internal sealed class WaitingEntry : Entity
{
    public Guid EventId { get; set; }
    public Guid TicketTypeId { get; set; }
    public Guid UserId { get; set; }
    public int Quantity { get; set; }
    public WaitingStatus Status { get; set; }
    public Guid? OrderId { get; set; }
}
