using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Users.Contracts;

namespace TicketUp.Organizers.Endpoints;

public sealed record MemberResponse(Guid Id, Guid UserId, string Name, string Email, OrganizerRole Role, List<Guid> EventIds);
public sealed record UpdateMemberRequest(OrganizerRole Role, List<Guid>? EventIds);

internal sealed record ListMembersQuery(Guid OrganizerId) : IRequest<Result<List<MemberResponse>>>;

internal sealed class ListMembersHandler(OrganizersDbContext db, IOrganizerAccess access, ISender sender) : IRequestHandler<ListMembersQuery, Result<List<MemberResponse>>>
{
    public async Task<Result<List<MemberResponse>>> Handle(ListMembersQuery request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.OrganizerId, Permission.ManageTeam, ct: ct);
        if (!allowed.IsSuccess) return allowed;

        var members = await db.Members.AsNoTracking().Where(m => m.OrganizerId == request.OrganizerId).OrderBy(m => m.CreatedAtUtc).ToListAsync(ct);
        var users = await sender.Send(new GetUsersQuery([.. members.Select(m => m.UserId)]), ct);
        return members.Select(m => new MemberResponse(m.Id, m.UserId, users.GetValueOrDefault(m.UserId)?.Name ?? "Unknown",
            users.GetValueOrDefault(m.UserId)?.Email ?? "", m.Role, m.EventIds)).ToList();
    }
}

/// <param name="Role">The new role, or null to remove the person.</param>
internal sealed record ChangeMemberCommand(Guid OrganizerId, Guid MemberId, OrganizerRole? Role, List<Guid> EventIds) : IRequest<Result>;

internal sealed class ChangeMemberValidator : AbstractValidator<ChangeMemberCommand>
{
    public ChangeMemberValidator()
    {
        RuleFor(x => x.Role).IsInEnum();
        RuleFor(x => x.EventIds).NotEmpty().When(x => x.Role == OrganizerRole.GateStaff).WithMessage("Pick at least one event for gate staff.");
    }
}

internal sealed class ChangeMemberHandler(OrganizersDbContext db, IOrganizerAccess access, ICurrentUser user) : IRequestHandler<ChangeMemberCommand, Result>
{
    public async Task<Result> Handle(ChangeMemberCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockTeamAsync(request.OrganizerId, ct);

        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == request.MemberId && m.OrganizerId == request.OrganizerId, ct);

        // Anyone may leave a team. Every other change needs an owner.
        var leaving = request.Role is null && member?.UserId == user.RequiredId;
        var allowed = await access.RequireAsync(request.OrganizerId, leaving ? Permission.ViewOrganizer : Permission.ManageTeam, ct: ct);
        if (!allowed.IsSuccess) return allowed;
        if (member is null) return Result.NotFound();

        var losesOwner = member.Role == OrganizerRole.Owner && request.Role != OrganizerRole.Owner;
        if (losesOwner && await db.Members.CountAsync(m => m.OrganizerId == request.OrganizerId && m.Role == OrganizerRole.Owner, ct) == 1)
            return Result.Conflict("A team needs at least one owner. Make someone else an owner first.");

        if (request.Role is { } role)
        {
            member.Role = role;
            member.EventIds = role == OrganizerRole.GateStaff ? request.EventIds.Distinct().ToList() : [];
        }
        else db.Members.Remove(member);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }
}

internal sealed class MemberEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/organizers/{organizerId:guid}/members", async (Guid organizerId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListMembersQuery(organizerId), ct)).ToApiResult())
            .RequireAuthorization().Returns<List<MemberResponse>>()
            .WithName("ListMembers").WithTags("Team").WithSummary("Who is in the team");

        app.MapPut("/organizers/{organizerId:guid}/members/{memberId:guid}", async (Guid organizerId, Guid memberId, UpdateMemberRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ChangeMemberCommand(organizerId, memberId, body.Role, body.EventIds ?? []), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("UpdateMember").WithTags("Team").WithSummary("Change someone's role");

        app.MapDelete("/organizers/{organizerId:guid}/members/{memberId:guid}", async (Guid organizerId, Guid memberId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ChangeMemberCommand(organizerId, memberId, null, []), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("RemoveMember").WithTags("Team").WithSummary("Remove someone, or leave the team yourself");
    }
}
