using Microsoft.AspNetCore.Http;

namespace TicketUp.Payments.Providers;

public enum CheckoutKind { Redirect, Phone }

/// <summary>One choice on the checkout page.</summary>
/// <param name="WholeAmountsOnly">True if it can't take cents. It's hidden for orders that have them.</param>
internal sealed record PaymentMethod(string Id, string Label, CheckoutKind Kind, IReadOnlyList<string> Currencies, bool WholeAmountsOnly = false);

/// <param name="ReturnUrl">Where a payment page should send the buyer afterwards.</param>
internal sealed record PaymentStart(Payment Payment, string OrderReference, string BuyerName, string BuyerEmail, string ReturnUrl, DateTime OrderExpiresAtUtc);

internal sealed record StartedPayment(string ProviderReference, string? RedirectUrl = null);

internal enum MoneyState { Pending, Succeeded, Failed }

/// <summary>What the provider says about a payment. Amount and currency are what it really received.</summary>
/// <param name="Receipt">The provider's own number for the money. Some need it to pay back.</param>
internal sealed record ProviderAnswer(MoneyState State, long Amount = 0, string Currency = "", string? Problem = null, string? Receipt = null);

/// <param name="Reference">The provider's ID for the refund, if it gave one.</param>
/// <param name="CanRetry">False if asking again won't help, such as "account closed".</param>
internal sealed record RefundAnswer(MoneyState State, string? Reference = null, string? Problem = null, bool CanRetry = true)
{
    public static RefundAnswer No(string provider, Reply reply)
        => new(MoneyState.Failed, Problem: $"{provider} refused this refund. {reply.Body.Text("message") ?? reply.Body.Text("errorMessage")}".Trim(), CanRetry: false);
    public static RefundAnswer OnlyWhole(string provider)
        => new(MoneyState.Failed, Problem: $"{provider} can only pay back a whole payment, not part of it. Please pay this one by hand.", CanRetry: false);
    public static RefundAnswer NotSetUp(string provider)
        => new(MoneyState.Failed, Problem: $"Refunds aren't set up for {provider}. Please pay this one by hand.", CanRetry: false);
}

/// <summary>Throw this when the provider clearly said no. Any other error means "we don't know", so we keep checking.</summary>
internal sealed class PaymentRefusedException(string message) : Exception(message)
{
    /// <summary>What the provider said, for the log. Buyers only see the message.</summary>
    public string? Details { get; }

    public PaymentRefusedException(string provider, Reply reply) : this("This way of paying isn't working right now. Please try another one.")
        => Details = $"{provider} answered with status {reply.Status}. {reply.Body.Text("message") ?? reply.Body.Text("errorMessage") ?? reply.Body.Text("code")}";
}

/// <summary>What a genuine callback is about. Everything is empty if it's about something we don't follow.</summary>
/// <param name="PaymentId">Our own ID, if it came along. Helps when the callback is faster than the provider's first answer.</param>
internal sealed record Callback(string? Reference, string? Receipt = null, Guid? PaymentId = null);

internal interface IProviderSettings
{
    /// <summary>True for test keys and sandboxes. They are never allowed in Production.</summary>
    bool IsTest { get; }
}

/// <summary>Every way to pay fits behind this. Nothing outside the provider's own file should know its details.</summary>
internal interface IPaymentProvider
{
    /// <summary>Also used in config and flags.</summary>
    string Name { get; }

    /// <summary>The last part of the callback address: /webhooks/this.</summary>
    string CallbackName => Name;
    IReadOnlyList<PaymentMethod> Methods { get; }

    /// <summary>
    /// The reference we'll use for this payment, saved before we call. Then we can find the money even if we crash or the line drops.
    /// Null if the provider picks it.
    /// </summary>
    string? ChooseReference(Payment payment);

    Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct);
    Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct);

    /// <summary>Must be safe to call again with the same refund. Use its ID to avoid sending money twice.</summary>
    Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct);
    Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct);

    /// <summary>
    /// Reads what a callback is about, or null if it isn't genuine.
    /// We never trust the callback's own status. We ask the provider.
    /// </summary>
    Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct);

    /// <summary>For providers that only report refunds by callback. Null if it isn't genuine.</summary>
    Task<RefundAnswer?> ReadRefundCallbackAsync(HttpRequest request, CancellationToken ct) => Task.FromResult<RefundAnswer?>(null);
}
