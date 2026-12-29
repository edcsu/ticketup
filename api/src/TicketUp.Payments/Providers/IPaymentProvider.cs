using Microsoft.AspNetCore.Http;

namespace TicketUp.Payments.Providers;

public enum CheckoutKind { Redirect, Phone }

/// <summary>One choice on the checkout page.</summary>
internal sealed record PaymentMethod(string Id, string Label, CheckoutKind Kind, IReadOnlyList<string> Currencies);

/// <param name="ReturnUrl">Where a payment page should send the buyer afterwards.</param>
internal sealed record PaymentStart(Payment Payment, string OrderReference, string BuyerName, string BuyerEmail, string ReturnUrl, DateTime OrderExpiresAtUtc);

internal sealed record StartedPayment(string ProviderReference, string? RedirectUrl = null);

internal enum MoneyState { Pending, Succeeded, Failed }

/// <summary>What the provider says about a payment. Amount and currency are what it really received.</summary>
internal sealed record ProviderAnswer(MoneyState State, long Amount = 0, string Currency = "", string? Problem = null);

/// <param name="Reference">The provider's ID for the refund, if it gave one.</param>
/// <param name="CanRetry">False if asking again won't help, such as "account closed".</param>
internal sealed record RefundAnswer(MoneyState State, string? Reference = null, string? Problem = null, bool CanRetry = true);

/// <summary>Throw this when the provider clearly said no. Any other error means "we don't know", so we keep checking.</summary>
internal sealed class PaymentRefusedException(string message) : Exception(message);

/// <summary>Every way to pay fits behind this. Nothing outside the provider's own file should know its details.</summary>
internal interface IPaymentProvider
{
    /// <summary>Also used in config, flags and the callback address.</summary>
    string Name { get; }
    IReadOnlyList<PaymentMethod> Methods { get; }

    Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct);
    Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct);

    /// <summary>Must be safe to call again with the same refund. Use its ID to avoid sending money twice.</summary>
    Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct);
    Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct);

    /// <summary>
    /// Reads which payment a callback is about, or null if it isn't genuine.
    /// We never trust the callback's own status. We ask the provider.
    /// </summary>
    Task<string?> ReadCallbackAsync(HttpRequest request, CancellationToken ct);
}
