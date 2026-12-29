using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace TicketUp.Tests.Support;

public sealed class FakeCharge
{
    public required string Provider { get; init; }
    public required string Reference { get; init; }
    public required string Currency { get; init; }
    /// <summary>In the provider's own units: whole units for most, cents for Paystack.</summary>
    public required decimal Amount { get; set; }
    public string? Phone { get; init; }
    public string? CallbackUrl { get; init; }
    /// <summary>Our own ID for the payment, for providers that pick their own reference.</summary>
    public string? OurId { get; init; }
    public string State { get; set; } = "waiting"; // waiting, paid, failed, expired
    public int Number { get; } = RandomNumberGenerator.GetInt32(1000, int.MaxValue);
    public string Receipt { get; } = RandomNumberGenerator.GetHexString(10);
}

public sealed class FakeRefund
{
    public required string Id { get; init; }
    public required FakeCharge Charge { get; init; }
    public required decimal Amount { get; init; }
    public string? Note { get; init; }
    public string? CallbackUrl { get; init; }
    public string State { get; set; } = "waiting"; // waiting, paid, failed
}

/// <summary>
/// Stands in for all the outside services. It's strict: wrong keys, missing headers or a badly written amount get refused.
/// It follows the providers' docs. It is not proof that the real ones behave the same.
/// </summary>
public sealed class FakeProviders : HttpMessageHandler
{
    public const string CallbackBase = "https://tickets.test";

    public ConcurrentBag<FakeCharge> Charges { get; } = [];
    public ConcurrentBag<FakeRefund> Refunds { get; } = [];
    public ConcurrentBag<Dictionary<string, string>> Texts { get; } = [];

    /// <summary>The next request with this in its address does its work, but the answer never arrives.</summary>
    public string? LoseNextAnswerTo { get; set; }
    /// <summary>What happens to new refunds: waiting, paid or failed.</summary>
    public string NewRefundsAre { get; set; } = "paid";
    public int TextStatus { get; set; } = 101;

