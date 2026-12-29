using Ardalis.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Payments.Endpoints;

public sealed record MockChargeResponse(string Reference, long Amount, string Currency, MockOutcome? Outcome);

/// <param name="SendCallback">Set to false to test a callback that never comes.</param>
public sealed record MockOutcomeRequest(MockOutcome Outcome, bool SendCallback = true);

/// <summary>The pretend payment page and phone use these. They don't exist in Production.</summary>
internal sealed class MockPayments : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsProduction()) return;

        app.MapGet("/dev/mock-payments/{reference}", async (string reference, PaymentsDbContext db, CancellationToken ct) =>
                await db.MockCharges.AsNoTracking().FirstOrDefaultAsync(c => c.Reference == reference, ct) is { } charge
                    ? Results.Ok(new MockChargeResponse(charge.Reference, charge.Amount, charge.Currency, charge.Outcome))
                    : Result.NotFound().ToApiResult())
            .Returns<MockChargeResponse>()
            .WithName("GetMockPayment").WithTags("Development").WithSummary("A pretend payment");

        app.MapPost("/dev/mock-payments/{reference}", async (string reference, MockOutcomeRequest body, PaymentsDbContext db, PaymentChecker checker, TimeProvider clock, CancellationToken ct) =>
            {
                var charge = await db.MockCharges.FirstOrDefaultAsync(c => c.Reference == reference, ct);
                if (charge is null) return Result.NotFound().ToApiResult();
                if (charge.Outcome is not null) return Result.Conflict("This payment already has an outcome.").ToApiResult();

                charge.Outcome = body.Outcome;
                charge.ShowsAtUtc = body.Outcome == MockOutcome.ApproveLate ? charge.OrderExpiresAtUtc.AddMinutes(1) : clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);

                if (body.SendCallback && await db.Payments.Where(p => p.ProviderReference == reference).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) is { } id)
                    await checker.CheckAsync(id, ct);
                return Results.NoContent();
            })
            .ReturnsNothing().ProducesProblem(409)
            .WithName("FinishMockPayment").WithTags("Development").WithSummary("Choose how a pretend payment ends");
    }
}
