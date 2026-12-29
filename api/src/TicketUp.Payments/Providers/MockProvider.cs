using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TicketUp.SharedKernel;

namespace TicketUp.Payments.Providers;

/// <summary>A pretend provider that needs no keys. You choose how each payment ends. It is never allowed in Production.</summary>
internal sealed class MockProvider(PaymentsDbContext db, TimeProvider clock, IConfiguration config) : IPaymentProvider
{
    public const string ProviderName = "Mock";

    public string Name => ProviderName;
    public IReadOnlyList<PaymentMethod> Methods { get; } =
    [
        new("mock", "Test payment page", CheckoutKind.Redirect, [.. Money.Currencies]),
        new("mock-phone", "Test phone prompt", CheckoutKind.Phone, [.. Money.Currencies])
    ];

    public string? ChooseReference(Payment payment) => null;

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var charge = new MockCharge
        {
            Reference = $"mock_{Tokens.Create(20)}",
            Amount = start.Payment.Amount,
            Currency = start.Payment.Currency,
            OrderExpiresAtUtc = start.OrderExpiresAtUtc
        };
        db.MockCharges.Add(charge);
        await db.SaveChangesAsync(ct);

        var page = $"{(config["Web:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/')}/mock-pay/{charge.Reference}?return={Uri.EscapeDataString(start.ReturnUrl)}";
        return new StartedPayment(charge.Reference, page);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var charge = await db.MockCharges.AsNoTracking().FirstOrDefaultAsync(c => c.Reference == payment.ProviderReference, ct);
        if (charge?.Outcome is not { } outcome || charge.ShowsAtUtc > clock.GetUtcNow().UtcDateTime) return new(MoneyState.Pending);
        return outcome switch
        {
            MockOutcome.NeverAnswer => new(MoneyState.Pending),
            MockOutcome.Decline => new(MoneyState.Failed, Problem: "The payment was declined."),
            _ => new(MoneyState.Succeeded, charge.Amount, charge.Currency)
        };
    }

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
        => await db.MockCharges.AnyAsync(c => c.Reference == payment.ProviderReference && c.Outcome == MockOutcome.ApproveButRefundFails, ct)
            ? new(MoneyState.Failed, Problem: "The test provider refused this refund.", CanRetry: false)
            : new(MoneyState.Succeeded, $"mock_refund_{refund.Id:N}");

    public Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct) => RefundAsync(refund, payment, ct);

    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        try { return (await JsonSerializer.DeserializeAsync<MockCallback>(request.Body, JsonSerializerOptions.Web, ct))?.Reference is { } reference ? new Callback(reference) : null; }
        catch (JsonException) { return null; }
    }

    private sealed record MockCallback(string? Reference);
}
