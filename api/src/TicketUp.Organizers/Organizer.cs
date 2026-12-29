using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;

namespace TicketUp.Organizers;

internal sealed class Organizer : Entity
{
    public required string Name { get; set; }
    public required string ContactEmail { get; set; }
}

internal sealed class Member : Entity
{
    public Guid OrganizerId { get; set; }
    public Guid UserId { get; set; }
    public OrganizerRole Role { get; set; }

    /// <summary>Only used for gate staff: the events they may scan at.</summary>
    public List<Guid> EventIds { get; set; } = [];
}

internal sealed class Invite : Entity
{
    public Guid OrganizerId { get; set; }
    public required string Email { get; set; }
    public OrganizerRole Role { get; set; }
    public List<Guid> EventIds { get; set; } = [];

    /// <summary>We only keep a hash, so a leaked database can't be used to join teams.</summary>
    [AuditIgnore]
    public required string TokenHash { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
}
