using System.Security.Cryptography;
using System.Text;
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

public sealed record InviteRequest(string Email, OrganizerRole Role, List<Guid>? EventIds);
public sealed record InviteResponse(Guid Id, string Email, OrganizerRole Role, List<Guid> EventIds, DateTime ExpiresAtUtc);
public sealed record InvitePreview(string OrganizerName, string Email, OrganizerRole Role);
public sealed record AcceptInviteRequest(string Token);

internal static class InviteToken
{
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

internal sealed record SendInviteCommand(Guid OrganizerId, string Email, OrganizerRole Role, List<Guid> EventIds) : IRequest<Result<InviteResponse>>;

internal sealed class SendInviteValidator : AbstractValidator<SendInviteCommand>
{
    public SendInviteValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Role).IsInEnum();
        RuleFor(x => x.EventIds).NotEmpty().When(x => x.Role == OrganizerRole.GateStaff).WithMessage("Pick at least one event for gate staff.");
    }
}

internal sealed class SendInviteHandler(OrganizersDbContext db, IOrganizerAccess access, ICurrentUser user, ISender sender, TimeProvider clock)
    : IRequestHandler<SendInviteCommand, Result<InviteResponse>>
{
    private const int DaysValid = 7;

    public async Task<Result<InviteResponse>> Handle(SendInviteCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.OrganizerId, Permission.ManageTeam, ct: ct);
        if (!allowed.IsSuccess) return allowed;

        var email = request.Email.Trim();
        if (await sender.Send(new FindUserByEmailQuery(email), ct) is { } existing
            && await db.Members.AnyAsync(m => m.OrganizerId == request.OrganizerId && m.UserId == existing.Id, ct))
            return Result.Conflict("They are already in this team.");

        // A new invite replaces older ones, so only the latest link works.
        db.Invites.RemoveRange(await db.Invites
            .Where(i => i.OrganizerId == request.OrganizerId && i.AcceptedAtUtc == null && i.Email.ToLower() == email.ToLower()).ToListAsync(ct));

        var token = Tokens.Create(40);
        var invite = new Invite
        {
            OrganizerId = request.OrganizerId,
            Email = email,
            Role = request.Role,
            EventIds = request.Role == OrganizerRole.GateStaff ? request.EventIds.Distinct().ToList() : [],
            TokenHash = InviteToken.Hash(token),
            ExpiresAtUtc = clock.GetUtcNow().UtcDateTime.AddDays(DaysValid)
        };
        var organizer = await db.Organizers.AsNoTracking().SingleAsync(o => o.Id == request.OrganizerId, ct);
        var me = (await sender.Send(new GetUsersQuery([user.RequiredId]), ct)).Values.First();
        invite.Raise(new TeamInviteSent(email, organizer.Name, request.Role, me.Name, token));
        db.Invites.Add(invite);
        await db.SaveChangesAsync(ct);
        return new InviteResponse(invite.Id, invite.Email, invite.Role, invite.EventIds, invite.ExpiresAtUtc);
    }
}

internal sealed record ListInvitesQuery(Guid OrganizerId) : IRequest<Result<List<InviteResponse>>>;

internal sealed class ListInvitesHandler(OrganizersDbContext db, IOrganizerAccess access, TimeProvider clock) : IRequestHandler<ListInvitesQuery, Result<List<InviteResponse>>>
{
    public async Task<Result<List<InviteResponse>>> Handle(ListInvitesQuery request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.OrganizerId, Permission.ManageTeam, ct: ct);
        if (!allowed.IsSuccess) return allowed;
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.Invites.AsNoTracking()
            .Where(i => i.OrganizerId == request.OrganizerId && i.AcceptedAtUtc == null && i.ExpiresAtUtc > now)
            .OrderBy(i => i.CreatedAtUtc)
            .Select(i => new InviteResponse(i.Id, i.Email, i.Role, i.EventIds, i.ExpiresAtUtc)).ToListAsync(ct);
    }
}

internal sealed record CancelInviteCommand(Guid OrganizerId, Guid InviteId) : IRequest<Result>;

