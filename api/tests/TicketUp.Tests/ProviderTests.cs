using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using TicketUp.Payments;
using TicketUp.Payments.Endpoints;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.Tests.Support;
using TicketUp.Ticketing;
using TicketUp.Ticketing.Contracts;
using Xunit;

namespace TicketUp.Tests;

/// <summary>Every real provider, against stand-in servers.</summary>
public class ProviderTests(ProviderTests.App app) : IClassFixture<ProviderTests.App>
{
    public sealed class App : TestApp
    {
        public FakeProviders Fake { get; } = new();

        public App()
        {
            foreach (var (key, value) in FakeProviders.Settings) Settings[key] = value;
            Settings["Web:BaseUrl"] = "https://tickets.test";
        }

        protected override void ConfigureTestServices(IServiceCollection services)
            => services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => Fake).SetHandlerLifetime(Timeout.InfiniteTimeSpan));
    }

    private static readonly Dictionary<string, (string Currency, string? Phone)> Providers = new()
    {
        ["Paystack"] = ("KES", null), ["Flutterwave"] = ("UGX", null), ["Wave"] = ("XOF", null), ["Stripe"] = ("UGX", null),
        ["Mtn"] = ("UGX", "+256770123456"), ["Airtel"] = ("UGX", "+256750123456"), ["Mpesa"] = ("KES", "+254700123456")
    };

    public static TheoryData<string> All => [.. Providers.Keys];

    private sealed record Sale(string Provider, Person Owner, Person Buyer, Guid Order, HttpResponseMessage Answer);

    private async Task<Sale> StartAsync(string provider, long price = 20_000, int quantity = 1, string? phone = null, string? currency = null)
    {
        var admin = await app.AdminAsync();
        await (await admin.Client.PutAsJsonAsync($"/api/v1/admin/features/Payments.{provider}", new { state = "On" })).ShouldBeAsync(200);
        var (normalCurrency, normalPhone) = Providers[provider];
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync(), currency: currency ?? normalCurrency);
        var type = await owner.AddTypeAsync(eventId, price: price);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, quantity));
        return new(provider, owner, buyer, order, await buyer.TryPayAsync(order, provider.ToLowerInvariant(), phone ?? normalPhone));
    }

    private async Task<FakeCharge> ChargeAsync(Sale sale)
    {
        if (sale.Provider is "Mpesa" or "Stripe" && await app.QueryAsync<object>($"select provider_reference from payments.payments where order_id = '{sale.Order}'") is DBNull)
        {
            var id = await app.QueryAsync<Guid>($"select id from payments.payments where order_id = '{sale.Order}'");
            return app.Fake.Charges.Single(c => c.CallbackUrl?.Contains(id.ToString()) == true || c.OurId == id.ToString());
        }
        var reference = await app.QueryAsync<string>($"select provider_reference from payments.payments where order_id = '{sale.Order}'");
        return app.Fake.Charges.Single(c => c.Reference == reference);
    }

    private async Task CallBackAsync(FakeCharge charge) => await (await app.CreateClient().SendAsync(FakeProviders.Callback(charge))).ShouldBeAsync(200);

    private async Task<Sale> PaidAsync(string provider, int quantity = 1)
    {
        var sale = await StartAsync(provider, quantity: quantity);
        await sale.Answer.ShouldBeAsync(200);
        var charge = await ChargeAsync(sale);
        charge.State = "paid";
        await CallBackAsync(charge);
        await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Completed);
        return sale;
    }

    private Task<PaymentStatus> StatusAsync(Sale sale) => app.QueryAsync<string>($"select status from payments.payments where order_id = '{sale.Order}'").ContinueWith(t => Enum.Parse<PaymentStatus>(t.Result));
    private Task CheckNowAsync(Sale sale) => app.QueryAsync<Guid>($"update payments.payments set next_check_at_utc = now() - interval '1 minute' where order_id = '{sale.Order}' returning id");
    private Task RefundAsync(Sale sale, params Guid[]? tickets)
        => sale.Owner.Client.PostAsJsonAsync($"/api/v1/orders/{sale.Order}/refund", new { ticketIds = tickets is { Length: > 0 } ? tickets : null, reason = "Sick" }).ContinueWith(t => t.Result.ShouldBeAsync(204)).Unwrap();
    private Task TryRefundNowAsync(Sale sale) => app.QueryAsync<Guid>($"update payments.refunds set next_attempt_at_utc = now() - interval '1 minute' where order_id = '{sale.Order}' returning id");
    private Task<string> RefundStatusAsync(Sale sale) => app.QueryAsync<string>($"select coalesce(max(status), 'Pending') from payments.refunds where order_id = '{sale.Order}'");
    private List<FakeRefund> RefundsFor(FakeCharge charge) => [.. app.Fake.Refunds.Where(r => r.Charge == charge)];

    [Theory, MemberData(nameof(All))]
    public async Task Paying_gives_tickets(string provider)
    {
        var sale = await StartAsync(provider);
        var payment = await sale.Answer.ReadAsync<PaymentResponse>();
        var charge = await ChargeAsync(sale);
        // KES 200.00 is 20000 cents for Paystack and 200 for M-Pesa. UGX and XOF have no cents, but Stripe wants UGX times 100.
        charge.Amount.ShouldBe(provider switch { "Mpesa" => 200, "Stripe" => 2_000_000, _ => 20_000 });
        if (charge.Phone is null) payment.RedirectUrl.ShouldNotBeNull().ShouldStartWith("https://"); else payment.RedirectUrl.ShouldBeNull();

        await CallBackAsync(charge); // Says it's paid, but it isn't yet.
        (await StatusAsync(sale)).ShouldBe(PaymentStatus.Pending);

        charge.State = "paid";
        await CallBackAsync(charge);
        await CallBackAsync(charge);
        await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Completed);
        (await sale.Buyer.OrderAsync(sale.Order)).Tickets.Count.ShouldBe(1);
    }

    [Theory, MemberData(nameof(All))]
    public async Task A_lost_callback_or_a_lost_first_answer_loses_no_money(string provider)
    {
        app.Fake.LoseNextAnswerTo = provider switch { "Paystack" => "/initialize", "Flutterwave" => "/payments", "Wave" or "Stripe" => "/sessions", "Mtn" => "/requesttopay", "Airtel" => "/merchant/", _ => "/stkpush/" };
        var sale = await StartAsync(provider);
        await sale.Answer.ShouldBeAsync(200);
        (await StatusAsync(sale)).ShouldBe(PaymentStatus.Pending);

        var charge = await ChargeAsync(sale);
        charge.State = "paid";
        // Safaricom and Stripe pick their own reference. If we never heard it, only the callback can tell us.
        if (provider is "Mpesa" or "Stripe") await CallBackAsync(charge); else await CheckNowAsync(sale);
        await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Completed);
    }

    [Theory]
    [InlineData("Wave", "expired", "ran out of time")]
    [InlineData("Stripe", "expired", "ran out of time")]
    [InlineData("Mtn", "failed", "isn't enough money")]
    [InlineData("Airtel", "failed", "isn't enough money")]
    [InlineData("Airtel", "expired", "Nobody approved")]
    [InlineData("Mpesa", "failed", "cancelled on the phone")]
    public async Task A_declined_payment_says_why(string provider, string state, string reason)
    {
        var sale = await StartAsync(provider);
        (await ChargeAsync(sale)).State = state;
        await CheckNowAsync(sale);
        await Wait.UntilAsync(async () => await StatusAsync(sale) == PaymentStatus.Failed, "the payment to fail");
        (await app.QueryAsync<string>($"select problem from payments.payments where order_id = '{sale.Order}'")).ShouldContain(reason);
    }

    [Theory, InlineData("Paystack"), InlineData("Flutterwave")]
    public async Task Buyers_can_try_again_on_the_payment_page(string provider)
    {
        var sale = await StartAsync(provider);
        var charge = await ChargeAsync(sale);
        charge.State = "failed";
        await CallBackAsync(charge);
        (await StatusAsync(sale)).ShouldBe(PaymentStatus.Pending);
        charge.State = "paid";
        await CallBackAsync(charge);
        await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Completed);
    }

    [Theory, InlineData("Paystack"), InlineData("Flutterwave"), InlineData("Wave"), InlineData("Stripe"), InlineData("Mtn")]
    public async Task A_wrong_amount_gives_no_tickets(string provider)
    {
        var sale = await StartAsync(provider);
        var charge = await ChargeAsync(sale);
        charge.Amount = 1;
        charge.State = "paid";
        await CallBackAsync(charge);
        (await StatusAsync(sale)).ShouldBe(PaymentStatus.NeedsReview);
        (await sale.Buyer.OrderAsync(sale.Order)).Tickets.ShouldBeEmpty();
    }

    [Theory, InlineData("Paystack"), InlineData("Flutterwave"), InlineData("Wave"), InlineData("Stripe"), InlineData("Mpesa")]
    public async Task Faked_callbacks_are_turned_away(string provider)
    {
        var charge = await ChargeAsync(await StartAsync(provider));
        await (await app.CreateClient().SendAsync(FakeProviders.Callback(charge, genuine: false))).ShouldBeAsync(401);
    }

    [Theory, InlineData("Wave"), InlineData("Stripe")]
    public async Task An_old_callback_cannot_be_replayed(string provider)
    {
        var charge = await ChargeAsync(await StartAsync(provider));
        var request = FakeProviders.Callback(charge);
        var client = app.CreateClient();
        app.Clock.Advance(TimeSpan.FromMinutes(6));
        try { await (await client.SendAsync(request)).ShouldBeAsync(401); }
        finally { app.Clock.Advance(TimeSpan.FromMinutes(-6)); }
    }

    [Theory, MemberData(nameof(All))]
    public async Task A_whole_refund_goes_through_once_even_if_the_answer_gets_lost(string provider)
    {
        var sale = await PaidAsync(provider);
        var charge = await ChargeAsync(sale);
        var admin = await app.AdminAsync();
        app.Fake.LoseNextAnswerTo = provider == "Mpesa" ? "/reversal/" : "/refund";
        await RefundAsync(sale);
        await Wait.UntilAsync(() => Task.FromResult(RefundsFor(charge).Count == 1), "the provider to get the refund");

        if (provider == "Airtel")
        {
            // We can't ask Airtel if it went through, so a person has to look.
            (await admin.UntilRefundAsync(sale.Order, RefundStatus.NeedsAttention)).Problem!.ShouldContain("paid twice");
        }
        else if (provider == "Mpesa")
        {
            await SendReversalResultAsync(RefundsFor(charge).Single(), "R000001", genuine: true);
            await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Refunded);
        }
        else
        {
            await Wait.UntilAsync(async () => await app.QueryAsync<int>($"select coalesce(max(attempts), 0) from payments.refunds where order_id = '{sale.Order}'") == 1, "the lost answer to be noticed");
            await TryRefundNowAsync(sale);
            // MTN and Flutterwave first say "we have it". We ask again later.
            await Wait.UntilAsync(async () => await RefundStatusAsync(sale) != "Pending", "the second try");
            await TryRefundNowAsync(sale);
            await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Refunded);
        }
        RefundsFor(charge).Count.ShouldBe(1);
    }

    [Theory, MemberData(nameof(All))]
    public async Task Part_refunds_go_through_or_wait_for_a_person(string provider)
    {
        var sale = await PaidAsync(provider, quantity: 2);
        var charge = await ChargeAsync(sale);
        await RefundAsync(sale, (await sale.Buyer.OrderAsync(sale.Order)).Tickets[0].Id);
        var admin = await app.AdminAsync();
        if (provider is "Wave" or "Airtel" or "Mpesa")
        {
            (await admin.UntilRefundAsync(sale.Order, RefundStatus.NeedsAttention)).Problem!.ShouldContain("by hand");
            RefundsFor(charge).ShouldBeEmpty();
            return;
        }
        await Wait.UntilAsync(async () => await RefundStatusAsync(sale) != "Pending", "the refund to be sent");
        await TryRefundNowAsync(sale);
        await admin.UntilRefundAsync(sale.Order, RefundStatus.Done);
        RefundsFor(charge).Single().Amount.ShouldBe(provider == "Stripe" ? 2_000_000 : 20_000);
    }

    [Theory, InlineData("USD"), InlineData("XOF")]
    public async Task Stripe_takes_other_currencies_as_they_are(string currency)
    {
        var sale = await StartAsync("Stripe", currency: currency);
        (await ChargeAsync(sale)).Amount.ShouldBe(20_000);
    }

    [Fact]
    public async Task Mtn_tries_again_with_a_new_id_after_a_clear_failure()
    {
        var sale = await PaidAsync("Mtn");
        var charge = await ChargeAsync(sale);
        app.Fake.NewRefundsAre = "failed";
        try
        {
            await RefundAsync(sale);
            await Wait.UntilAsync(async () => await RefundStatusAsync(sale) == "Sent", "the refund to be sent");
            await TryRefundNowAsync(sale);
            await Wait.UntilAsync(async () => await app.QueryAsync<int>($"select coalesce(max(attempts), 0) from payments.refunds where order_id = '{sale.Order}'") == 1, "the failure to be noticed");
        }
        finally { app.Fake.NewRefundsAre = "paid"; }
        await TryRefundNowAsync(sale);
        await Wait.UntilAsync(async () => await RefundStatusAsync(sale) == "Sent", "the second try");
        await TryRefundNowAsync(sale);
        await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Refunded);
        RefundsFor(charge).Select(r => r.Id).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task Mpesa_refund_results_need_the_secret_key()
    {
        var sale = await PaidAsync("Mpesa");
        var charge = await ChargeAsync(sale);
        await RefundAsync(sale);
        await (await app.AdminAsync()).UntilRefundAsync(sale.Order, RefundStatus.Sent);
        var refund = RefundsFor(charge).Single();
        await SendReversalResultAsync(refund, "0", genuine: false);
        (await sale.Buyer.OrderAsync(sale.Order)).Tickets.Single().Status.ShouldBe(TicketStatus.Refunding);
        await SendReversalResultAsync(refund, "0", genuine: true);
        await sale.Buyer.UntilStatusAsync(sale.Order, OrderStatus.Refunded);
    }

    private async Task SendReversalResultAsync(FakeRefund refund, string code, bool genuine)
    {
        var url = refund.CallbackUrl![FakeProviders.CallbackBase.Length..];
        if (!genuine) url = url.Replace("saf-callback", "guess");
        await (await app.CreateClient().PostAsJsonAsync(url, new { Result = new { ResultCode = code, ResultDesc = "", TransactionID = "NEW1" } }, System.Text.Json.JsonSerializerOptions.Default)).ShouldBeAsync(genuine ? 200 : 401);
    }

    [Fact]
    public async Task Airtel_says_no_politely()
    {
        var noMoney = await (await StartAsync("Airtel", phone: "+256750123000")).Answer.ReadAsync<PaymentResponse>();
        (noMoney.Status, noMoney.Problem).ShouldBe((PaymentStatus.Failed, "There isn't enough money on that number."));
        var wrongNumber = await (await StartAsync("Airtel", phone: "+254700123456")).Answer.ReadAsync<PaymentResponse>();
        wrongNumber.Problem.ShouldNotBeNull().ShouldContain("+256");
    }

    [Fact]
    public async Task Mpesa_is_hidden_when_the_total_has_cents()
        => await (await StartAsync("Mpesa", price: 19_950)).Answer.ProblemAsync(400);

    [Fact]
    public async Task Texts_go_out_through_africas_talking_and_a_refused_one_is_tried_again()
    {
        var admin = await app.AdminAsync();
        await (await admin.Client.PutAsJsonAsync($"/api/v1/admin/features/{Features.Sms}", new { state = "On" })).ShouldBeAsync(200);
        var sale = await StartAsync("Flutterwave");
        await (await sale.Buyer.Client.PutAsJsonAsync("/api/v1/me", new { fullName = "Text Fan", phone = "+256700999888", smsEnabled = true })).ShouldBeAsync(204);
        app.Fake.TextStatus = 403;
        var charge = await ChargeAsync(sale);
        charge.State = "paid";
        await CallBackAsync(charge);
        const string mine = "from notifications.messages where \"to\" = '+256700999888'";
        await Wait.UntilAsync(async () => await app.QueryAsync<long>($"select count(*) {mine} and error like '%InvalidPhoneNumber%' and status = 'Pending'") == 1, "the refused text");
        app.Fake.TextStatus = 101;
        await app.QueryAsync<Guid>("update notifications.messages set next_attempt_at_utc = now() - interval '1 minute' where channel = 'Sms' returning id");
        await Wait.UntilAsync(async () => await app.QueryAsync<long>($"select count(*) {mine} and status = 'Sent'") == 1, "the text to be sent");
        var text = app.Fake.Texts.First(t => t["to"] == "+256700999888");
        (text["username"], text["from"], text["bulkSMSMode"]).ShouldBe(("sandbox", "TicketUp", "1"));
    }
}