    public static Dictionary<string, string> Settings { get; } = new()
    {
        ["Payments:Providers:1"] = "Paystack", ["Payments:Providers:2"] = "Flutterwave", ["Payments:Providers:3"] = "Wave",
        ["Payments:Providers:4"] = "Mtn", ["Payments:Providers:5"] = "Airtel", ["Payments:Providers:6"] = "Mpesa",
        ["Payments:Providers:7"] = "Stripe", ["Payments:Stripe:SecretKey"] = "sk_test_2", ["Payments:Stripe:WebhookSecret"] = "stripe-hook",
        ["Payments:CallbackBaseUrl"] = CallbackBase,
        ["Payments:Paystack:SecretKey"] = "sk_test_1",
        ["Payments:Flutterwave:SecretKey"] = "FLWSECK_TEST-1", ["Payments:Flutterwave:WebhookHash"] = "flutter-hash",
        ["Payments:Wave:ApiKey"] = "wave-key", ["Payments:Wave:WebhookSecret"] = "wave-hook", ["Payments:Wave:SigningSecret"] = "wave-sign",
        ["Payments:Mtn:Collection:SubscriptionKey"] = "collect-sub", ["Payments:Mtn:Collection:ApiUser"] = "collect-user", ["Payments:Mtn:Collection:ApiKey"] = "collect-key",
        ["Payments:Mtn:Disbursement:SubscriptionKey"] = "send-sub", ["Payments:Mtn:Disbursement:ApiUser"] = "send-user", ["Payments:Mtn:Disbursement:ApiKey"] = "send-key",
        ["Payments:Airtel:ClientId"] = "airtel-id", ["Payments:Airtel:ClientSecret"] = "airtel-secret",
        ["Payments:Mpesa:ConsumerKey"] = "saf-key", ["Payments:Mpesa:ConsumerSecret"] = "saf-secret", ["Payments:Mpesa:ShortCode"] = "174379", ["Payments:Mpesa:PassKey"] = "saf-pass",
        ["Payments:Mpesa:CallbackKey"] = "saf-callback", ["Payments:Mpesa:Initiator"] = "tester", ["Payments:Mpesa:SecurityCredential"] = "secret",
        ["Notifications:Sms:Provider"] = "AfricasTalking", ["Notifications:Sms:AfricasTalking:Username"] = "sandbox", ["Notifications:Sms:AfricasTalking:ApiKey"] = "at-key",
        ["Notifications:Sms:AfricasTalking:SenderId"] = "TicketUp"
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var call = new Call(request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        var (status, body) = request.RequestUri!.Host switch
        {
            "api.paystack.co" => Paystack(call),
            "api.flutterwave.com" => Flutterwave(call),
            "api.wave.com" => Wave(call),
            "api.stripe.com" => Stripe(call),
            "sandbox.momodeveloper.mtn.com" => Mtn(call),
            "openapiuat.airtel.africa" => Airtel(call),
            "sandbox.safaricom.co.ke" => Mpesa(call),
            "api.sandbox.africastalking.com" => AfricasTalking(call),
            var host => throw new InvalidOperationException($"The app called {host}, which no test expects.")
        };
        if (LoseNextAnswerTo is { } lost && call.Path.Contains(lost, StringComparison.Ordinal) && request.Method == HttpMethod.Post)
        {
            LoseNextAnswerTo = null;
            // What HttpClient does when time runs out.
            throw new TaskCanceledException("The answer got lost.");
        }
        return new HttpResponseMessage((HttpStatusCode)status) { Content = body is null ? new ByteArrayContent([]) : JsonContent.Create(body, options: JsonSerializerOptions.Default) };
    }

    private sealed class Call(HttpRequestMessage request, string text)
    {
        public string Path { get; } = request.RequestUri!.AbsolutePath;
        public string Route { get; } = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        public string Text { get; } = text;
        public JsonNode Body => field ??= JsonNode.Parse(Text)!;
        public string? Query(string name) => HttpUtility.ParseQueryString(request.RequestUri!.Query)[name];
        public string? Header(string name) => request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;
        public bool Has(string scheme, string value) => Header("Authorization") == $"{scheme} {value}";
        public string Last => Path[(Path.LastIndexOf('/') + 1)..];
        public string Before(string end) => Path[..^end.Length] is var start ? start[(start.LastIndexOf('/') + 1)..] : "";
    }

    private static readonly (int, object?) BadKeys = (401, new { message = "Invalid key" });
    private static string Basic(string pair) => Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));
    private static (int, object?) Bad(string why) => (400, new { message = why });
    private FakeCharge? Find(string provider, string? reference) => Charges.FirstOrDefault(c => c.Provider == provider && c.Reference == reference);

    private FakeRefund AddRefund(FakeCharge charge, decimal amount, string? note = null, string? id = null, string? callbackUrl = null)
    {
        var refund = new FakeRefund { Id = id ?? RandomNumberGenerator.GetInt32(1000, int.MaxValue).ToString(), Charge = charge, Amount = amount, Note = note, CallbackUrl = callbackUrl, State = NewRefundsAre };
        Refunds.Add(refund);
        return refund;
    }

    private (int, object?) Paystack(Call call)
    {
        if (!call.Has("Bearer", "sk_test_1")) return BadKeys;
        object Show(FakeRefund r) => new { id = long.Parse(r.Id), amount = r.Amount, merchant_note = r.Note, status = r.State switch { "paid" => "processed", "failed" => "failed", _ => "pending" } };
        switch (call.Route)
        {
            case "POST /transaction/initialize":
                var body = call.Body;
                if (body["email"] is null || (string?)body["currency"] is not ("KES" or "USD")) return Bad("Currency not supported by merchant");
                Charges.Add(new() { Provider = "Paystack", Reference = (string)body["reference"]!, Amount = (long)body["amount"]!, Currency = (string)body["currency"]! });
                return (200, new { status = true, data = new { authorization_url = "https://checkout.paystack.com/x", reference = (string)body["reference"]! } });
            case "GET /refund":
                return (200, new { status = true, data = Refunds.Where(r => r.Charge.Provider == "Paystack").Select(Show) });
            case "POST /refund":
                var charge = Find("Paystack", (string?)call.Body["transaction"])!;
                return (200, new { status = true, data = Show(AddRefund(charge, (long)call.Body["amount"]!, (string?)call.Body["merchant_note"])) });
            case var route when route.StartsWith("GET /refund/"):
                return (200, new { status = true, data = Show(Refunds.Single(r => r.Id == call.Last)) });
            case var route when route.StartsWith("GET /transaction/verify/"):
                if (Find("Paystack", call.Last) is not { } found) return Bad("Transaction reference not found.");
                return (200, new { status = true, data = new { id = 77, reference = found.Reference, amount = found.Amount, currency = found.Currency, status = found.State switch { "paid" => "success", "failed" => "failed", _ => "abandoned" } } });
            default: return (404, null);
        }
    }

    private (int, object?) Flutterwave(Call call)
    {
        if (!call.Has("Bearer", "FLWSECK_TEST-1")) return BadKeys;
        object Show(FakeRefund r) => new { id = long.Parse(r.Id), amount_refunded = r.Amount, comment = r.Note, status = r.State switch { "paid" => "completed-momo", "failed" => "failed", _ => "completed" } };
        switch (call.Route)
        {
            case "POST /v3/payments":
                var body = call.Body;
                if (body["customer"]?["email"] is null || body["redirect_url"] is null) return Bad("customer is required");
                Charges.Add(new() { Provider = "Flutterwave", Reference = (string)body["tx_ref"]!, Amount = (decimal)body["amount"]!, Currency = (string)body["currency"]! });
                return (200, new { status = "success", data = new { link = "https://checkout.flutterwave.com/x" } });
            case "GET /v3/transactions/verify_by_reference":
                // They only know a payment once the buyer has tried to pay.
                if (Find("Flutterwave", call.Query("tx_ref")) is not { State: not "waiting" } found) return Bad("No transaction was found for this id");
                return (200, new { status = "success", data = new { id = found.Number, tx_ref = found.Reference, amount = found.Amount, currency = found.Currency, status = found.State == "paid" ? "successful" : "failed" } });
            case "GET /v3/refunds":
                // One per page, so the app has to look at all of them.
                var all = Refunds.Where(r => r.Charge.Provider == "Flutterwave").OrderBy(r => r.Id).ToList();
                var page = int.Parse(call.Query("page")!);
                return (200, new { status = "success", meta = new { page_info = new { total = all.Count, current_page = page, total_pages = all.Count } }, data = all.Skip(page - 1).Take(1).Select(Show) });
            case var route when route.StartsWith("POST /v3/transactions/"):
                var note = (string)call.Body["comments"]!;
                var refund = AddRefund(Charges.Single(c => c.Number.ToString() == call.Before("/refund")), (decimal)call.Body["amount"]!, note);
                return (200, new { status = "success", data = new { id = long.Parse(refund.Id), amount_refunded = refund.Amount, comments = note, status = "completed" } });
            case var route when route.StartsWith("GET /v3/refunds/"):
                return (200, Show(Refunds.Single(r => r.Id == call.Last)));
            default: return (404, null);
        }
    }

    private (int, object?) Wave(Call call)
    {
        if (!call.Has("Bearer", "wave-key")) return BadKeys;
        var signature = call.Header("Wave-Signature")!.Split(',');
        if (signature[1] != $"v1={Hmac("wave-sign", signature[0][2..] + call.Text)}") return (401, new { code = "invalid-signature" });
        object Show(FakeCharge c) => new
        {
            id = $"cos-{c.Receipt}", client_reference = c.Reference, amount = c.Amount.ToString(CultureInfo.InvariantCulture), currency = c.Currency, wave_launch_url = "https://pay.wave.com/c/x",
            checkout_status = c.State switch { "paid" => "complete", "expired" => "expired", _ => "open" }, payment_status = c.State switch { "paid" => "succeeded", "waiting" => "processing", _ => "cancelled" }
        };
        if (call.Route == "POST /v1/checkout/sessions")
        {
            var body = call.Body;
            if (!((string)body["success_url"]!).StartsWith("https://") || ((string)body["amount"]!).Contains('.') || (string?)body["currency"] != "XOF") return Bad("request-validation-error");
            var charge = new FakeCharge { Provider = "Wave", Reference = (string)body["client_reference"]!, Amount = decimal.Parse((string)body["amount"]!), Currency = "XOF" };
            Charges.Add(charge);
            return (200, Show(charge));
        }
        if (call.Route == "GET /v1/checkout/sessions/search") return (200, new { result = Charges.Where(c => c.Provider == "Wave" && c.Reference == call.Query("client_reference")).Select(Show) });
        if (call.Route.StartsWith("POST") && call.Path.EndsWith("/refund") && Charges.FirstOrDefault(c => $"cos-{c.Receipt}" == call.Before("/refund")) is { State: "paid" } paid)
        {
            if (!Refunds.Any(r => r.Charge == paid)) AddRefund(paid, paid.Amount);
            return (200, null);
        }
        return (404, new { message = "Not found" });
    }

    private (int, object?) Stripe(Call call)
    {
        if (!call.Has("Bearer", "sk_test_2")) return BadKeys;
        static object Show(FakeCharge c) => new
        {
            id = c.Reference, @object = "checkout.session", amount_total = c.Amount, currency = c.Currency, payment_intent = c.State == "paid" ? $"pi_{c.Receipt}" : null, url = "https://checkout.stripe.com/x",
            status = c.State switch { "paid" => "complete", "expired" => "expired", _ => "open" }, payment_status = c.State == "paid" ? "paid" : "unpaid"
        };
        static object ShowRefund(FakeRefund r) => new { id = r.Id, amount = r.Amount, status = r.State switch { "paid" => "succeeded", "failed" => "failed", _ => "pending" }, metadata = new { ticketup_refund = r.Note } };
        var form = HttpUtility.ParseQueryString(call.Text);
        switch (call.Route)
        {
            case "POST /v1/checkout/sessions":
                var closesIn = long.Parse(form["expires_at"]!) - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var amount = long.Parse(form["line_items[0][price_data][unit_amount]"]!);
                var currency = form["line_items[0][price_data][currency]"]!;
                if (closesIn is < 1800 or > 86400 || currency != currency.ToLowerInvariant() || (currency == "ugx" && amount % 100 != 0) || form["mode"] != "payment" || call.Header("Idempotency-Key") is null)
                    return (400, new { error = new { message = "Invalid request" } });
                var charge = new FakeCharge { Provider = "Stripe", Reference = $"cs_test_{RandomNumberGenerator.GetHexString(12)}", Amount = amount, Currency = currency, OurId = form["client_reference_id"] };
                Charges.Add(charge);
                return (200, Show(charge));
            case "GET /v1/refunds":
                return (200, new { data = Refunds.Where(r => $"pi_{r.Charge.Receipt}" == call.Query("payment_intent")).Select(ShowRefund) });
            case "POST /v1/refunds":
                return (200, ShowRefund(AddRefund(Charges.Single(c => $"pi_{c.Receipt}" == form["payment_intent"]), long.Parse(form["amount"]!), form["metadata[ticketup_refund]"])));
            case var route when route.StartsWith("GET /v1/refunds/"):
                return (200, ShowRefund(Refunds.Single(r => r.Id == call.Last)));
            default:
                return Find("Stripe", call.Last) is { } found ? (200, Show(found)) : (404, new { error = new { message = "No such checkout.session" } });
        }
    }

    private (int, object?) Mtn(Call call)
    {
        var isSend = call.Path.StartsWith("/disbursement/");
        var name = isSend ? "send" : "collect";
        if (call.Header("Ocp-Apim-Subscription-Key") != $"{name}-sub") return BadKeys;
        if (call.Path.EndsWith("/token/")) return call.Has("Basic", Basic($"{name}-user:{name}-key")) ? (200, new { access_token = $"{name}-token", expires_in = 3600 }) : BadKeys;
        if (!call.Has("Bearer", $"{name}-token") || call.Header("X-Target-Environment") != "sandbox") return BadKeys;

        static string Status(string state) => state switch { "paid" => "SUCCESSFUL", "waiting" => "PENDING", _ => "FAILED" };
        if (call.Route.StartsWith("GET"))
        {
            if (isSend) return Refunds.FirstOrDefault(r => r.Id == call.Last) is { } r ? (200, new { status = Status(r.State), reason = r.State == "failed" ? "NOT_ENOUGH_FUNDS" : null }) : (404, null);
            if (Find("Mtn", call.Last) is not { } c) return (404, new { code = "RESOURCE_NOT_FOUND" });
            return (200, new { amount = c.Amount.ToString(CultureInfo.InvariantCulture), currency = c.Currency, financialTransactionId = c.State == "paid" ? "123456" : null, externalId = c.Reference, status = Status(c.State), reason = c.State == "failed" ? new { code = "NOT_ENOUGH_FUNDS", message = "" } : null });
        }

        var id = call.Header("X-Reference-Id")!;
        if (Guid.Parse(id).Version != 4 || (string?)call.Body["currency"] != "EUR") return Bad("Bad request");
        if (isSend)
        {
            if (Refunds.Any(r => r.Id == id)) return (409, new { code = "RESOURCE_ALREADY_EXIST" });
            AddRefund(Find("Mtn", (string?)call.Body["referenceIdToRefund"])!, decimal.Parse((string)call.Body["amount"]!), id: id);
            return (202, null);
        }
        if (call.Header("X-Callback-Url") != $"{CallbackBase}/webhooks/mtn" || (string?)call.Body["payer"]!["partyIdType"] != "MSISDN") return Bad("Bad request");
        if (Find("Mtn", id) is not null) return (409, new { code = "RESOURCE_ALREADY_EXIST" });
        Charges.Add(new() { Provider = "Mtn", Reference = id, Amount = decimal.Parse((string)call.Body["amount"]!), Currency = "EUR", Phone = (string)call.Body["payer"]!["partyId"]! });
        return (202, null);
    }

    private (int, object?) Airtel(Call call)
    {
        if (call.Route == "POST /auth/oauth2/token")
            return (string?)call.Body["client_secret"] == "airtel-secret" && (string?)call.Body["grant_type"] == "client_credentials" ? (200, new { access_token = "airtel-token", expires_in = "180" }) : BadKeys;
        if (!call.Has("Bearer", "airtel-token") || call.Header("X-Country") != "UG" || call.Header("X-Currency") != "UGX") return BadKeys;

        static object Status(bool ok, string code) => new { success = ok, response_code = code, message = "" };
        if (call.Route == "POST /merchant/v1/payments/")
        {
            var (transaction, phone) = (call.Body["transaction"]!, (string)call.Body["subscriber"]!["msisdn"]!);
            if (phone.StartsWith("256")) return (200, new { status = Status(false, "DP00800001010") });
            if (phone.EndsWith("000")) return (200, new { status = Status(false, "DP00800001007") });
            Charges.Add(new() { Provider = "Airtel", Reference = (string)transaction["id"]!, Amount = (decimal)transaction["amount"]!, Currency = (string)transaction["currency"]!, Phone = phone });
            return (200, new { data = new { transaction = new { id = (string)transaction["id"]!, status = "SUCCESS" } }, status = Status(true, "DP00800001006") });
        }
        if (call.Route == "POST /standard/v1/payments/refund")
        {
            AddRefund(Charges.Single(c => c.Receipt == (string?)call.Body["transaction"]!["airtel_money_id"]), -1);
            return (200, new { data = new { transaction = new { airtel_money_id = "R-1", status = "SUCCESS" } }, status = Status(true, "DP00800001001") });
        }
        if (Find("Airtel", call.Last) is not { } charge) return (404, new { status = Status(false, "DP00800001025") });
        return (200, new
        {
            data = new { transaction = new { id = charge.Reference, airtel_money_id = charge.Receipt, status = charge.State switch { "paid" => "TS", "failed" => "TF", "expired" => "TE", _ => "TIP" } } },
            status = Status(true, charge.State == "failed" ? "DP00800001007" : "DP00800001001")
        });
    }

    private (int, object?) Mpesa(Call call)
    {
        if (call.Route == "GET /oauth/v1/generate") return call.Has("Basic", Basic("saf-key:saf-secret")) ? (200, new { access_token = "saf-token", expires_in = "3599" }) : BadKeys;
        if (!call.Has("Bearer", "saf-token")) return BadKeys;
        var body = call.Body;
        switch (call.Route)
        {
            case "POST /mpesa/stkpush/v1/processrequest":
                if ((string?)body["Password"] != Basic($"174379saf-pass{body["Timestamp"]}") || !long.TryParse((string?)body["Amount"], out var amount)) return Bad("Bad Request - Invalid Amount");
                var charge = new FakeCharge { Provider = "Mpesa", Reference = $"ws_CO_{RandomNumberGenerator.GetHexString(12)}", Amount = amount, Currency = "KES", Phone = (string)body["PhoneNumber"]!, CallbackUrl = (string)body["CallBackURL"]! };
                Charges.Add(charge);
                return (200, new { ResponseCode = "0", CheckoutRequestID = charge.Reference });
            case "POST /mpesa/stkpushquery/v1/query":
                var state = Find("Mpesa", (string?)body["CheckoutRequestID"])!.State;
                return state == "waiting" ? (500, new { errorCode = "500.001.1001", errorMessage = "The transaction is being processed" }) : (200, new { ResponseCode = "0", ResultCode = state == "paid" ? "0" : "1032" });
            case "POST /mpesa/reversal/v1/request":
                if ((string?)body["Initiator"] != "tester" || (string?)body["RecieverIdentifierType"] != "11") return Bad("Bad Request");
                AddRefund(Charges.Single(c => c.Receipt == (string?)body["TransactionID"]), long.Parse((string)body["Amount"]!), callbackUrl: (string)body["ResultURL"]!);
                return (200, new { ResponseCode = "0", ConversationID = "AG_1" });
            default: return (404, null);
        }
    }

    private (int, object?) AfricasTalking(Call call)
    {
        if (call.Header("apikey") != "at-key" || call.Route != "POST /version1/messaging") return BadKeys;
        var form = HttpUtility.ParseQueryString(call.Text);
        Texts.Add(form.AllKeys.ToDictionary(k => k!, k => form[k]!));
        return (201, new { SMSMessageData = new { Message = "Sent to 1/1", Recipients = new[] { new { statusCode = TextStatus, number = form["to"], status = TextStatus == 101 ? "Success" : "InvalidPhoneNumber", messageId = "x" } } } });
    }

    private static string Hmac(string secret, string text) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text)));

    /// <summary>The callback the provider would send about this payment. With fake keys if you ask for that.</summary>
    public static HttpRequestMessage Callback(FakeCharge charge, bool genuine = true)
    {
        var url = $"/webhooks/{charge.Provider.ToLowerInvariant()}";
        object body = charge.Provider switch
        {
            "Paystack" => new { @event = "charge.success", data = new { reference = charge.Reference, status = "success" } },
            "Flutterwave" => new { @event = "charge.completed", data = new { tx_ref = charge.Reference, status = "successful" } },
            "Wave" => new { type = "checkout.session.completed", data = new { client_reference = charge.Reference, payment_status = "succeeded" } },
            "Stripe" => new { type = "checkout.session.completed", data = new { @object = new { @object = "checkout.session", id = charge.Reference, client_reference_id = charge.OurId } } },
            "Mtn" => new { externalId = charge.Reference, status = "SUCCESSFUL" },
            "Airtel" => new { transaction = new { id = charge.Reference, status_code = "TS", airtel_money_id = charge.Receipt } },
            _ => new { Body = new { stkCallback = new { CheckoutRequestID = charge.Reference, ResultCode = 0, CallbackMetadata = new { Item = new object[] { new { Name = "Amount", Value = charge.Amount }, new { Name = "MpesaReceiptNumber", Value = charge.Receipt } } } } } }
        };
        var text = JsonSerializer.Serialize(body);
        var request = new HttpRequestMessage(charge.Provider == "Mtn" ? HttpMethod.Put : HttpMethod.Post, url) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        switch (charge.Provider)
        {
            case "Paystack": request.Headers.Add("x-paystack-signature", Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(genuine ? "sk_test_1" : "guess"), Encoding.UTF8.GetBytes(text)))); break;
            case "Flutterwave": request.Headers.Add("verif-hash", genuine ? "flutter-hash" : "guess"); break;
            case "Stripe":
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                request.Headers.Add("Stripe-Signature", $"t={now},v1={Hmac(genuine ? "stripe-hook" : "guess", $"{now}.{text}")}");
                break;
            case "Wave":
                var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                request.Headers.Add("Wave-Signature", $"t={time},v1={Hmac(genuine ? "wave-hook" : "guess", time + text)}");
                break;
            case "Mpesa": request.RequestUri = new Uri(charge.CallbackUrl![CallbackBase.Length..].Replace("saf-callback", genuine ? "saf-callback" : "guess"), UriKind.Relative); break;
        }
        return request;
    }
}
