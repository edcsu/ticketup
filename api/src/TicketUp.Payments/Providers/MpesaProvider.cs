using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using TicketUp.SharedKernel;

namespace TicketUp.Payments.Providers;

/// <param name="ShortCode">Your PayBill number, or the store number of a till.</param>
/// <param name="TillNumber">Only for tills. Leave it out for a PayBill.</param>
/// <param name="CallbackKey">Any long random text. Safaricom doesn't sign callbacks, so this is how we know they're real.</param>
/// <param name="Initiator">For refunds, along with SecurityCredential. Without them, refunds are paid by hand.</param>
internal sealed record MpesaSettings(
    string BaseUrl, string ConsumerKey, string ConsumerSecret, string ShortCode, string PassKey, string? TillNumber, string CallbackKey, string? Initiator, string? SecurityCredential, string CallbackUrl) : IProviderSettings
{
    public bool IsTest => BaseUrl.Contains("sandbox", StringComparison.OrdinalIgnoreCase);
    public static MpesaSettings Read(ProviderConfig c) => new(
        c.Url("BaseUrl", "https://sandbox.safaricom.co.ke"), c.Required("ConsumerKey"), c.Required("ConsumerSecret"), c.Required("ShortCode"), c.Required("PassKey"),
        c.Optional("TillNumber"), c.Required("CallbackKey"), c.Optional("Initiator"), c.Optional("Initiator") is null ? null : c.Required("SecurityCredential"), c.CallbackUrl(MpesaProvider.UrlName));
}

/// <summary>Safaricom's Daraja API. The buyer types their PIN on their phone. Whole shillings only.</summary>
internal sealed class MpesaProvider(HttpClient http, MpesaSettings settings, ProviderTokens tokens, TimeProvider clock) : IPaymentProvider
{
    /// <summary>Safaricom can be picky about its own names inside callback addresses, so we don't use "mpesa" there.</summary>
    public const string UrlName = "daraja";

    public string Name => "Mpesa";
    public string CallbackName => UrlName;
    public IReadOnlyList<PaymentMethod> Methods { get; } = [new("mpesa", "M-Pesa", CheckoutKind.Phone, ["KES"], WholeAmountsOnly: true)];

    /// <summary>Safaricom picks the reference, so we only know it once they answer.</summary>
    public string? ChooseReference(Payment payment) => null;

    public async Task<StartedPayment> StartAsync(PaymentStart start, CancellationToken ct)
    {
        var phone = start.Payment.Phone!.TrimStart('+');
        if (!phone.StartsWith("254", StringComparison.Ordinal)) throw new PaymentRefusedException("Use a Safaricom number that starts with +254.");

        var (password, time) = Password();
        var reply = await CallAsync("/mpesa/stkpush/v1/processrequest", new
        {
            BusinessShortCode = settings.ShortCode,
            Password = password,
            Timestamp = time,
            TransactionType = settings.TillNumber is null ? "CustomerPayBillOnline" : "CustomerBuyGoodsOnline",
            Amount = Whole(start.Payment.Amount),
            PartyA = phone,
            PartyB = settings.TillNumber ?? settings.ShortCode,
            PhoneNumber = phone,
            CallBackURL = $"{settings.CallbackUrl}?key={Uri.EscapeDataString(settings.CallbackKey)}&payment={start.Payment.Id}",
            AccountReference = start.OrderReference[..Math.Min(start.OrderReference.Length, 12)],
            TransactionDesc = "Tickets"
        }, ct);
        if (reply.SaidNo) throw new PaymentRefusedException(Name, reply);
        return reply.Ok && reply.Body.Text("ResponseCode") == "0" && reply.Body.Text("CheckoutRequestID") is { } reference ? new StartedPayment(reference) : throw reply.Unclear(Name);
    }

    public async Task<ProviderAnswer> GetStatusAsync(Payment payment, CancellationToken ct)
    {
        var (password, time) = Password();
        var reply = await CallAsync("/mpesa/stkpushquery/v1/query",
            new { BusinessShortCode = settings.ShortCode, Password = password, Timestamp = time, CheckoutRequestID = payment.ProviderReference }, ct);
        // While the buyer is still typing, Safaricom answers with an error instead of "pending".
        if (!reply.Ok) return new(MoneyState.Pending);
        return reply.Body.Text("ResultCode") switch
        {
            // They don't repeat the amount. The buyer can't change it on the phone, so it's what we asked for.
            "0" => new(MoneyState.Succeeded, payment.Amount, payment.Currency),
            null or "4999" => new(MoneyState.Pending),
            "1" => new(MoneyState.Failed, Problem: "There isn't enough money on that number."),
            "1032" => new(MoneyState.Failed, Problem: "The payment was cancelled on the phone."),
            "1037" => new(MoneyState.Failed, Problem: "We couldn't reach that phone, or nobody answered in time."),
            "2001" => new(MoneyState.Failed, Problem: "The PIN was wrong."),
            _ => new(MoneyState.Failed, Problem: "M-Pesa could not take this payment.")
        };
    }

