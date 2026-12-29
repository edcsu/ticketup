using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace TicketUp.SharedKernel;

/// <summary>Who is making this request. Always from the sign-in, never from the request body.</summary>
public interface ICurrentUser
{
    Guid? Id { get; }
    bool IsAdmin { get; }

    /// <summary>For endpoints that already require a signed-in user.</summary>
    Guid RequiredId => Id ?? throw new InvalidOperationException("This needs a signed-in user.");
}

public sealed class HttpCurrentUser(IHttpContextAccessor http) : ICurrentUser
{
    public Guid? Id => Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    public bool IsAdmin => http.HttpContext?.User.IsInRole(Roles.Admin) ?? false;
}

public static class Roles
{
    public const string Admin = "Admin";
}
