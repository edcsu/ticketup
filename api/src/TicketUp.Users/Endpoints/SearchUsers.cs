using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Users.Endpoints;

public sealed record UserListItem(Guid Id, string FullName, string Email, bool EmailConfirmed, DateTime CreatedAtUtc);

internal sealed record SearchUsersQuery(string? Search, int? Page, int? PageSize) : IRequest<Result<PagedList<UserListItem>>>;

internal sealed class SearchUsersHandler(UsersDbContext db) : IRequestHandler<SearchUsersQuery, Result<PagedList<UserListItem>>>
{
    public async Task<Result<PagedList<UserListItem>>> Handle(SearchUsersQuery request, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var pattern = $"%{LikeText.Escape(request.Search.Trim())}%";
            query = query.Where(u => EF.Functions.ILike(u.FullName, pattern) || EF.Functions.ILike(u.Email!, pattern));
        }
        return await query.OrderBy(u => u.FullName).ThenBy(u => u.Id)
            .Select(u => new UserListItem(u.Id, u.FullName, u.Email!, u.EmailConfirmed, u.CreatedAtUtc))
            .ToPagedAsync(request.Page, request.PageSize, ct);
    }
}

internal sealed class SearchUsers : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/admin/users",
            async (string? search, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SearchUsersQuery(search, page, pageSize), ct)).ToApiResult())
        .RequireAuthorization(Policies.Admin).Returns<PagedList<UserListItem>>()
        .WithName("SearchUsers").WithTags("Admin").WithSummary("Find people by name or email");
}