    public async Task<RefundAnswer> RefundAsync(Refund refund, Payment payment, CancellationToken ct)
    {
        if (settings.Initiator is null) return RefundAnswer.NotSetUp("M-Pesa");
        // Their docs don't say what happens with part of a payment, so we don't gamble on it.
        if (refund.Amount != payment.Amount) return RefundAnswer.OnlyWhole("M-Pesa");
        if (payment.Receipt is null) return new(MoneyState.Failed, Problem: "M-Pesa never sent us the receipt number, so we can't refund this for you. Please pay it back by hand.", CanRetry: false);

        var resultUrl = $"{settings.CallbackUrl}/refunds/{refund.Id}?key={Uri.EscapeDataString(settings.CallbackKey)}";
        var reply = await CallAsync("/mpesa/reversal/v1/request", new
        {
            Initiator = settings.Initiator,
            SecurityCredential = settings.SecurityCredential,
            CommandID = "TransactionReversal",
            TransactionID = payment.Receipt,
            Amount = Whole(refund.Amount),
            ReceiverParty = settings.ShortCode,
            RecieverIdentifierType = "11", // Their spelling.
            ResultURL = resultUrl,
            QueueTimeOutURL = resultUrl,
            Remarks = "Ticket refund"
        }, ct);
        if (reply.SaidNo) return RefundAnswer.No("M-Pesa", reply);
        return reply.Ok && reply.Body.Text("ResponseCode") == "0" ? new(MoneyState.Pending, reply.Body.Text("ConversationID")) : throw reply.Unclear("M-Pesa");
    }

    /// <summary>The answer only ever comes as a callback. There is no way to ask for it.</summary>
    public Task<RefundAnswer> GetRefundStatusAsync(Refund refund, Payment payment, CancellationToken ct)
        => Task.FromResult(refund.HasWaited(TimeSpan.FromDays(1), clock.GetUtcNow().UtcDateTime)
            ? new RefundAnswer(MoneyState.Failed, Problem: "M-Pesa took this refund but never confirmed it. Check the M-PESA portal before you do anything.", CanRetry: false)
            : new RefundAnswer(MoneyState.Pending));

    public async Task<Callback?> ReadCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        if (!HasKey(request)) return null;
        var callback = ProviderCalls.Parse(await request.ReadBodyAsync(ct)).At("Body", "stkCallback");
        // Refunds need this receipt number, and this is the only place they tell us.
        var receipt = callback.List("CallbackMetadata", "Item").FirstOrDefault(i => i.Text("Name") == "MpesaReceiptNumber").Text("Value");
        return new Callback(callback.Text("CheckoutRequestID"), receipt, Guid.TryParse(request.Query["payment"], out var id) ? id : null);
    }

    public async Task<RefundAnswer?> ReadRefundCallbackAsync(HttpRequest request, CancellationToken ct)
    {
        if (!HasKey(request)) return null;
        var result = ProviderCalls.Parse(await request.ReadBodyAsync(ct)).At("Result");
        return result.Text("ResultCode") switch
        {
            null => new(MoneyState.Pending),
            "0" => new(MoneyState.Succeeded, result.Text("TransactionID")),
            // We only ever reverse whole payments, so "already reversed" means the buyer has their money.
            "R000001" => new(MoneyState.Succeeded, result.Text("TransactionID")),
            _ => new(MoneyState.Failed, Problem: $"M-Pesa could not send this refund. {result.Text("ResultDesc")}".Trim(), CanRetry: false)
        };
    }

    private bool HasKey(HttpRequest request) => ProviderCalls.SameSecret(request.Query["key"], settings.CallbackKey);

    private static string Whole(long cents) => cents % 100 == 0 ? (cents / 100).ToString(CultureInfo.InvariantCulture) : throw new PaymentRefusedException("M-Pesa only takes whole shillings.");

    private (string Password, string Time) Password()
    {
        var time = clock.GetUtcNow().ToOffset(TimeSpan.FromHours(3)).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture); // Kenyan time.
        return (Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.ShortCode + settings.PassKey + time)), time);
    }

    private async Task<Reply> CallAsync(string path, object body, CancellationToken ct)
    {
        var token = await tokens.GetAsync("M-Pesa", () => http.CallAsync(HttpMethod.Get, $"{settings.BaseUrl}/oauth/v1/generate?grant_type=client_credentials", null,
            h => h.Authorization = new AuthenticationHeaderValue("Basic", ProviderCalls.Basic(settings.ConsumerKey, settings.ConsumerSecret)), ct));
        var reply = await http.CallAsync(HttpMethod.Post, settings.BaseUrl + path, body, h => h.Authorization = new AuthenticationHeaderValue("Bearer", token), ct);
        // An old token gets a 401, or a 404 with this code.
        if (reply.Status == 401 || reply.Body.Text("errorCode") == "404.001.03")
        {
            tokens.Forget("M-Pesa");
            return new Reply(503, reply.Body); // Not a real "no". The next try gets a new token.
        }
        return reply;
    }
}
