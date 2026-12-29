using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;

namespace TicketUp.FeatureFlags.Endpoints;

/// <summary>What's switched on for the caller. The web app uses it to hide things. The API still checks.</summary>
internal sealed class GetMyFeatures : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/features", async (FeatureChecker features, CancellationToken ct) =>
        {
            Dictionary<string, bool> answer = [];
            foreach (var feature in Features.All) answer[feature.Name] = await features.IsOnAsync(feature.Name, ct);
            return Results.Ok(answer);
        })
        .Produces<Dictionary<string, bool>>()
        .WithName("GetMyFeatures").WithTags("Features").WithSummary("Features switched on for you");
}
