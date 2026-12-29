using Ardalis.Result;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;

namespace TicketUp.Organizers;

internal static class RolePermissions
{
    private static readonly HashSet<Permission> Manager =
    [
        Permission.ViewOrganizer, Permission.EditEvents, Permission.ManageTickets, Permission.ManagePromotions, Permission.ManageDocuments,
        Permission.ViewAttendees, Permission.ViewOrders, Permission.Refund, Permission.ViewReports, Permission.CheckIn, Permission.UndoCheckIn
    ];
    private static readonly HashSet<Permission> Finance = [Permission.ViewOrganizer, Permission.ViewOrders, Permission.ViewReports, Permission.ViewMoney];
    private static readonly HashSet<Permission> GateStaff = [Permission.ViewOrganizer, Permission.CheckIn];

    /// <summary>Site admins can look at money and reports and give refunds. They don't run other people's events.</summary>
    public static readonly HashSet<Permission> SiteAdmin =
        [Permission.ViewOrganizer, Permission.ViewOrders, Permission.ViewReports, Permission.ViewMoney, Permission.Refund];

    public static bool Allows(this OrganizerRole role, Permission permission) => role switch
    {
        OrganizerRole.Owner => true,
        OrganizerRole.Manager => Manager.Contains(permission),
        OrganizerRole.Finance => Finance.Contains(permission),
        OrganizerRole.GateStaff => GateStaff.Contains(permission),
        _ => false
    };
}

internal sealed class OrganizerAccess(OrganizersDbContext db, ICurrentUser user) : IOrganizerAccess
{
    public async Task<Result> RequireAsync(Guid organizerId, Permission permission, Guid? eventId, CancellationToken ct)
    {
        if (user.IsAdmin && RolePermissions.SiteAdmin.Contains(permission)) return Result.Success();

        var member = user.Id is { } id
            ? await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.OrganizerId == organizerId && m.UserId == id, ct)
            : null;
        if (member is null) return Result.NotFound();

        if (member.Role == OrganizerRole.GateStaff && eventId is { } e && !member.EventIds.Contains(e)) return Result.NotFound();
        return member.Role.Allows(permission) ? Result.Success() : Result.Forbidden("Your role in this team doesn't allow that.");
    }
}

internal sealed class GetOrganizersHandler(OrganizersDbContext db) : IRequestHandler<GetOrganizersQuery, IReadOnlyDictionary<Guid, OrganizerInfo>>
{
    public async Task<IReadOnlyDictionary<Guid, OrganizerInfo>> Handle(GetOrganizersQuery request, CancellationToken ct)
        => await db.Organizers.AsNoTracking().Where(o => request.Ids.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => new OrganizerInfo(o.Id, o.Name, o.ContactEmail), ct);
}

internal sealed class GetTeamHandler(OrganizersDbContext db) : IRequestHandler<GetTeamQuery, IReadOnlyList<Guid>>
{
    public async Task<IReadOnlyList<Guid>> Handle(GetTeamQuery request, CancellationToken ct)
        => await db.Members.AsNoTracking().Where(m => m.OrganizerId == request.OrganizerId && request.Roles.Contains(m.Role))
            .Select(m => m.UserId).ToListAsync(ct);
}
