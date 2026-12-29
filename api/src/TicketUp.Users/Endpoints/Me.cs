using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Users.Endpoints;

public sealed record MeResponse(Guid Id, string FullName, string Email, bool EmailConfirmed, string? Phone, bool SmsEnabled, bool IsAdmin);
public sealed record UpdateMeRequest(string FullName, string? Phone, bool SmsEnabled);

internal sealed record GetMeQuery(Guid UserId) : IRequest<Result<MeResponse>>;

internal sealed class GetMeHandler(UserManager<AppUser> users) : IRequestHandler<GetMeQuery, Result<MeResponse>>
{
    public async Task<Result<MeResponse>> Handle(GetMeQuery request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null) return Result.Unauthorized("Please sign in again.");
        return new MeResponse(user.Id, user.FullName, user.Email!, user.EmailConfirmed, user.PhoneNumber, user.SmsEnabled,
            await users.IsInRoleAsync(user, Roles.Admin));
    }
}

internal sealed record UpdateMeCommand(Guid UserId, string FullName, string? Phone, bool SmsEnabled) : IRequest<Result>;

internal sealed class UpdateMeValidator : AbstractValidator<UpdateMeCommand>
{
    public UpdateMeValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Phone).IsPhone();
        RuleFor(x => x.Phone).NotEmpty().When(x => x.SmsEnabled).WithMessage("Add a phone number to get text messages.");
    }
}

internal sealed class UpdateMeHandler(UserManager<AppUser> users) : IRequestHandler<UpdateMeCommand, Result>
{
    public async Task<Result> Handle(UpdateMeCommand request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null) return Result.NotFound();
        user.FullName = request.FullName.Trim();
        user.PhoneNumber = request.Phone;
        user.SmsEnabled = request.SmsEnabled;
        var result = await users.UpdateAsync(user);
        return result.Succeeded ? Result.Success() : result.ToInvalid();
    }
}

internal sealed class Me : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/me", async (ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetMeQuery(user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().Returns<MeResponse>().ProducesProblem(401)
            .WithName("GetMe").WithTags("Account").WithSummary("Your account");

        app.MapPut("/me", async (UpdateMeRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new UpdateMeCommand(user.RequiredId, body.FullName, string.IsNullOrWhiteSpace(body.Phone) ? null : body.Phone.Replace(" ", ""), body.SmsEnabled), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("UpdateMe").WithTags("Account").WithSummary("Change your name, phone and text message setting");
    }
}
