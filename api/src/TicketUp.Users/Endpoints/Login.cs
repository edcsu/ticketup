using System.Security.Claims;
using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Users.Endpoints;

public sealed record LoginRequest(string Email, string Password);
public sealed record RefreshRequest(string RefreshToken);

internal sealed record CheckLoginQuery(string Email, string Password) : IRequest<Result<ClaimsPrincipal>>;

internal sealed class CheckLoginHandler(UserManager<AppUser> users, SignInManager<AppUser> signIn) : IRequestHandler<CheckLoginQuery, Result<ClaimsPrincipal>>
{
    public async Task<Result<ClaimsPrincipal>> Handle(CheckLoginQuery request, CancellationToken ct)
    {
        const string wrong = "Wrong email or password.";
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            // Do the same slow work as a real check, so timing doesn't reveal which emails exist.
            users.PasswordHasher.HashPassword(new AppUser { FullName = "" }, request.Password);
            return Result.Unauthorized(wrong);
        }

        var check = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (check.IsLockedOut) return Result.Unauthorized("Too many wrong tries. Wait 15 minutes or reset your password.");
        return check.Succeeded ? await signIn.CreateUserPrincipalAsync(user) : Result.Unauthorized(wrong);
    }
}

internal sealed class Login : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/auth/login", async (LoginRequest body, ISender sender, HttpContext http, CancellationToken ct) =>
            {
                var login = await sender.Send(new CheckLoginQuery(body.Email, body.Password), ct);
                if (!login.IsSuccess) return login.ToApiResult();
                await http.SignInAsync(IdentityConstants.ApplicationScheme, login.Value, new AuthenticationProperties { IsPersistent = true });
                return Results.NoContent();
            })
            .RequireRateLimiting(RateLimits.Login)
            .ReturnsNothing().ProducesProblem(401)
            .WithName("Login").WithTags("Account").WithSummary("Sign in with a cookie, for browsers");

        app.MapPost("/auth/token", async (LoginRequest body, ISender sender, CancellationToken ct) =>
            {
                var login = await sender.Send(new CheckLoginQuery(body.Email, body.Password), ct);
                return login.IsSuccess
                    ? Results.SignIn(login.Value, authenticationScheme: IdentityConstants.BearerScheme)
                    : login.ToApiResult();
            })
            .RequireRateLimiting(RateLimits.Login)
            .Returns<AccessTokenResponse>().ProducesProblem(401)
            .WithName("GetToken").WithTags("Account").WithSummary("Get a bearer token, for apps and scripts");

        app.MapPost("/auth/refresh", async (RefreshRequest body, SignInManager<AppUser> signIn, IOptionsMonitor<BearerTokenOptions> options, TimeProvider clock) =>
            {
                var ticket = options.Get(IdentityConstants.BearerScheme).RefreshTokenProtector.Unprotect(body.RefreshToken);
                // Checking the security stamp means a password change also ends old tokens.
                if (ticket?.Properties.ExpiresUtc is not { } expires || clock.GetUtcNow() >= expires
                    || await signIn.ValidateSecurityStampAsync(ticket.Principal) is not { } user)
                    return Result.Unauthorized("Please sign in again.").ToApiResult();
                return Results.SignIn(await signIn.CreateUserPrincipalAsync(user), authenticationScheme: IdentityConstants.BearerScheme);
            })
            .RequireRateLimiting(RateLimits.Login)
            .Returns<AccessTokenResponse>().ProducesProblem(401)
            .WithName("RefreshToken").WithTags("Account").WithSummary("Swap a refresh token for a new token");

        app.MapPost("/auth/logout", async (HttpContext http) =>
            {
                await http.SignOutAsync(IdentityConstants.ApplicationScheme);
                return Results.NoContent();
            })
            .ReturnsNothing()
            .WithName("Logout").WithTags("Account").WithSummary("Sign out");
    }
}
