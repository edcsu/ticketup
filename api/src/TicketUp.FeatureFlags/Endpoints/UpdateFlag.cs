using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;

namespace TicketUp.FeatureFlags.Endpoints;

public sealed record UpdateFlagRequest(FlagState State, List<Guid>? UserIds, int Percentage = 0);

internal sealed record UpdateFlagCommand(string Name, FlagState State, List<Guid> UserIds, int Percentage) : IRequest<Result<FlagResponse>>;

internal sealed class UpdateFlagValidator : AbstractValidator<UpdateFlagCommand>
{
    public UpdateFlagValidator()
    {
        RuleFor(x => x.State).IsInEnum();
        RuleFor(x => x.Percentage).InclusiveBetween(0, 100);
        RuleFor(x => x.UserIds).Must(ids => ids.Count <= 500).WithMessage("Up to 500 people can be listed.");
    }
}

internal sealed class UpdateFlagHandler(FeatureFlagsDbContext db, DatabaseFeatureFlagProvider provider)
    : IRequestHandler<UpdateFlagCommand, Result<FlagResponse>>
{
    public async Task<Result<FlagResponse>> Handle(UpdateFlagCommand request, CancellationToken ct)
    {
        var feature = Features.All.FirstOrDefault(f => f.Name == request.Name);
        if (feature is null) return Result.NotFound("There is no flag with that name.");

        var flag = await db.Flags.FirstOrDefaultAsync(f => f.Name == request.Name, ct);
        if (flag is null)
        {
            flag = new FeatureFlag { Name = request.Name };
            db.Flags.Add(flag);
        }
        flag.State = request.State;
        flag.UserIds = request.UserIds.Distinct().ToList();
        flag.Percentage = request.Percentage;
        await db.SaveChangesAsync(ct);

        provider.Forget();
        return ListFlagsHandler.ToResponse(feature, flag);
    }
}

internal sealed class UpdateFlag : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapPut("/admin/features/{name}",
            async (string name, UpdateFlagRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new UpdateFlagCommand(name, body.State, body.UserIds ?? [], body.Percentage), ct)).ToApiResult())
        .RequireAuthorization(Policies.Admin)
        .Returns<FlagResponse>()
        .WithName("UpdateFlag").WithTags("Admin").WithSummary("Change a feature flag");
}
