using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Notifications.Endpoints;

public sealed record DevMessage(Guid Id, Channel Channel, string To, string Subject, string Body, MessageStatus Status, DateTime CreatedAtUtc);

/// <summary>
/// Lets developers read mock messages. Anyone could open them, reset links included,
/// so this does not exist at all in Production.
/// </summary>
internal sealed class DevMessages : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsProduction()) return;

        app.MapGet("/dev/messages", async (string? to, NotificationsDbContext db, CancellationToken ct) =>
                Results.Ok(await db.Messages.AsNoTracking()
                    .Where(m => to == null || m.To == to)
                    .OrderByDescending(m => m.Id).Take(100)
                    .Select(m => new DevMessage(m.Id, m.Channel, m.To, m.Subject, m.Body, m.Status, m.CreatedAtUtc)).ToListAsync(ct)))
            .Produces<List<DevMessage>>()
            .WithName("ListDevMessages").WithTags("Development").WithSummary("Emails and texts the mock senders kept");
    }
}
