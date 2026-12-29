using System.Net.Http.Json;
using Shouldly;
using TicketUp.SharedKernel;
using TicketUp.Tests.Support;
using TicketUp.Ticketing;
using TicketUp.Ticketing.Contracts;
using TicketUp.Ticketing.Endpoints;
using Xunit;

namespace TicketUp.Tests;

public class TicketingTests(TicketingTests.FastApp app) : IClassFixture<TicketingTests.FastApp>
{
    public class FastApp : TestApp
    {
        public FastApp() => Settings["Ticketing:SweepMilliseconds"] = "100";
    }

    private async Task<(Person Owner, Guid EventId)> EventAsync(string currency = "UGX")
    {
        var owner = await app.NewPersonAsync();
        return (owner, await app.NewEventAsync(owner, await owner.NewOrganizerAsync(), currency: currency, startsInDays: 400));
    }

    [Fact]
    public async Task Fifty_people_after_five_seats_get_exactly_five()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, quantity: 5);
        var crowd = await app.CrowdAsync(50);

        var results = await Task.WhenAll(crowd.Select(p => p.TryHoldAsync(eventId, (type, 1))));

        results.Count(r => (int)r.StatusCode == 201).ShouldBe(5);
        results.Count(r => (int)r.StatusCode == 409).ShouldBe(45);
        var sales = await owner.Client.GetJsonAsync<SalesSummary>($"/api/v1/events/{eventId}/sales");
        sales.Held.ShouldBe(5);
    }

    [Fact]
    public async Task Mixed_types_never_go_over_the_overall_limit()
    {
        var (owner, eventId) = await EventAsync();
        var regular = await owner.AddTypeAsync(eventId, "Regular", quantity: 50);
        var vip = await owner.AddTypeAsync(eventId, "VIP", quantity: 50);
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{eventId}/capacity", new { capacity = 7 })).ShouldBeAsync(204);
        var crowd = await app.CrowdAsync(20);

        await Task.WhenAll(crowd.Select((p, i) => p.TryHoldAsync(eventId, i % 2 == 0 ? [(regular, 1), (vip, 1)] : [(vip, 1)])));

        var sales = await owner.Client.GetJsonAsync<SalesSummary>($"/api/v1/events/{eventId}/sales");
        sales.Held.ShouldBeInRange(6, 7);
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{eventId}/capacity", new { capacity = 3 })).ProblemAsync(400);
    }

    [Fact]
    public async Task One_open_hold_per_person()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId);
        var buyer = await app.NewPersonAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => buyer.TryHoldAsync(eventId, (type, 1))));
        results.Count(r => (int)r.StatusCode == 201).ShouldBe(1);
        (await buyer.StatusAsync(eventId)).OpenOrderId.ShouldNotBeNull();
    }

    [Fact]
    public async Task The_waiting_list_goes_in_order_and_new_buyers_cannot_jump_it()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, quantity: 2);
        var (holder, first, second, late) = (await app.NewPersonAsync(), await app.NewPersonAsync(), await app.NewPersonAsync(), await app.NewPersonAsync());
        await (await first.TryJoinAsync(eventId, type)).ProblemAsync(409); // Still available.

        var hold = await holder.HoldAsync(eventId, (type, 2));
        await (await first.TryJoinAsync(eventId, type, 4)).ShouldBeAsync(204);
        await (await second.TryJoinAsync(eventId, type)).ShouldBeAsync(204);
        await (await second.TryJoinAsync(eventId, type)).ProblemAsync(409);
        (await second.StatusAsync(eventId)).Waiting.Single().Position.ShouldBe(2);

        await (await holder.Client.PostAsync($"/api/v1/orders/{hold}/cancel", null)).ShouldBeAsync(204);

        // First wanted four, but two is all there is.
        var offer = await first.StatusAsync(eventId);
        offer.OfferedFromWaitingList.ShouldBeTrue();
        (await first.OrderAsync(offer.OpenOrderId!.Value)).Lines.Single().Quantity.ShouldBe(2);
        (await app.EmailAsync(first.Email, "your turn")).Body.ShouldContain("2 x Regular");

        // First gives up the offer, so second is next and takes one. The other seat is then free for anyone.
        await (await first.Client.PostAsync($"/api/v1/orders/{offer.OpenOrderId}/cancel", null)).ShouldBeAsync(204);
        (await second.StatusAsync(eventId)).OpenOrderId.ShouldNotBeNull();
        await (await late.TryHoldAsync(eventId, (type, 1))).ShouldBeAsync(201);
    }

    [Fact]
    public async Task A_new_buyer_waits_while_others_are_in_line()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, quantity: 1);
        var (holder, waiting, late) = (await app.NewPersonAsync(), await app.NewPersonAsync(), await app.NewPersonAsync());
        var hold = await holder.HoldAsync(eventId, (type, 1));
        await (await waiting.TryJoinAsync(eventId, type)).ShouldBeAsync(204);

        await Task.WhenAll(holder.Client.PostAsync($"/api/v1/orders/{hold}/cancel", null), late.TryHoldAsync(eventId, (type, 1)));
        (await waiting.StatusAsync(eventId)).OpenOrderId.ShouldNotBeNull();
        (await late.StatusAsync(eventId)).OpenOrderId.ShouldBeNull();
    }

    [Fact]
    public async Task More_seats_go_to_the_line_first()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, quantity: 1);
        var (holder, waiting) = (await app.NewPersonAsync(), await app.NewPersonAsync());
        await holder.HoldAsync(eventId, (type, 1));
        await (await waiting.TryJoinAsync(eventId, type)).ShouldBeAsync(204);
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{eventId}/ticket-types/{type}", new { name = "Regular", price = 20_000, quantity = 2, maxPerOrder = 10 })).ShouldBeAsync(200);
        (await waiting.StatusAsync(eventId)).OpenOrderId.ShouldNotBeNull();
    }

    [Fact]
    public async Task Free_tickets_work_end_to_end()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, "Free entry", price: 0);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.GetFreeAsync(eventId, type, 2);

        (await buyer.OrderAsync(order)).Tickets.Count.ShouldBe(2);
        var tickets = await buyer.Client.GetJsonAsync<List<TicketResponse>>("/api/v1/me/tickets");
        tickets.Select(t => t.Code).Distinct().Count().ShouldBe(2);
        tickets.ShouldAllBe(t => t.Code!.Length == 16);
        await app.EmailAsync(buyer.Email, "Your tickets");

        var stranger = await app.NewPersonAsync();
        await (await stranger.Client.GetAsync($"/api/v1/orders/{order}")).ProblemAsync(404);
        await (await stranger.Client.GetAsync($"/api/v1/tickets/{tickets[0].Id}")).ProblemAsync(404);
    }

    [Fact]
    public async Task A_paid_order_cannot_be_confirmed_for_free()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        await (await buyer.Client.PostAsync($"/api/v1/orders/{order}/confirm", null)).ProblemAsync(409);
    }

    [Fact]
    public async Task Paying_makes_tickets_once_even_if_told_twice()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, price: 10_001);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.OrderAsync(await buyer.HoldAsync(eventId, (type, 3)));
        await app.MoneyArrivesAsync(order);
        await buyer.UntilStatusAsync(order.Id, OrderStatus.Completed);
        await app.MoneyArrivesAsync(order); // A second payment for the same order.
        await (await app.AdminAsync()).UntilRefundAsync(order.Id, Payments.RefundStatus.Done);

        var paid = await buyer.OrderAsync(order.Id);
        paid.Status.ShouldBe(OrderStatus.Completed);
        paid.Tickets.Count.ShouldBe(3);
        paid.Tickets.Sum(t => t.PricePaid).ShouldBe(30_003);
        (await app.QueryAsync<long>($"select count(*) from payments.refunds where order_id = '{order.Id}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Only_the_buyer_can_change_an_order()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId);
        var (buyer, stranger) = (await app.NewPersonAsync(), await app.NewPersonAsync());
        var order = await buyer.HoldAsync(eventId, (type, 1));
        await (await stranger.Client.PostAsync($"/api/v1/orders/{order}/cancel", null)).ProblemAsync(404);
        await (await stranger.Client.PostAsJsonAsync($"/api/v1/orders/{order}/refund", new { reason = "x" })).ProblemAsync(404);
        await (await owner.Client.GetAsync($"/api/v1/orders/{order}")).ShouldBeAsync(200);
    }

    [Fact]
    public async Task The_currency_locks_after_the_first_order()
    {
        var (owner, eventId) = await EventAsync();
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{eventId}", app.EventDetails(currency: "KES", startsInDays: 400))).ShouldBeAsync(204);
        var type = await owner.AddTypeAsync(eventId);
        var buyer = await app.NewPersonAsync();
        (await buyer.OrderAsync(await buyer.HoldAsync(eventId, (type, 1)))).Currency.ShouldBe("KES");
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{eventId}", app.EventDetails(currency: "UGX", startsInDays: 400))).ProblemAsync(409);
    }

    [Fact]
    public async Task Refunding_one_ticket_frees_its_seat()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, quantity: 2);
        var (buyer, waiting) = (await app.NewPersonAsync(), await app.NewPersonAsync());
        var order = await buyer.OrderAsync(await buyer.HoldAsync(eventId, (type, 2)));
        await app.MoneyArrivesAsync(order);
        await buyer.UntilStatusAsync(order.Id, OrderStatus.Completed);
        await (await waiting.TryJoinAsync(eventId, type)).ShouldBeAsync(204);

        var ticket = (await buyer.OrderAsync(order.Id)).Tickets[0].Id;
        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order.Id}/refund", new { ticketIds = new[] { ticket }, reason = "Asked nicely" })).ShouldBeAsync(204);
        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order.Id}/refund", new { ticketIds = new[] { ticket }, reason = "Again" })).ProblemAsync(409);

        (await buyer.OrderAsync(order.Id)).Status.ShouldBe(OrderStatus.PartlyRefunded);
        (await waiting.StatusAsync(eventId)).OpenOrderId.ShouldNotBeNull();
        (await buyer.Client.GetJsonAsync<TicketResponse>($"/api/v1/tickets/{ticket}")).Code.ShouldBeNull();
    }

    [Fact]
    public async Task Cancelling_an_event_stops_sales_and_marks_every_ticket()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, quantity: 3);
        var people = await app.CrowdAsync(3);
        var paid = await people[0].OrderAsync(await people[0].HoldAsync(eventId, (type, 1)));
        await app.MoneyArrivesAsync(paid);
        await people[0].UntilStatusAsync(paid.Id, OrderStatus.Completed);
        var held = await people[1].OrderAsync(await people[1].HoldAsync(eventId, (type, 2)));
        await (await people[2].TryJoinAsync(eventId, type)).ShouldBeAsync(204);

        await (await owner.Client.PostAsync($"/api/v1/events/{eventId}/cancel", null)).ShouldBeAsync(204);
        await people[0].UntilStatusAsync(paid.Id, OrderStatus.Refunded);
        await people[1].UntilStatusAsync(held.Id, OrderStatus.Cancelled);
        (await people[2].StatusAsync(eventId)).Waiting.ShouldBeEmpty();
        await (await (await app.NewPersonAsync()).TryHoldAsync(eventId, (type, 1))).ProblemAsync(409);
        await app.EmailAsync(people[0].Email, "was cancelled");
        await app.EmailAsync(people[2].Email, "was cancelled");

        // Money that arrives after the cancellation goes straight back.
        await app.MoneyArrivesAsync(held);
        await people[1].UntilStatusAsync(held.Id, OrderStatus.Refunded);
    }

    [Fact]
    public async Task Moving_an_event_tells_ticket_holders()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, price: 0);
        var buyer = await app.NewPersonAsync();
        await buyer.GetFreeAsync(eventId, type);
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{eventId}", app.EventDetails(startsInDays: 410))).ShouldBeAsync(204);
        await app.EmailAsync(buyer.Email, "New details");
    }

    [Fact]
    public async Task Orders_and_attendees_can_be_exported_by_the_right_people()
    {
        var (owner, eventId) = await EventAsync();
        var type = await owner.AddTypeAsync(eventId, price: 0);
        var buyer = await app.NewPersonAsync("=HYPERLINK(1)");
        await buyer.GetFreeAsync(eventId, type);

        foreach (var list in new[] { "orders", "attendees" })
        {
            var csv = await owner.Client.GetStringAsync($"/api/v1/events/{eventId}/{list}/export?format=csv");
            csv.ShouldContain("HYPERLINK");
            csv.ShouldNotContain("\n=HYPERLINK");
            csv.ShouldNotContain(",=HYPERLINK");
            await (await owner.Client.GetAsync($"/api/v1/events/{eventId}/{list}/export?format=xlsx")).ShouldBeAsync(200);
            await (await owner.Client.GetAsync($"/api/v1/events/{eventId}/{list}/export?format=pdf")).ShouldBeAsync(200);
            await (await buyer.Client.GetAsync($"/api/v1/events/{eventId}/{list}/export")).ProblemAsync(404);
        }
        (await owner.Client.GetJsonAsync<PagedList<AttendeeItem>>($"/api/v1/events/{eventId}/attendees")).Items.Single().CodeEnding.Length.ShouldBe(4);
    }
}

