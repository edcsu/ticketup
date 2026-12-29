using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using TicketUp.SharedKernel;

namespace TicketUp.Payments.Providers;

internal sealed record FlutterwaveSettings(string BaseUrl, string SecretKey, string WebhookHash) : IProviderSettings
{
    public bool IsTest => SecretKey.StartsWith("FLWSECK_TEST", StringComparison.OrdinalIgnoreCase);
    public static FlutterwaveSettings Read(ProviderConfig c) => new(c.Url("BaseUrl", "https://api.flutterwave.com/v3"), c.Required("SecretKey"), c.Required("WebhookHash"));
}

/// <summary>Sends the buyer to Flutterwave's page. This is their v3 API. Amounts are in whole currency units, not cents.</summary>
internal sealed class FlutterwaveProvider(HttpClient http, FlutterwaveSettings settings, TimeProvider clock) : IPaymentProvider
{
    private const int PageMinutes = 60;

    public string Name => "Flutterwave";
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("flutterwave", "Card or mobile money (Flutterwave)", CheckoutKind.Redirect, ["UGX", "KES", "USD", "XOF"])];

    public string ChooseReference(Payment payment) => payment.Id.ToString("N");

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Post, "/payments", new
        {
            tx_ref = start.Payment.ProviderReference,
            amount = Money.ToMajor(start.Payment.Amount, start.Payment.Currency),
            currency = start.Payment.Currency,
            redirect_url = start.ReturnUrl,
            session_duration = PageMinutes,
            customer = new { email = start.BuyerEmail, name = start.BuyerName },
            customizations = new { title = $"Tickets, order {start.OrderReference}" }
        }, ct);
        if (reply.SaidNo) throw new PaymentRefusedException(Name, reply);
        return reply.Body.Text("data", "link") is { } page ? new StartedPayment(start.Payment.ProviderReference!, page) : throw reply.Unclear(Name);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var data = await FindAsync(payment, ct);
        if (data.Text("status") == "successful")
        {
            var currency = data.Text("currency") ?? "";
            return new(MoneyState.Succeeded, Money.FromMajor(data.Number("amount") ?? 0, currency), currency, Receipt: data.Text("id"));
        }
        // The page stays open after a failed try, so the buyer may still pay until it closes.
        var isClosed = clock.GetUtcNow().UtcDateTime - payment.CreatedAtUtc > TimeSpan.FromMinutes(PageMinutes + 10);
        return isClosed && data.Text("status") == "failed" ? new(MoneyState.Failed, Problem: "The payment didn't go through.") : new(MoneyState.Pending);
    }

    private async Task<JsonElement> FindAsync(Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/transactions/verify_by_reference?tx_ref={payment.ProviderReference}", null, ct);
        if (!reply.Ok && !reply.SaidNo) throw reply.Unclear(Name);
        var data = reply.Body.At("data");
        return data.Text("tx_ref") == payment.ProviderReference ? data : default;
    }

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        var paid = await FindAsync(payment, ct);
        if (paid.Text("id") is not { } id) throw new HttpRequestException("Flutterwave could not find the payment to refund.");

        // Asking twice would refund twice, so first look for one we already made.
        for (var page = 1; ; page++)
        {
            var made = await CallAsync(HttpMethod.Get, $"/refunds?from={refund.CreatedAtUtc.AddDays(-1):yyyy-MM-dd}&to={clock.GetUtcNow().AddDays(1):yyyy-MM-dd}&page={page}", null, ct);
            if (!made.Ok) throw made.Unclear(Name);
            foreach (var old in made.Body.List("data"))
                if ((old.Text("comment") ?? old.Text("comments"))?.Contains(refund.Id.ToString("N")) == true && Read(old) is { State: not MoneyState.Failed } answer) return answer;

            var pages = made.Body.At("meta", "page_info");
            if (page >= (pages.Number("total_pages") ?? 1)) break;
            // Better to stop than to refund twice because we couldn't see the whole list.
            if (pages.Number("current_page") != page) throw new HttpRequestException("Flutterwave didn't show us its full list of refunds.");
        }

        var reply = await CallAsync(HttpMethod.Post, $"/transactions/{id}/refund", new { amount = Money.ToMajor(refund.Amount, refund.Currency), comments = $"TicketUp refund {refund.Id:N}" }, ct);
        if (reply.SaidNo) return RefundAnswer.No(Name, reply);
        return reply.Ok ? Read(reply.Body.At("data")) : throw reply.Unclear(Name);
    }

    public async Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/refunds/{refund.ProviderReference}", null, ct);
        if (!reply.Ok) throw reply.Unclear(Name);
        // Their docs show this answer without the usual "data" around it.
        return Read(reply.Body.At("data") is { ValueKind: JsonValueKind.Object } data ? data : reply.Body);
    }

    private static RefundAnswer Read(JsonElement data)
    {
        var status = data.Text("status") ?? "";
        var id = data.Text("id");
        // Plain "completed" only means they accepted it. "completed-momo" and the like mean the buyer has the money.
        if (status.StartsWith("completed", StringComparison.Ordinal) && status != "completed") return new(MoneyState.Succeeded, id);
        if (status == "failed" || SendingFailed(data)) return new(MoneyState.Failed, id, "Flutterwave could not send this refund.", CanRetry: false);
        return new(MoneyState.Pending, id);
    }

    /// <summary>The result of sending the money is tucked away as JSON inside a text field.</summary>
    private static bool SendingFailed(JsonElement data)
        => data.At("meta") is { ValueKind: JsonValueKind.String } meta
            && ProviderCalls.Parse(Encoding.UTF8.GetBytes(meta.GetString()!)).Text("disburse_status") == "failed";

    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
        => ProviderCalls.SameSecret(request.Headers["verif-hash"], settings.WebhookHash)
            ? new Callback(ProviderCalls.Parse(await request.ReadBodyAsync(ct)).Text("data", "tx_ref"))
            : null;

    private Task<Reply> CallAsync(HttpMethod method, string path, object? body, CancellationToken ct)
        => http.CallAsync(method, settings.BaseUrl + path, body, h => h.Authorization = new AuthenticationHeaderValue("Bearer", settings.SecretKey), ct);
}
