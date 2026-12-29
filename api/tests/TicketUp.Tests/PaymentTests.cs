using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Shouldly;
using TicketUp.Organizers.Contracts;
using TicketUp.Payments;
using TicketUp.Payments.Endpoints;
using TicketUp.Tests.Support;
using TicketUp.Ticketing;
using TicketUp.Ticketing.Contracts;
using Xunit;

namespace TicketUp.Tests;

public class PaymentTests(TestApp app) : IClassFixture<TestApp>
{
    private async Task<(Person Owner, Guid Organizer, Guid EventId, Guid Type)> SetUpAsync(long price = 20_000, int quantity = 100)
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var eventId = await app.NewEventAsync(owner, organizer);
        return (owner, organizer, eventId, await owner.AddTypeAsync(eventId, price: price, quantity: quantity));
    }

    private Task<OrderPaymentResponse> PaymentAsync(Person buyer, Guid order) => buyer.Client.GetJsonAsync<OrderPaymentResponse>($"/api/v1/orders/{order}/payment");

    [Fact]
    public async Task Paying_gives_tickets_and_the_ledger_adds_up()
    {
        var (owner, organizer, eventId, type) = await SetUpAsync();
        var buyer = await app.NewPersonAsync();
        var order = await app.BuyAsync(buyer, eventId, type, 2);
        order.Tickets.Count.ShouldBe(2);

        await owner.UntilBalanceAsync(organizer, 39_600);
        var balance = (await owner.BalanceAsync(organizer))!;
        balance.Sales.ShouldBe(40_000);
        balance.Fees.ShouldBe(400);
        balance.Payable.ShouldBe(0); // The event hasn't happened yet.
    }

    [Fact]
    public async Task A_lost_callback_is_picked_up_by_the_worker()
    {
        var (_, _, eventId, type) = await SetUpAsync();
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        var payment = await buyer.StartPayingAsync(order);
        await app.FinishAsync(payment, MockOutcome.Approve, sendCallback: false);
        // The worker waits ten seconds before its first look. Bring that forward instead of waiting.
        await app.QueryAsync<Guid>($"update payments.payments set next_check_at_utc = now() - interval '1 minute' where id = '{payment.Id}' returning id");
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
    }

    [Fact]
    public async Task A_callback_alone_gives_nothing_and_repeats_do_no_harm()
    {
        var (_, _, eventId, type) = await SetUpAsync();
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        var payment = await buyer.StartPayingAsync(order);
        var callback = new { reference = await app.ReferenceAsync(payment), status = "Succeeded" };

        // It claims success, but the provider says it's still waiting.
        await (await app.CreateClient().PostAsJsonAsync("/webhooks/mock", callback)).ShouldBeAsync(200);
        (await PaymentAsync(buyer, order)).Payment!.Status.ShouldBe(PaymentStatus.Pending);
        await (await app.CreateClient().PostAsJsonAsync("/webhooks/mock", new { nothing = 1 })).ShouldBeAsync(401);
        await (await app.CreateClient().PostAsJsonAsync("/webhooks/nobody", callback)).ShouldBeAsync(404);

        await app.FinishAsync(payment, MockOutcome.Approve, sendCallback: false);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => app.CreateClient().PostAsJsonAsync("/webhooks/mock", callback)));
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
        (await buyer.OrderAsync(order)).Tickets.Count.ShouldBe(1);
        (await app.QueryAsync<long>($"select count(*) from payments.refunds where order_id = '{order}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Wrong_amounts_give_no_ticket()
    {
        var (_, _, eventId, type) = await SetUpAsync();
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        var payment = await buyer.StartPayingAsync(order);
        await app.QueryAsync<long>($"update payments.mock_charges set amount = 5 where reference = '{await app.ReferenceAsync(payment)}' returning amount");
        await app.FinishAsync(payment, MockOutcome.Approve);
        (await PaymentAsync(buyer, order)).Payment!.Status.ShouldBe(PaymentStatus.NeedsReview);
        (await buyer.OrderAsync(order)).Status.ShouldBe(OrderStatus.Held);
    }

    [Fact]
    public async Task Declined_then_paid_another_way()
    {
        var (_, _, eventId, type) = await SetUpAsync();
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        var first = await buyer.StartPayingAsync(order);
        await (await buyer.TryPayAsync(order)).ProblemAsync(409); // One at a time.
        await app.FinishAsync(first, MockOutcome.Decline);
        (await PaymentAsync(buyer, order)).Payment!.Problem.ShouldBe("The payment was declined.");

        await (await buyer.TryPayAsync(order, "mock-phone", "0700123456")).ProblemAsync(400);
        var second = await (await buyer.TryPayAsync(order, "mock-phone", "+256 700 123456")).ReadAsync<PaymentResponse>();
        await app.FinishAsync(second, MockOutcome.Approve);
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
    }

    [Fact]
    public async Task If_two_payments_go_through_the_extra_one_is_refunded()
    {
        var (owner, organizer, eventId, type) = await SetUpAsync();
        var (buyer, admin) = (await app.NewPersonAsync(), await app.AdminAsync());
        var order = await buyer.HoldAsync(eventId, (type, 1));
        var first = await buyer.StartPayingAsync(order);
        await (await buyer.Client.PostAsync($"/api/v1/payments/{first.Id}/abandon", null)).ShouldBeAsync(204);
        var second = await buyer.StartPayingAsync(order);
        await app.FinishAsync(second, MockOutcome.Approve);
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
        await app.FinishAsync(first, MockOutcome.Approve);

        (await admin.UntilRefundAsync(order, RefundStatus.Done)).Amount.ShouldBe(20_000);
        (await buyer.OrderAsync(order)).Status.ShouldBe(OrderStatus.Completed);
        await owner.UntilBalanceAsync(organizer, 19_800);
    }

    [Fact]
    public async Task Strangers_cannot_see_or_pay_an_order()
    {
        var (_, _, eventId, type) = await SetUpAsync();
        var (buyer, stranger) = (await app.NewPersonAsync(), await app.NewPersonAsync());
        var order = await buyer.HoldAsync(eventId, (type, 1));
        await (await stranger.TryPayAsync(order)).ProblemAsync(404);
        await (await stranger.Client.GetAsync($"/api/v1/orders/{order}/payment")).ProblemAsync(404);
        var payment = await buyer.StartPayingAsync(order);
        await (await stranger.Client.PostAsync($"/api/v1/payments/{payment.Id}/abandon", null)).ProblemAsync(404);
    }

    [Fact]
    public async Task Part_refunds_return_the_fee_exactly()
    {
        var (owner, organizer, eventId, type) = await SetUpAsync(price: 3_333);
        var buyer = await app.NewPersonAsync();
        var order = await app.BuyAsync(buyer, eventId, type, 3);
        await owner.UntilBalanceAsync(organizer, 9_999 - 100);

        foreach (var ticket in order.Tickets)
            await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order.Id}/refund", new { ticketIds = new[] { ticket.Id }, reason = "Sick" })).ShouldBeAsync(204);

        await buyer.UntilStatusAsync(order.Id, OrderStatus.Refunded);
        await owner.UntilBalanceAsync(organizer, 0);
        (await owner.BalanceAsync(organizer))!.Fees.ShouldBe(0);
        await app.EmailAsync(buyer.Email, "Your refund");
    }

    [Fact]
    public async Task A_refund_that_fails_waits_for_an_admin()
    {
        var (owner, _, eventId, type) = await SetUpAsync();
        var (buyer, admin) = (await app.NewPersonAsync(), await app.AdminAsync());
        var order = await app.BuyAsync(buyer, eventId, type, outcome: MockOutcome.ApproveButRefundFails);
        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order.Id}/refund", new { reason = "Sick" })).ShouldBeAsync(204);

        var refund = await admin.UntilRefundAsync(order.Id, RefundStatus.NeedsAttention);
        (await buyer.OrderAsync(order.Id)).Tickets.Single().Status.ShouldBe(TicketStatus.Refunding);
        await (await owner.Client.PostAsJsonAsync($"/api/v1/admin/refunds/{refund.Id}/paid-by-hand", new { reference = "MM-1" })).ProblemAsync(403);
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => admin.Client.PostAsJsonAsync($"/api/v1/admin/refunds/{refund.Id}/paid-by-hand", new { reference = $"MM-{i}" })));
        both.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        await buyer.UntilStatusAsync(order.Id, OrderStatus.Refunded);
    }

    [Fact]
    public async Task Cancelling_refunds_everyone()
    {
        var (owner, organizer, eventId, type) = await SetUpAsync();
        var buyers = await app.CrowdAsync(5);
        var orders = await Task.WhenAll(buyers.Select(b => app.BuyAsync(b, eventId, type)));
        await (await owner.Client.PostAsync($"/api/v1/events/{eventId}/cancel", null)).ShouldBeAsync(204);
        await Task.WhenAll(buyers.Zip(orders, (b, o) => b.UntilStatusAsync(o.Id, OrderStatus.Refunded)));
        await owner.UntilBalanceAsync(organizer, 0);
    }

    [Fact]
    public async Task Payout_details_are_hidden_from_finance_and_owners_get_a_warning()
    {
        var (owner, organizer, _, _) = await SetUpAsync();
        var finance = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.Finance);
        var details = new { method = "MobileMoney", institution = "MTN", accountName = "Kampala Nights", accountNumber = "256700123456" };
        await (await finance.Client.PutAsJsonAsync($"/api/v1/organizers/{organizer}/payout-details", details)).ProblemAsync(403);
        await (await owner.Client.PutAsJsonAsync($"/api/v1/organizers/{organizer}/payout-details", details)).ShouldBeAsync(204);

        (await owner.Client.GetJsonAsync<PayoutDetailsResponse>($"/api/v1/organizers/{organizer}/payout-details")).AccountNumber.ShouldBe("256700123456");
        (await finance.Client.GetJsonAsync<PayoutDetailsResponse>($"/api/v1/organizers/{organizer}/payout-details")).AccountNumber.ShouldNotContain("25670012");
        await app.EmailAsync(owner.Email, "Payout details changed");
        (await app.QueryAsync<long>("select count(*) from audit.audit_trails where new_values::text like '%256700123456%'")).ShouldBe(0);
    }
}

