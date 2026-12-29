using Ardalis.Result;
using MediatR;
using TicketUp.SharedKernel;

namespace TicketUp.Organizers.Contracts;

public enum OrganizerRole { Owner, Manager, Finance, GateStaff }

/// <summary>What someone may do for an organizer. Roles are made of these.</summary>
public enum Permission
{
    ViewOrganizer,
    EditOrganizer,
    ManageTeam,
    EditEvents,
    ManageTickets,
    ManagePromotions,
    ManageDocuments,
    ViewAttendees,
    ViewOrders,
    Refund,
    ViewReports,
    ViewMoney,
    EditPayoutDetails,
    CheckIn,
    UndoCheckIn
}

public interface IOrganizerAccess
{
    /// <summary>
    /// Checks the signed-in user. People outside the team get "not found", so they can't tell what exists.
    /// Gate staff also need to be assigned to the event.
    /// </summary>
    Task<Result> RequireAsync(Guid organizerId, Permission permission, Guid? eventId = null, CancellationToken ct = default);
}

public sealed record OrganizerInfo(Guid Id, string Name, string ContactEmail);

public sealed record GetOrganizersQuery(IReadOnlyCollection<Guid> Ids) : IRequest<IReadOnlyDictionary<Guid, OrganizerInfo>>;

/// <summary>The user IDs of everyone with one of these roles.</summary>
public sealed record GetTeamQuery(Guid OrganizerId, params OrganizerRole[] Roles) : IRequest<IReadOnlyList<Guid>>;

public sealed record TeamInviteSent(string Email, string OrganizerName, OrganizerRole Role, string InvitedBy, string Token)
    : IntegrationEvent, ISensitiveEvent;
