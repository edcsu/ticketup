using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Users.Contracts;

namespace TicketUp.Users.Endpoints;

public sealed record ForgotPasswordRequest(string Email);
public sealed record ResetPasswordRequest(string Email, string Token, string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string Password);

internal sealed record ForgotPasswordCommand(string Email) : IRequest<Result>;

internal sealed class ForgotPasswordHandler(UserManager<AppUser> users, UsersDbContext db) : IRequestHandler<ForgotPasswordCommand, Result>
{
    public async Task<Result> Handle(ForgotPasswordCommand request, CancellationToken ct)
    {
        // Always say yes, so nobody can use this to find out who has an account.
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null) return Result.Success();

        user.Raise(new PasswordResetRequested(user.Id, user.Email!, user.FullName, await users.GeneratePasswordResetTokenAsync(user)));
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed record ResetPasswordCommand(string Email, string Token, string Password) : IRequest<Result>;

internal sealed class ResetPasswordValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordValidator() => RuleFor(x => x.Password).NotEmpty().MaximumLength(200);
}

internal sealed class ResetPasswordHandler(UserManager<AppUser> users) : IRequestHandler<ResetPasswordCommand, Result>
{
    public async Task<Result> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null) return IdentityResult.Failed(users.ErrorDescriber.InvalidToken()).ToInvalid();

        // They opened a link we emailed, which also proves the address is theirs.
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            user.Raise(new EmailConfirmed(user.Id, user.Email!));
        }
        user.LockoutEnd = null;
        var result = await users.ResetPasswordAsync(user, request.Token, request.Password);
        return result.Succeeded ? Result.Success() : result.ToInvalid();
    }
}

internal sealed record ChangePasswordCommand(Guid UserId, string CurrentPassword, string Password) : IRequest<Result>;

internal sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordValidator() => RuleFor(x => x.Password).NotEmpty().MaximumLength(200);
}

internal sealed class ChangePasswordHandler(UserManager<AppUser> users) : IRequestHandler<ChangePasswordCommand, Result>
{
    public async Task<Result> Handle(ChangePasswordCommand request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null) return Result.NotFound();
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.Password);
        return result.Succeeded ? Result.Success() : result.ToInvalid();
    }
}

internal sealed class Passwords : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/auth/forgot-password", async (ForgotPasswordRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ForgotPasswordCommand(body.Email), ct)).ToApiResult())
            .RequireRateLimiting(RateLimits.Login).ReturnsNothing()
            .WithName("ForgotPassword").WithTags("Account").WithSummary("Email a password reset link");

        app.MapPost("/auth/reset-password", async (ResetPasswordRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ResetPasswordCommand(body.Email, body.Token, body.Password), ct)).ToApiResult())
            .RequireRateLimiting(RateLimits.Login).ReturnsNothing()
            .WithName("ResetPassword").WithTags("Account").WithSummary("Set a new password from a reset link");

        app.MapPost("/me/password", async (ChangePasswordRequest body, ICurrentUser user, SignInManager<AppUser> signIn, ISender sender, HttpContext http, CancellationToken ct) =>
            {
                var result = await sender.Send(new ChangePasswordCommand(user.RequiredId, body.CurrentPassword, body.Password), ct);
                // Other devices get signed out. This one gets a fresh cookie so the person can carry on.
                if (result.IsSuccess && !http.Request.Headers.ContainsKey("Authorization") && await signIn.UserManager.GetUserAsync(http.User) is { } me)
                    await http.SignInAsync(IdentityConstants.ApplicationScheme, await signIn.CreateUserPrincipalAsync(me), new AuthenticationProperties { IsPersistent = true });
                return result.ToApiResult();
            })
            .RequireAuthorization().RequireRateLimiting(RateLimits.Login).ReturnsNothing()
            .WithName("ChangePassword").WithTags("Account").WithSummary("Change your password");
    }
}
