using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Web;

internal static class RateLimiting
{
    private sealed record Limit(int Requests, int Seconds);

    // Used when config doesn't say otherwise. Override with RateLimits:login:Requests and so on.
    private static readonly Dictionary<string, Limit> Defaults = new()
    {
        ["general"] = new(300, 60),
        [RateLimits.Login] = new(10, 60),
        [RateLimits.WaitingList] = new(3, 1800),
        [RateLimits.Checkout] = new(10, 60),
        [RateLimits.Upload] = new(20, 60),
        [RateLimits.Export] = new(10, 60)
    };

    public static void AddTicketUpRateLimits(this IServiceCollection services) => services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => PartitionFor(http, "general"));

        foreach (var name in Defaults.Keys.Where(n => n != "general"))
            options.AddPolicy(name, http => PartitionFor(http, name));

        options.OnRejected = async (context, ct) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            await Results.Problem("You're doing that too often. Please wait a bit and try again.", statusCode: 429)
                .ExecuteAsync(context.HttpContext);
        };
    });

    private static RateLimitPartition<string> PartitionFor(HttpContext http, string name)
    {
        var services = http.RequestServices;
        var user = services.GetRequiredService<ICurrentUser>().Id;
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        // Sign-in attempts always count by address, since anyone can try many accounts.
        var who = user is null || name == RateLimits.Login ? $"ip:{ip}" : $"user:{user}";

        return RateLimitPartition.GetFixedWindowLimiter($"{name}:{who}", _ =>
        {
            var section = services.GetRequiredService<IConfiguration>().GetSection($"RateLimits:{name}");
            return new FixedWindowRateLimiterOptions
            {
                PermitLimit = section.GetValue("Requests", Defaults[name].Requests),
                Window = TimeSpan.FromSeconds(section.GetValue("Seconds", Defaults[name].Seconds))
            };
        });
    }
}
