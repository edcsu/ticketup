using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using TicketUp.SharedKernel;

namespace TicketUp.Payments.Providers;

internal sealed record MtnKeys(string SubscriptionKey, string ApiUser, string ApiKey);

/// <param name="Refunds">MTN's keys for sending money. Without them, refunds are paid by hand.</param>
internal sealed record MtnSettings(string BaseUrl, string TargetEnvironment, string Currency, MtnKeys Collection, MtnKeys? Refunds, string CallbackUrl) : IProviderSettings
{
    public bool IsTest => TargetEnvironment == "sandbox";

    /// <summary>MTN's sandbox only takes euros. We send the same number, so UGX 5,000 becomes EUR 5000 there.</summary>
    public string SentCurrency => IsTest ? "EUR" : Currency;

    public static MtnSettings Read(ProviderConfig c) => new(
        c.Url("BaseUrl", "https://sandbox.momodeveloper.mtn.com"), c.Optional("TargetEnvironment") ?? "sandbox", c.Optional("Currency") ?? "UGX",
        new(c.Required("Collection:SubscriptionKey"), c.Required("Collection:ApiUser"), c.Required("Collection:ApiKey")),
        c.Optional("Disbursement:SubscriptionKey") is null ? null : new(c.Required("Disbursement:SubscriptionKey"), c.Required("Disbursement:ApiUser"), c.Required("Disbursement:ApiKey")),
        c.CallbackUrl("mtn"));
}

