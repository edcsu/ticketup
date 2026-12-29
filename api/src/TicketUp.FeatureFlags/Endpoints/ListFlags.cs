using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;

namespace TicketUp.FeatureFlags.Endpoints;

public sealed record FlagResponse(
    string Name, string Description, FlagState State, IReadOnlyList<Guid> UserIds, int Percentage, bool SafeDefault, DateTime? ChangedAtUtc);

internal sealed record ListFlagsQuery : IRequest<Result<List<FlagResponse>>>;

internal sealed class ListFlagsHandler(FeatureFlagsDbContext db) : IRequestHandler<ListFlagsQuery, Result<List<FlagResponse>>>
{
    public async Task<Result<List<FlagResponse>>> Handle(ListFlagsQuery request, CancellationToken ct)
    {
        var saved = await db.Flags.AsNoTracking().ToDictionaryAsync(f => f.Name, ct);
        return Features.All.Select(f => ToResponse(f, saved.GetValueOrDefault(f.Name))).ToList();
    }

    internal static FlagResponse ToResponse(FeatureDefinition feature, FeatureFlag? flag) => flag is null
        ? new(feature.Name, feature.Description, feature.SafeDefault ? FlagState.On : FlagState.Off, [], 0, feature.SafeDefault, null)
        : new(feature.Name, feature.Description, flag.State, flag.UserIds, flag.Percentage, feature.SafeDefault, flag.UpdatedAtUtc ?? flag.CreatedAtUtc);
}

internal sealed class ListFlags : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/admin/features",
            async (ISender sender, CancellationToken ct) => (await sender.Send(new ListFlagsQuery(), ct)).ToApiResult())
        .RequireAuthorization(Policies.Admin)
        .Returns<List<FlagResponse>>()
        .WithName("ListFlags").WithTags("Admin").WithSummary("All feature flags");
}
