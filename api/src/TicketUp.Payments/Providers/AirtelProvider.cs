using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using TicketUp.SharedKernel;

namespace TicketUp.Payments.Providers;

internal sealed record AirtelSettings(string BaseUrl, string ClientId, string ClientSecret, string Country, string PhonePrefix, string Currency) : IProviderSettings
{
    public bool IsTest => BaseUrl.Contains("uat", StringComparison.OrdinalIgnoreCase);
    public static AirtelSettings Read(ProviderConfig c) => new(
        c.Url("BaseUrl", "https://openapiuat.airtel.africa"), c.Required("ClientId"), c.Required("ClientSecret"),
        c.Optional("Country") ?? "UG", c.Optional("PhonePrefix") ?? "256", c.Optional("Currency") ?? "UGX");
}

/// <summary>
/// The buyer approves on their phone. Airtel only shows its docs after sign-in, so this follows what several published clients do (their v1 API).
/// Try it on Airtel's test system before trusting it with real money.
/// </summary>
internal sealed class AirtelProvider(HttpClient http, AirtelSettings settings, ProviderTokens tokens) : IPaymentProvider
{
    public string Name => "Airtel";
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("airtel", "Airtel Money", CheckoutKind.Phone, [settings.Currency])];

    public string ChooseReference(Payment payment) => payment.Id.ToString("N");

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var payment = start.Payment;
        var prefix = $"+{settings.PhonePrefix}";
        if (!payment.Phone!.StartsWith(prefix, StringComparison.Ordinal)) throw new PaymentRefusedException($"Use an Airtel number that starts with {prefix}.");

        var reply = await CallAsync(HttpMethod.Post, "/merchant/v1/payments/", new
        {
            reference = new string([.. start.OrderReference.Where(char.IsAsciiLetterOrDigit)]),
            subscriber = new { country = settings.Country, currency = settings.Currency, msisdn = payment.Phone[prefix.Length..] }, // They want it without the country code.
            transaction = new { amount = Money.ToMajor(payment.Amount, payment.Currency), country = settings.Country, currency = settings.Currency, id = payment.ProviderReference }
        }, ct);
        if (reply.SaidNo) throw new PaymentRefusedException(Name, reply);
        if (!reply.Ok) throw reply.Unclear(Name);

        // Airtel also answers 200 when it refuses, so look inside.
        var code = reply.Body.Text("status", "response_code");
        if (IsYes(reply) || code is "DP00800001006") return new StartedPayment(payment.ProviderReference!);
        throw code is null or "DP00800001000" ? reply.Unclear(Name) : new PaymentRefusedException(Explain(code));
    }

    private static bool IsYes(Reply reply)
        => reply.Body.At("status", "success").ValueKind == System.Text.Json.JsonValueKind.True || string.Equals(reply.Body.Text("status", "success"), "true", StringComparison.OrdinalIgnoreCase);

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/standard/v1/payments/{payment.ProviderReference}", null, ct);
        if (!reply.Ok && !reply.SaidNo) throw reply.Unclear(Name);
        var transaction = reply.Body.At("data", "transaction");
        return transaction.Text("status") switch
        {
            // They don't repeat the amount. The buyer can't change it on the phone, so it's what we asked for.
            "TS" => new(MoneyState.Succeeded, payment.Amount, payment.Currency, Receipt: transaction.Text("airtel_money_id")),
            "TF" => new(MoneyState.Failed, Problem: Explain(reply.Body.Text("status", "response_code"))),
            "TE" => new(MoneyState.Failed, Problem: "Nobody approved the payment in time."),
            _ => new(MoneyState.Pending)
        };
    }

    private static string Explain(string? code) => code switch
    {
        "DP00800001002" => "The PIN was wrong.",
        "DP00800001003" => "That number has reached its Airtel limit.",
        "DP00800001005" => "No PIN was entered.",
        "DP00800001007" => "There isn't enough money on that number.",
        "DP00800001024" or "DP00800001029" => "Nobody approved the payment in time.",
        _ => "Airtel could not take this payment."
    };

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        if (refund.Amount != payment.Amount) return RefundAnswer.OnlyWhole(Name);
        if (payment.Receipt is null) return new(MoneyState.Failed, Problem: "Airtel never gave us its ID for this payment, so we can't refund it.", CanRetry: false);
        Reply reply;
        try { reply = await CallAsync(HttpMethod.Post, "/standard/v1/payments/refund", new { transaction = new { airtel_money_id = payment.Receipt } }, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return NotSure; }

        if (reply.SaidNo) return RefundAnswer.No(Name, reply);
        if (!reply.Ok) return NotSure;
        return IsYes(reply)
            ? new(MoneyState.Succeeded, reply.Body.Text("data", "transaction", "airtel_money_id"))
            : new(MoneyState.Failed, Problem: $"Airtel refused this refund. {reply.Body.Text("status", "message")}".Trim(), CanRetry: false);
    }

    /// <summary>We don't know what Airtel does when asked twice, so a person decides.</summary>
    private static RefundAnswer NotSure => new(MoneyState.Failed, Problem: "Airtel didn't answer clearly. Check there before you try again, or it may be paid twice.", CanRetry: false);

    public Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct) => Task.FromResult(NotSure);

    /// <summary>We only take from it which payment to ask about, so it doesn't matter if someone fakes one.</summary>
    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
        => ProviderCalls.Parse(await request.ReadBodyAsync(ct)).Text("transaction", "id") is { } reference ? new Callback(reference) : null;

    private async Task<Reply> CallAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var token = await tokens.GetAsync("Airtel", () => http.CallAsync(HttpMethod.Post, $"{settings.BaseUrl}/auth/oauth2/token",
            new { client_id = settings.ClientId, client_secret = settings.ClientSecret, grant_type = "client_credentials" }, _ => { }, ct));
        var reply = await http.CallAsync(method, settings.BaseUrl + path, body, h =>
        {
            h.Authorization = new AuthenticationHeaderValue("Bearer", token);
            h.Add("X-Country", settings.Country);
            h.Add("X-Currency", settings.Currency);
        }, ct);
        if (reply.Status == 401) tokens.Forget("Airtel");
        return reply;
    }
}
