using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;

namespace TicketUp.Events;

internal sealed class Event : Entity
{
    public Guid OrganizerId { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public required string Venue { get; set; }
    public DateTime StartsAtUtc { get; set; }
    public DateTime EndsAtUtc { get; set; }
    public string Currency { get; set; } = Money.DefaultCurrency;
    public EventStatus Status { get; set; }
    public Guid? CoverId { get; set; }

    public EventInfo ToInfo() => new(Id, OrganizerId, Name, Venue, StartsAtUtc, EndsAtUtc, Currency, Status);
}