public class ProviderSetupTests(TestApp app) : IClassFixture<TestApp>
{
    private string StartupProblem(string environment, params (string Key, string Value)[] settings)
    {
        using var other = app.WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            foreach (var (key, value) in settings) b.UseSetting(key, value);
        });
        return Should.Throw<InvalidOperationException>(() => other.CreateClient()).Message;
    }

    [Fact]
    public void A_missing_key_stops_the_app_with_a_clear_message()
        => StartupProblem("Testing", ("Payments:Providers:1", "Wave")).ShouldContain("Payments:Wave:ApiKey");

    [Fact]
    public void Test_keys_are_not_allowed_in_production()
        => StartupProblem("Production", ("Payments:Providers:0", "Paystack"), ("Payments:Paystack:SecretKey", "sk_test_1")).ShouldContain("test keys");

    [Fact]
    public async Task Mock_is_the_only_choice_until_you_set_up_more()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (await owner.AddTypeAsync(eventId), 1));
        (await buyer.Client.GetStringAsync($"/api/v1/orders/{order}/payment")).ShouldNotContain("Flutterwave");
        await (await buyer.TryPayAsync(order, "flutterwave")).ProblemAsync(400);
        await (await buyer.TryPayAsync(order)).ShouldBeAsync(200);
    }
}

public class MoneyUnitTests
{
    [Theory]
    [InlineData(5000, "UGX", "5000")]
    [InlineData(4950, "KES", "49.5")]
    [InlineData(1, "USD", "0.01")]
    public void Amounts_survive_the_trip_to_whole_units_and_back(long amount, string currency, string text)
    {
        Money.ToMajorText(amount, currency).ShouldBe(text);
        Money.FromMajor(decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture), currency).ShouldBe(amount);
    }

    [Fact]
    public void An_amount_finer_than_our_smallest_unit_never_matches() => Money.FromMajor(5000.5m, "UGX").ShouldBe(-1);
}
