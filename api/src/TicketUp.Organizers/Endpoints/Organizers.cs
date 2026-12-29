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

namespace TicketUp.Organizers.Endpoints;

public sealed record OrganizerRequest(string Name, string ContactEmail);
public sealed record MyOrganizerResponse(Guid Id, string Name, string ContactEmail, OrganizerRole Role, List<Guid> EventIds, List<Permission> Permissions);
public sealed record OrganizerListItem(Guid Id, string Name, string ContactEmail, DateTime CreatedAtUtc);

internal sealed record ListMyOrganizersQuery(Guid UserId) : IRequest<Result<List<MyOrganizerResponse>>>;

internal sealed class ListMyOrganizersHandler(OrganizersDbContext db) : IRequestHandler<ListMyOrganizersQuery, Result<List<MyOrganizerResponse>>>
{
    public async Task<Result<List<MyOrganizerResponse>>> Handle(ListMyOrganizersQuery request, CancellationToken ct)
    {
        var rows = await (from m in db.Members.AsNoTracking()
                          join o in db.Organizers on m.OrganizerId equals o.Id
                          where m.UserId == request.UserId
                          orderby o.Name
                          select new { o.Id, o.Name, o.ContactEmail, m.Role, m.EventIds }).ToListAsync(ct);
        return rows.Select(r => new MyOrganizerResponse(r.Id, r.Name, r.ContactEmail, r.Role, r.EventIds,
            Enum.GetValues<Permission>().Where(p => r.Role.Allows(p)).ToList())).ToList();
    }
}

internal sealed record CreateOrganizerCommand(Guid UserId, string Name, string ContactEmail) : IRequest<Result<Guid>>;

internal sealed class CreateOrganizerValidator : AbstractValidator<CreateOrganizerCommand>
{
    public CreateOrganizerValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.ContactEmail).NotEmpty().EmailAddress().MaximumLength(256);
    }
}

internal sealed class CreateOrganizerHandler(OrganizersDbContext db) : IRequestHandler<CreateOrganizerCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateOrganizerCommand request, CancellationToken ct)
    {
        var organizer = new Organizer { Name = request.Name.Trim(), ContactEmail = request.ContactEmail.Trim() };
        db.Organizers.Add(organizer);
        db.Members.Add(new Member { OrganizerId = organizer.Id, UserId = request.UserId, Role = OrganizerRole.Owner });
        await db.SaveChangesAsync(ct);
        return Result.Created(organizer.Id, $"/api/v1/organizers/{organizer.Id}");
    }
}

internal sealed record UpdateOrganizerCommand(Guid Id, string Name, string ContactEmail) : IRequest<Result>;

internal sealed class UpdateOrganizerValidator : AbstractValidator<UpdateOrganizerCommand>
{
    public UpdateOrganizerValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.ContactEmail).NotEmpty().EmailAddress().MaximumLength(256);
    }
}

internal sealed class UpdateOrganizerHandler(OrganizersDbContext db, IOrganizerAccess access) : IRequestHandler<UpdateOrganizerCommand, Result>
{
    public async Task<Result> Handle(UpdateOrganizerCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.Id, Permission.EditOrganizer, ct: ct);
        if (!allowed.IsSuccess) return allowed;

        var organizer = await db.Organizers.SingleAsync(o => o.Id == request.Id, ct);
        organizer.Name = request.Name.Trim();
        organizer.ContactEmail = request.ContactEmail.Trim();
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed record ListAllOrganizersQuery(string? Search, int? Page, int? PageSize) : IRequest<Result<PagedList<OrganizerListItem>>>;

internal sealed class ListAllOrganizersHandler(OrganizersDbContext db) : IRequestHandler<ListAllOrganizersQuery, Result<PagedList<OrganizerListItem>>>
{
    public async Task<Result<PagedList<OrganizerListItem>>> Handle(ListAllOrganizersQuery request, CancellationToken ct)
    {
        var query = db.Organizers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var pattern = $"%{LikeText.Escape(request.Search.Trim())}%";
            query = query.Where(o => EF.Functions.ILike(o.Name, pattern) || EF.Functions.ILike(o.ContactEmail, pattern));
        }
        return await query.OrderBy(o => o.Name).ThenBy(o => o.Id)
            .Select(o => new OrganizerListItem(o.Id, o.Name, o.ContactEmail, o.CreatedAtUtc))
            .ToPagedAsync(request.Page, request.PageSize, ct);
    }
}

internal sealed class OrganizerEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/organizers", async (ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListMyOrganizersQuery(user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().Returns<List<MyOrganizerResponse>>()
            .WithName("ListMyOrganizers").WithTags("Organizers").WithSummary("Teams you belong to, with your role");

        app.MapPost("/organizers", async (OrganizerRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CreateOrganizerCommand(user.RequiredId, body.Name, body.ContactEmail), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>(201)
            .WithName("CreateOrganizer").WithTags("Organizers").WithSummary("Start an organizer account. You become its owner");

        app.MapPut("/organizers/{organizerId:guid}", async (Guid organizerId, OrganizerRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new UpdateOrganizerCommand(organizerId, body.Name, body.ContactEmail), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("UpdateOrganizer").WithTags("Organizers").WithSummary("Change the organizer's name or contact email");

        app.MapGet("/admin/organizers", async (string? search, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListAllOrganizersQuery(search, page, pageSize), ct)).ToApiResult())
            .RequireAuthorization(Policies.Admin).Returns<PagedList<OrganizerListItem>>()
            .WithName("ListAllOrganizers").WithTags("Admin").WithSummary("Every organizer");
    }
}