/// <summary>These move the clock, so they get their own app.</summary>
public class HoldTimeTests(TicketingTests.FastApp app) : IClassFixture<TicketingTests.FastApp>
{
    [Fact]
    public async Task Holds_end_after_30_minutes_and_late_money_is_handled()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        var type = await owner.AddTypeAsync(eventId, quantity: 1);
        var (slow, quick) = (await app.NewPersonAsync(), await app.NewPersonAsync());

        // The hold ends, nobody else wanted the seat, and the money comes late. They still get it.
        var lucky = await slow.OrderAsync(await slow.HoldAsync(eventId, (type, 1)));
        app.Clock.Advance(TimeSpan.FromMinutes(31));
        await slow.UntilStatusAsync(lucky.Id, OrderStatus.Expired);
        await app.MoneyArrivesAsync(lucky);
        await slow.UntilStatusAsync(lucky.Id, OrderStatus.Completed);

        // This time someone else took the seat, so the money goes back.
        var other = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        var otherType = await owner.AddTypeAsync(other, quantity: 1);
        var unlucky = await slow.OrderAsync(await slow.HoldAsync(other, (otherType, 1)));
        await (await quick.TryJoinAsync(other, otherType)).ShouldBeAsync(204);
        app.Clock.Advance(TimeSpan.FromMinutes(31));
        await slow.UntilStatusAsync(unlucky.Id, OrderStatus.Expired);
        await Wait.UntilAsync(async () => (await quick.StatusAsync(other)).OpenOrderId is not null, "the next person to get the seat");
        await app.MoneyArrivesAsync(unlucky);
        await slow.UntilStatusAsync(unlucky.Id, OrderStatus.Refunded);
        (await app.QueryAsync<long>($"select count(*) from ticketing.tickets where order_id = '{unlucky.Id}'")).ShouldBe(0);
    }
}