/// <summary>The buyer approves on their phone. MTN sends one callback and never repeats it, so the worker's checks matter here.</summary>
internal sealed class MtnProvider(HttpClient http, MtnSettings settings, ProviderTokens tokens) : IPaymentProvider
{
    public string Name => "Mtn";
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("mtn", "MTN Mobile Money", CheckoutKind.Phone, [settings.Currency])];

    public string ChooseReference(Payment payment) => ProviderCalls.NextId(payment.Id).ToString();

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var payment = start.Payment;
        var reply = await CallAsync("collection", settings.Collection, HttpMethod.Post, "/v1_0/requesttopay", new
        {
            amount = Money.ToMajorText(payment.Amount, payment.Currency),
            currency = settings.SentCurrency,
            externalId = payment.ProviderReference,
            payer = new { partyIdType = "MSISDN", partyId = payment.Phone!.TrimStart('+') },
            payerMessage = $"Tickets, order {start.OrderReference}",
            payeeNote = start.OrderReference
        }, payment.ProviderReference, ct);
        // 409 means they already have this exact request, which is fine.
        if (reply.SaidNo && reply.Status != 409) throw new PaymentRefusedException(Name, reply);
        return reply.Ok || reply.Status == 409 ? new StartedPayment(payment.ProviderReference!) : throw reply.Unclear(Name);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync("collection", settings.Collection, HttpMethod.Get, $"/v1_0/requesttopay/{payment.ProviderReference}", null, null, ct);
        if (reply.Status == 404) return new(MoneyState.Pending); // It may still be on its way to them.
        if (!reply.Ok) throw reply.Unclear(Name);
        switch (reply.Body.Text("status"))
        {
            case "SUCCESSFUL":
                var currency = reply.Body.Text("currency") == settings.SentCurrency ? settings.Currency : reply.Body.Text("currency") ?? "";
                return new(MoneyState.Succeeded, Money.FromMajor(reply.Body.Number("amount") ?? 0, currency), currency, Receipt: reply.Body.Text("financialTransactionId"));
            case "FAILED": return new(MoneyState.Failed, Problem: Explain(Reason(reply)));
            default: return new(MoneyState.Pending);
        }
    }

    private static string? Reason(Reply reply) => reply.Body.Text("reason", "code") ?? reply.Body.Text("reason");

    private static string Explain(string? reason) => reason switch
    {
        "NOT_ENOUGH_FUNDS" => "There isn't enough money on that number.",
        "PAYER_NOT_FOUND" => "That number doesn't have MTN Mobile Money.",
        "PAYER_LIMIT_REACHED" => "That number has reached its MTN limit.",
        "EXPIRED" => "Nobody approved the payment in time.",
        "APPROVAL_REJECTED" or "PAYMENT_NOT_APPROVED" or "TRANSACTION_CANCELED" => "The payment was declined on the phone.",
        _ => "MTN could not take this payment."
    };

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        if (settings.Refunds is not { } keys) return RefundAnswer.NotSetUp(Name);

        // The same ID each time, so asking again never pays twice. After a clear failure we move on to the next ID.
        var id = refund.ProviderReference ?? ProviderCalls.NextId(refund.Id).ToString();
        var reply = await CallAsync("disbursement", keys, HttpMethod.Post, "/v1_0/refund", new
        {
            amount = Money.ToMajorText(refund.Amount, refund.Currency),
            currency = settings.SentCurrency,
            externalId = refund.Id.ToString("N"),
            payerMessage = "Ticket refund",
            payeeNote = "Ticket refund",
            referenceIdToRefund = payment.ProviderReference
        }, id, ct, withCallback: false);
        if (reply.Ok || reply.Status == 409) return new(MoneyState.Pending, id);
        return reply.SaidNo ? RefundAnswer.No(Name, reply) with { Reference = id } : throw reply.Unclear(Name);
    }

    public async Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        if (settings.Refunds is not { } keys) return RefundAnswer.NotSetUp(Name);
        var reply = await CallAsync("disbursement", keys, HttpMethod.Get, $"/v1_0/refund/{refund.ProviderReference}", null, null, ct);
        if (!reply.Ok) throw reply.Unclear(Name);
        return reply.Body.Text("status") switch
        {
            "SUCCESSFUL" => new(MoneyState.Succeeded, refund.ProviderReference),
            "FAILED" => new(MoneyState.Failed, ProviderCalls.NextId(Guid.Parse(refund.ProviderReference!)).ToString(), $"MTN could not send this refund: {Reason(reply) ?? "no reason given"}."),
            _ => new(MoneyState.Pending, refund.ProviderReference)
        };
    }

    /// <summary>MTN doesn't sign callbacks. That's fine, because all we take from it is which payment to ask about.</summary>
    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
        => ProviderCalls.Parse(await request.ReadBodyAsync(ct)).Text("externalId") is { } reference ? new Callback(reference) : null;

    private async Task<Reply> CallAsync(string product, MtnKeys keys, HttpMethod method, string path, object? body, string? newId, CancellationToken ct, bool withCallback = true)
    {
        var root = $"{settings.BaseUrl}/{product}";
        var tokenName = $"MTN {product}";
        var token = await tokens.GetAsync(tokenName, () => http.CallAsync(HttpMethod.Post, $"{root}/token/", null, h =>
        {
            h.Authorization = new AuthenticationHeaderValue("Basic", ProviderCalls.Basic(keys.ApiUser, keys.ApiKey));
            h.Add("Ocp-Apim-Subscription-Key", keys.SubscriptionKey);
        }, ct));
        var reply = await http.CallAsync(method, root + path, body, h =>
        {
            h.Authorization = new AuthenticationHeaderValue("Bearer", token);
            h.Add("Ocp-Apim-Subscription-Key", keys.SubscriptionKey);
            h.Add("X-Target-Environment", settings.TargetEnvironment);
            if (newId is null) return;
            h.Add("X-Reference-Id", newId);
            // They refuse addresses they can't reach, so local ones are left out and the worker does the job.
            if (withCallback && settings.CallbackUrl.StartsWith("https://", StringComparison.Ordinal)) h.Add("X-Callback-Url", settings.CallbackUrl);
        }, ct);
        if (reply.Status == 401) tokens.Forget(tokenName);
        return reply;
    }
}
