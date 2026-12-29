using Microsoft.AspNetCore.Identity;
using TicketUp.SharedKernel;
using TicketUp.Users.Contracts;

namespace TicketUp.Users;

internal sealed class AppUser : IdentityUser<Guid>, IAuditableEntity, IRaiseEvents
{
    private readonly List<IntegrationEvent> _events = [];

    public required string FullName { get; set; }
    public bool SmsEnabled { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? UpdatedBy { get; set; }

    IReadOnlyCollection<IntegrationEvent> IRaiseEvents.PendingEvents => _events;
    void IRaiseEvents.ClearEvents() => _events.Clear();
    public void Raise(IntegrationEvent e) => _events.Add(e);

    internal UserInfo ToInfo() => new(Id, FullName, Email!, EmailConfirmed, PhoneNumber, SmsEnabled && PhoneNumber is not null);
}
