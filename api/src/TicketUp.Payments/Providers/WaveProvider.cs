using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using TicketUp.SharedKernel;

namespace TicketUp.Payments.Providers;

/// <param name="Currency">Each Wave key belongs to one wallet, so it only takes one currency.</param>
/// <param name="SigningSecret">Only for keys made with "request signing" on.</param>
internal sealed record WaveSettings(string BaseUrl, string ApiKey, string WebhookSecret, string? SigningSecret, string Currency) : IProviderSettings
{
    public bool IsTest => false; // Wave has no test mode in its docs.
    public static WaveSettings Read(ProviderConfig c)
        => new(c.Url("BaseUrl", "https://api.wave.com"), c.Required("ApiKey"), c.Required("WebhookSecret"), c.Optional("SigningSecret"), c.Optional("Currency") ?? "XOF");
}

/// <summary>Opens the Wave app or its QR page. Wave only accepts https return addresses, so it won't work from plain localhost.</summary>
internal sealed class WaveProvider(HttpClient http, WaveSettings settings, TimeProvider clock) : IPaymentProvider
{
    public string Name => "Wave";
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("wave", "Wave", CheckoutKind.Redirect, [settings.Currency])];

    public string ChooseReference(Payment payment) => payment.Id.ToString("N");

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Post, "/v1/checkout/sessions", JsonSerializer.Serialize(new
        {
            amount = Money.ToMajorText(start.Payment.Amount, start.Payment.Currency),
            currency = start.Payment.Currency,
            client_reference = start.Payment.ProviderReference,
            success_url = start.ReturnUrl,
            error_url = start.ReturnUrl
        }), ct);
        if (reply.SaidNo) throw new PaymentRefusedException(Name, reply);
        return reply.Body.Text("wave_launch_url") is { } page ? new StartedPayment(start.Payment.ProviderReference!, page) : throw reply.Unclear(Name);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/v1/checkout/sessions/search?client_reference={payment.ProviderReference}", null, ct);
        if (!reply.Ok) throw reply.Unclear(Name);
        var sessions = reply.Body.List("result").Where(s => s.Text("client_reference") == payment.ProviderReference).ToList();

        foreach (var session in sessions.Where(s => s.Text("payment_status") == "succeeded"))
        {
            var currency = session.Text("currency") ?? "";
            return new(MoneyState.Succeeded, Money.FromMajor(session.Number("amount") ?? 0, currency), currency, Receipt: session.Text("id"));
        }
        // While a page is open the buyer can still try again, even after a failed try.
        return sessions.Count > 0 && sessions.All(s => s.Text("checkout_status") == "expired")
            ? new(MoneyState.Failed, Problem: "The Wave payment page ran out of time.")
            : new(MoneyState.Pending);
    }

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        if (refund.Amount != payment.Amount) return RefundAnswer.OnlyWhole(Name);
        // Wave says asking twice is fine: it only pays back once.
        var reply = await CallAsync(HttpMethod.Post, $"/v1/checkout/sessions/{payment.Receipt}/refund", null, ct);
        if (reply.SaidNo) return RefundAnswer.No(Name, reply);
        return reply.Ok ? new(MoneyState.Succeeded, payment.Receipt) : throw reply.Unclear(Name);
    }

    public Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct) => RefundAsync(refund, payment, ct);

    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        // Looks like: t=1639081943,v1=abc,v1=def. There can be several signatures while a secret is being changed.
        var parts = request.Headers["Wave-Signature"].ToString().Split(',', StringSplitOptions.TrimEntries);
        var time = parts.FirstOrDefault(p => p.StartsWith("t=", StringComparison.Ordinal))?[2..];
        if (!long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return null;
        if (Math.Abs(clock.GetUtcNow().ToUnixTimeSeconds() - seconds) > 300) return null; // Someone may be replaying an old one.

        var body = await request.ReadBodyAsync(ct);
        var expected = Sign(settings.WebhookSecret, time, body);
        if (!parts.Any(p => p.StartsWith("v1=", StringComparison.Ordinal) && ProviderCalls.SameSecret(p[3..], expected))) return null;
        return new Callback(ProviderCalls.Parse(body).Text("data", "client_reference"));
    }

    private static string Sign(string secret, string time, byte[] body)
        => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(time).Concat(body).ToArray()));

    private Task<Reply> CallAsync(HttpMethod method, string path, string? body, CancellationToken ct)
        => http.CallAsync(method, settings.BaseUrl + path, body, h =>
        {
            h.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            if (settings.SigningSecret is not { } secret) return;
            var time = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            h.Add("Wave-Signature", $"t={time},v1={Sign(secret, time, Encoding.UTF8.GetBytes(body ?? ""))}");
        }, ct);
}