/// <summary>These move the clock, so they get their own app.</summary>
public class PayoutTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task Payouts_open_after_the_event_and_cannot_overdraw()
    {
        var (owner, admin) = (await app.NewPersonAsync(), await app.AdminAsync());
        var organizer = await owner.NewOrganizerAsync();
        var eventId = await app.NewEventAsync(owner, organizer);
        var type = await owner.AddTypeAsync(eventId, price: 100_000);
        var order = await app.BuyAsync(await app.NewPersonAsync(), eventId, type);
        await owner.UntilBalanceAsync(organizer, 99_000);

        Task<HttpResponseMessage> PayAsync(Person by, long amount) => by.Client.PostAsJsonAsync($"/api/v1/admin/organizers/{organizer}/payouts", new { currency = "UGX", amount, reference = "BANK-1" });
        await (await PayAsync(admin, 1_000)).ProblemAsync(409);
        app.Clock.Advance(TimeSpan.FromDays(31));
        await (await PayAsync(owner, 1_000)).ProblemAsync(403);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PayAsync(admin, 60_000)));
        results.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        (await owner.BalanceAsync(organizer))!.Payable.ShouldBe(39_000);
        await app.EmailAsync(owner.Email, "on its way");

        // A refund after the payout leaves them owing us.
        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order.Id}/refund", new { reason = "Complaint" })).ShouldBeAsync(204);
        await owner.UntilBalanceAsync(organizer, -60_000);
        await (await PayAsync(admin, 1)).ProblemAsync(409);
        foreach (var format in new[] { "csv", "xlsx", "pdf" })
            await (await owner.Client.GetAsync($"/api/v1/organizers/{organizer}/ledger/export?format={format}")).ShouldBeAsync(200);
    }

    [Fact]
    public async Task Money_that_comes_after_the_hold_still_works_if_seats_are_free()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync(), startsInDays: 60);
        var type = await owner.AddTypeAsync(eventId);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        await app.FinishAsync(await buyer.StartPayingAsync(order), MockOutcome.ApproveLate);
        (await buyer.OrderAsync(order)).Status.ShouldBe(OrderStatus.Held);
        app.Clock.Advance(TimeSpan.FromMinutes(70));
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
    }
}

public class RestartTests(RestartTests.StuckApp app) : IClassFixture<RestartTests.StuckApp>
{
    /// <summary>Its outbox never runs, as if the app stopped right after the payment was saved.</summary>
    public class StuckApp : TestApp
    {
        public StuckApp() => Settings["Outbox:PollMilliseconds"] = "3600000";
    }

    [Fact]
    public async Task Tickets_arrive_after_a_restart()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        var type = await owner.AddTypeAsync(eventId);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        await app.FinishAsync(await buyer.StartPayingAsync(order), MockOutcome.Approve);
        (await buyer.Client.GetJsonAsync<OrderPaymentResponse>($"/api/v1/orders/{order}/payment")).Payment!.Status.ShouldBe(PaymentStatus.Succeeded);
        (await buyer.OrderAsync(order)).Status.ShouldBe(OrderStatus.Held);

        await using var restarted = app.WithWebHostBuilder(b => b.UseSetting("Outbox:PollMilliseconds", "50"));
        restarted.CreateClient();
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
    }

    [Fact]
    public void The_app_will_not_start_in_production_with_mock_payments()
    {
        using var production = app.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        Should.Throw<InvalidOperationException>(() => production.CreateClient()).Message.ShouldContain("Mock");
    }
}
