using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Users.Contracts;

namespace TicketUp.Users.Endpoints;

public sealed record RegisterRequest(string FullName, string Email, string Password);

internal sealed record RegisterCommand(string FullName, string Email, string Password) : IRequest<Result>;

internal sealed class RegisterValidator : AbstractValidator<RegisterCommand>
{
    public RegisterValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).IsEmail();
        RuleFor(x => x.Password).NotEmpty().MaximumLength(200);
    }
}

internal sealed class RegisterHandler(UserManager<AppUser> users, UsersDbContext db) : IRequestHandler<RegisterCommand, Result>
{
    public async Task<Result> Handle(RegisterCommand request, CancellationToken ct)
    {
        var email = request.Email.Trim();
        var user = new AppUser { Id = Guid.CreateVersion7(), FullName = request.FullName.Trim(), UserName = email, Email = email };

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var created = await users.CreateAsync(user, request.Password);
        if (!created.Succeeded) return created.ToInvalid();

        // The token depends on the saved user, so the event is added in a second save.
        user.Raise(new EmailConfirmationRequested(user.Id, email, user.FullName, await users.GenerateEmailConfirmationTokenAsync(user)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }
}

internal sealed class Register : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapPost("/auth/register",
            async (RegisterRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new RegisterCommand(body.FullName, body.Email, body.Password), ct)).ToApiResult())
        .RequireRateLimiting(RateLimits.Login)
        .ReturnsNothing()
        .WithName("Register").WithTags("Account").WithSummary("Create an account");
}
