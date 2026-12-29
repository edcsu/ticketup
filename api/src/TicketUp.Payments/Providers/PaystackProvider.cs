using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace TicketUp.Payments.Providers;

internal sealed record PaystackSettings(string BaseUrl, string SecretKey, IReadOnlyList<string> Currencies) : IProviderSettings
{
    public bool IsTest => SecretKey.StartsWith("sk_test_", StringComparison.Ordinal);
    public static PaystackSettings Read(ProviderConfig c) => new(c.Url("BaseUrl", "https://api.paystack.co"), c.Required("SecretKey"), ["KES", "USD"]);
}

/// <summary>Sends the buyer to Paystack's page. Amounts are in the smallest unit, like ours.</summary>
internal sealed class PaystackProvider(HttpClient http, PaystackSettings settings) : IPaymentProvider
{
    public string Name => "Paystack";
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("paystack", "Card or mobile money (Paystack)", CheckoutKind.Redirect, settings.Currencies)];

    public string ChooseReference(Payment payment) => payment.Id.ToString("N");

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Post, "/transaction/initialize", new
        {
            email = start.BuyerEmail,
            amount = start.Payment.Amount,
            currency = start.Payment.Currency,
            reference = start.Payment.ProviderReference,
            callback_url = start.ReturnUrl
        }, ct);
        if (reply.SaidNo) throw new PaymentRefusedException(Name, reply);
        return reply.Body.Text("data", "authorization_url") is { } page ? new StartedPayment(start.Payment.ProviderReference!, page) : throw reply.Unclear(Name);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/transaction/verify/{payment.ProviderReference}", null, ct);
        if (!reply.Ok && !reply.SaidNo) throw reply.Unclear(Name);
        var data = reply.Body.At("data");
        if (data.Text("reference") != payment.ProviderReference) return new(MoneyState.Pending);
        // Buyers can try again on Paystack's page after a failure, so "failed" isn't the end yet.
        return data.Text("status") == "success"
            ? new(MoneyState.Succeeded, (long)(data.Number("amount") ?? 0), data.Text("currency") ?? "", Receipt: data.Text("id"))
            : new(MoneyState.Pending);
    }

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        // Paystack would refund twice if we asked twice, so first look for one we already made.
        for (var page = 1; ; page++)
        {
            var made = await CallAsync(HttpMethod.Get, $"/refund?perPage=100&page={page}&from={refund.CreatedAtUtc.AddDays(-1):yyyy-MM-dd}", null, ct);
            if (!made.Ok) throw made.Unclear(Name);
            var list = made.Body.List("data").ToList();
            foreach (var old in list)
                if (old.Text("merchant_note")?.Contains(refund.Id.ToString("N")) == true && old.Text("status") != "failed") return Read(old);
            if (list.Count < 100) break;
        }

        var reply = await CallAsync(HttpMethod.Post, "/refund", new
        {
            transaction = payment.ProviderReference, amount = refund.Amount, currency = refund.Currency, merchant_note = $"TicketUp refund {refund.Id:N}", customer_note = refund.Reason
        }, ct);
        if (reply.SaidNo) return RefundAnswer.No(Name, reply);
        return reply.Ok ? Read(reply.Body.At("data")) : throw reply.Unclear(Name);
    }

    public async Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/refund/{refund.ProviderReference}", null, ct);
        return reply.Ok ? Read(reply.Body.At("data")) : throw reply.Unclear(Name);
    }

    private static RefundAnswer Read(JsonElement refund) => refund.Text("status") switch
    {
        "processed" => new(MoneyState.Succeeded, refund.Text("id")),
        "failed" => new(MoneyState.Failed, refund.Text("id"), "Paystack could not send this refund.", CanRetry: false),
        "needs-attention" => new(MoneyState.Failed, refund.Text("id"), "Paystack needs the buyer's bank details. Finish this one on the Paystack dashboard.", CanRetry: false),
        _ => new(MoneyState.Pending, refund.Text("id"))
    };

    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        var body = await request.ReadBodyAsync(ct);
        var expected = Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(settings.SecretKey), body));
        if (!ProviderCalls.SameSecret(request.Headers["x-paystack-signature"], expected)) return null;
        return new Callback(ProviderCalls.Parse(body).Text("data", "reference"));
    }

    private Task<Reply> CallAsync(HttpMethod method, string path, object? body, CancellationToken ct)
        => http.CallAsync(method, settings.BaseUrl + path, body, h => h.Authorization = new AuthenticationHeaderValue("Bearer", settings.SecretKey), ct);
}
