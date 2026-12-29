using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Users.Contracts;

namespace TicketUp.Users.Endpoints;

public sealed record ConfirmEmailRequest(Guid UserId, string Token);

internal sealed record ConfirmEmailCommand(Guid UserId, string Token) : IRequest<Result>;

internal sealed class ConfirmEmailHandler(UserManager<AppUser> users) : IRequestHandler<ConfirmEmailCommand, Result>
{
    public async Task<Result> Handle(ConfirmEmailCommand request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null) return IdentityResult.Failed(users.ErrorDescriber.InvalidToken()).ToInvalid();
        if (user.EmailConfirmed) return Result.Success();

        user.Raise(new EmailConfirmed(user.Id, user.Email!));
        var result = await users.ConfirmEmailAsync(user, request.Token);
        return result.Succeeded ? Result.Success() : result.ToInvalid();
    }
}

internal sealed record ResendConfirmationCommand(Guid UserId) : IRequest<Result>;

internal sealed class ResendConfirmationHandler(UserManager<AppUser> users, UsersDbContext db) : IRequestHandler<ResendConfirmationCommand, Result>
{
    public async Task<Result> Handle(ResendConfirmationCommand request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null || user.EmailConfirmed) return Result.Success();
        user.Raise(new EmailConfirmationRequested(user.Id, user.Email!, user.FullName, await users.GenerateEmailConfirmationTokenAsync(user)));
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed class ConfirmEmail : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/auth/confirm-email", async (ConfirmEmailRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ConfirmEmailCommand(body.UserId, body.Token), ct)).ToApiResult())
            .RequireRateLimiting(RateLimits.Login).ReturnsNothing()
            .WithName("ConfirmEmail").WithTags("Account").WithSummary("Confirm an email address");

        app.MapPost("/auth/resend-confirmation", async (ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ResendConfirmationCommand(user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().RequireRateLimiting(RateLimits.Login).ReturnsNothing()
            .WithName("ResendConfirmation").WithTags("Account").WithSummary("Send the confirmation email again");
    }
}