internal sealed class CancelInviteHandler(OrganizersDbContext db, IOrganizerAccess access) : IRequestHandler<CancelInviteCommand, Result>
{
    public async Task<Result> Handle(CancelInviteCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.OrganizerId, Permission.ManageTeam, ct: ct);
        if (!allowed.IsSuccess) return allowed;
        var invite = await db.Invites.FirstOrDefaultAsync(i => i.Id == request.InviteId && i.OrganizerId == request.OrganizerId && i.AcceptedAtUtc == null, ct);
        if (invite is null) return Result.NotFound();
        db.Invites.Remove(invite);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed record PreviewInviteQuery(string Token) : IRequest<Result<InvitePreview>>;

internal sealed class PreviewInviteHandler(OrganizersDbContext db, TimeProvider clock) : IRequestHandler<PreviewInviteQuery, Result<InvitePreview>>
{
    public async Task<Result<InvitePreview>> Handle(PreviewInviteQuery request, CancellationToken ct)
    {
        var hash = InviteToken.Hash(request.Token);
        var now = clock.GetUtcNow().UtcDateTime;
        var preview = await (from i in db.Invites
                             join o in db.Organizers on i.OrganizerId equals o.Id
                             where i.TokenHash == hash && i.AcceptedAtUtc == null && i.ExpiresAtUtc > now
                             select new InvitePreview(o.Name, i.Email, i.Role)).FirstOrDefaultAsync(ct);
        return preview is null ? Result.NotFound("This invite was used, cancelled or has expired.") : preview;
    }
}

internal sealed record AcceptInviteCommand(Guid UserId, string Token) : IRequest<Result<Guid>>;

internal sealed class AcceptInviteHandler(OrganizersDbContext db, ISender sender, TimeProvider clock) : IRequestHandler<AcceptInviteCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AcceptInviteCommand request, CancellationToken ct)
    {
        var hash = InviteToken.Hash(request.Token);
        var now = clock.GetUtcNow().UtcDateTime;
        var invite = await db.Invites.FirstOrDefaultAsync(i => i.TokenHash == hash && i.AcceptedAtUtc == null && i.ExpiresAtUtc > now, ct);
        if (invite is null) return Result.NotFound("This invite was used, cancelled or has expired.");

        // A forwarded link must not let someone else in.
        var me = (await sender.Send(new GetUsersQuery([request.UserId]), ct)).Values.First();
        if (!string.Equals(me.Email, invite.Email, StringComparison.OrdinalIgnoreCase))
            return Result.Forbidden($"This invite is for {invite.Email}. Sign in with that email to accept it.");

        invite.AcceptedAtUtc = now;
        if (!await db.Members.AnyAsync(m => m.OrganizerId == invite.OrganizerId && m.UserId == request.UserId, ct))
            db.Members.Add(new Member { OrganizerId = invite.OrganizerId, UserId = request.UserId, Role = invite.Role, EventIds = invite.EventIds });
        await db.SaveChangesAsync(ct);
        return invite.OrganizerId;
    }
}

internal sealed class InviteEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/organizers/{organizerId:guid}/invites", async (Guid organizerId, InviteRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SendInviteCommand(organizerId, body.Email, body.Role, body.EventIds ?? []), ct)).ToApiResult())
            .RequireAuthorization().Returns<InviteResponse>().ProducesProblem(409)
            .WithName("SendInvite").WithTags("Team").WithSummary("Invite someone by email");

        app.MapGet("/organizers/{organizerId:guid}/invites", async (Guid organizerId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListInvitesQuery(organizerId), ct)).ToApiResult())
            .RequireAuthorization().Returns<List<InviteResponse>>()
            .WithName("ListInvites").WithTags("Team").WithSummary("Invites nobody has accepted yet");

        app.MapDelete("/organizers/{organizerId:guid}/invites/{inviteId:guid}", async (Guid organizerId, Guid inviteId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CancelInviteCommand(organizerId, inviteId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("CancelInvite").WithTags("Team").WithSummary("Cancel an invite");

        app.MapGet("/invites/{token}", async (string token, ISender sender, CancellationToken ct) =>
                (await sender.Send(new PreviewInviteQuery(token), ct)).ToApiResult())
            .RequireRateLimiting(RateLimits.Login).Returns<InvitePreview>()
            .WithName("PreviewInvite").WithTags("Team").WithSummary("See what an invite is for");

        app.MapPost("/invites/accept", async (AcceptInviteRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new AcceptInviteCommand(user.RequiredId, body.Token), ct)).ToApiResult())
            .RequireAuthorization().RequireRateLimiting(RateLimits.Login).Returns<Guid>()
            .WithName("AcceptInvite").WithTags("Team").WithSummary("Join a team. Returns the organizer's ID");
    }
}
