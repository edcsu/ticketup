using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace TicketUp.Payments.Providers;

internal sealed record StripeSettings(string BaseUrl, string SecretKey, string WebhookSecret) : IProviderSettings
{
    public bool IsTest => SecretKey.StartsWith("sk_test_", StringComparison.Ordinal) || SecretKey.StartsWith("rk_test_", StringComparison.Ordinal);
    public static StripeSettings Read(ProviderConfig c) => new(c.Url("BaseUrl", "https://api.stripe.com"), c.Required("SecretKey"), c.Required("WebhookSecret"));
}

/// <summary>Sends the buyer to Stripe's page.</summary>
internal sealed class StripeProvider(HttpClient http, StripeSettings settings, TimeProvider clock) : IPaymentProvider
{
    /// <summary>Keeps answers in the shape this code expects, even after Stripe changes its API.</summary>
    private const string ApiVersion = "2026-09-30.endive";

    public string Name => "Stripe";
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("stripe", "Card (Stripe)", CheckoutKind.Redirect, ["UGX", "KES", "USD", "XOF"])];

    /// <summary>UGX has no cents, but Stripe still wants it times 100. XOF has none either, and there they don't.</summary>
    private static long ToStripe(long amount, string currency) => currency == "UGX" ? amount * 100 : amount;
    private static long FromStripe(long amount, string currency) => currency != "UGX" ? amount : amount % 100 == 0 ? amount / 100 : -1;

    /// <summary>Stripe picks the reference. If its answer gets lost, the buyer never sees the page, so no money can get lost with it.</summary>
    public string? ChooseReference(Payment payment) => null;

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var payment = start.Payment;
        // The page closes with the order, but Stripe needs at least 30 minutes.
        var soonest = clock.GetUtcNow().AddMinutes(31).ToUnixTimeSeconds();
        var closes = Math.Max(new DateTimeOffset(start.OrderExpiresAtUtc, TimeSpan.Zero).ToUnixTimeSeconds(), soonest);
        var reply = await CallAsync(HttpMethod.Post, "/v1/checkout/sessions", new()
        {
            ["mode"] = "payment",
            ["client_reference_id"] = payment.Id.ToString(),
            ["customer_email"] = start.BuyerEmail,
            ["success_url"] = start.ReturnUrl,
            ["cancel_url"] = start.ReturnUrl,
            ["expires_at"] = closes.ToString(CultureInfo.InvariantCulture),
            ["line_items[0][quantity]"] = "1",
            ["line_items[0][price_data][currency]"] = payment.Currency.ToLowerInvariant(),
            ["line_items[0][price_data][unit_amount]"] = ToStripe(payment.Amount, payment.Currency).ToString(CultureInfo.InvariantCulture),
            ["line_items[0][price_data][product_data][name]"] = $"Tickets, order {start.OrderReference}",
            // Buyers pay in the event's own currency, so refunds always match.
            ["adaptive_pricing[enabled]"] = "false"
        }, $"pay-{payment.Id:N}", ct);
        if (reply.SaidNo) throw new PaymentRefusedException(Name, WithMessage(reply));
        return reply.Body.Text("id") is { } id && reply.Body.Text("url") is { } page ? new StartedPayment(id, page) : throw reply.Unclear(Name);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/v1/checkout/sessions/{payment.ProviderReference}", null, null, ct);
        if (!reply.Ok) throw reply.Unclear(Name);
        var session = reply.Body;
        if (session.Text("payment_status") == "paid")
        {
            var currency = session.Text("currency")?.ToUpperInvariant() ?? "";
            return new(MoneyState.Succeeded, FromStripe((long)(session.Number("amount_total") ?? 0), currency), currency, Receipt: session.Text("payment_intent"));
        }
        return session.Text("status") == "expired" ? new(MoneyState.Failed, Problem: "The payment page ran out of time.") : new(MoneyState.Pending);
    }

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        // Look for one we already made, so asking again never pays twice.
        var made = await CallAsync(HttpMethod.Get, $"/v1/refunds?payment_intent={payment.Receipt}&limit=100", null, null, ct);
        if (!made.Ok) throw made.Unclear(Name);
        var ours = made.Body.List("data").Where(r => r.Text("metadata", "ticketup_refund") == refund.Id.ToString()).ToList();
        foreach (var old in ours)
            if (Read(old) is { State: not MoneyState.Failed } answer) return answer;

        // Stripe repeats its old answer for the same key. After a clear failure we need a new key, or we'd get that failure again.
        var reply = await CallAsync(HttpMethod.Post, "/v1/refunds", new()
        {
            ["payment_intent"] = payment.Receipt!,
            ["amount"] = ToStripe(refund.Amount, refund.Currency).ToString(CultureInfo.InvariantCulture),
            ["metadata[ticketup_refund]"] = refund.Id.ToString()
        }, $"refund-{refund.Id:N}-{ours.Count}", ct);
        if (reply.SaidNo) return RefundAnswer.No(Name, WithMessage(reply));
        return reply.Ok ? Read(reply.Body) : throw reply.Unclear(Name);
    }

    public async Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/v1/refunds/{refund.ProviderReference}", null, null, ct);
        return reply.Ok ? Read(reply.Body) : throw reply.Unclear(Name);
    }

    private static RefundAnswer Read(JsonElement refund) => refund.Text("status") switch
    {
        "succeeded" => new(MoneyState.Succeeded, refund.Text("id")),
        "failed" or "canceled" => new(MoneyState.Failed, refund.Text("id"), $"Stripe could not send this refund: {refund.Text("failure_reason")?.Replace('_', ' ') ?? "no reason given"}.", CanRetry: false),
        _ => new(MoneyState.Pending, refund.Text("id"))
    };

    /// <summary>Stripe puts its message one level deeper than the others.</summary>
    private static Reply WithMessage(Reply reply) => reply with { Body = reply.Body.At("error") };

    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        var body = await request.ReadBodyAsync(ct);
        if (!ProviderCalls.HasGoodSignature(request.Headers["Stripe-Signature"].ToString(), settings.WebhookSecret, ".", body, clock)) return null;
        var about = ProviderCalls.Parse(body).At("data", "object");
        if (about.Text("object") != "checkout.session") return new Callback(null); // Some other news we don't need.
        return new Callback(about.Text("id"), PaymentId: Guid.TryParse(about.Text("client_reference_id"), out var id) ? id : null);
    }

    private Task<Reply> CallAsync(HttpMethod method, string path, Dictionary<string, string>? form, string? key, CancellationToken ct)
        => http.CallAsync(method, settings.BaseUrl + path, form is null ? null : new FormUrlEncodedContent(form), h =>
        {
            h.Authorization = new AuthenticationHeaderValue("Bearer", settings.SecretKey);
            h.Add("Stripe-Version", ApiVersion);
            if (key is not null) h.Add("Idempotency-Key", key); // The same key never does the same thing twice.
        }, ct);
}
