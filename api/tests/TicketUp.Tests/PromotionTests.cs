using System.Net.Http.Json;
using Shouldly;
using TicketUp.Promotions;
using TicketUp.Promotions.Contracts;
using TicketUp.Promotions.Endpoints;
using TicketUp.Tests.Support;
using TicketUp.Ticketing.Endpoints;
using Xunit;

namespace TicketUp.Tests;

public class DiscountTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private static PromoCode Code(DiscountKind kind, long value, params Guid[] types) => new() { Code = "X", Kind = kind, Value = value, TicketTypeIds = [.. types] };

    [Fact]
    public void Percent_only_touches_the_chosen_types()
        => Discounts.For(Code(DiscountKind.Percent, 10, A), [new(A, 2, 5000), new(B, 1, 9000)]).ShouldBe([1000, 0]);

    [Fact]
    public void An_amount_is_shared_and_adds_up_exactly()
    {
        var discounts = Discounts.For(Code(DiscountKind.Amount, 1000), [new(A, 1, 3333), new(B, 1, 3333), new(A, 1, 3334)]);
        discounts.Sum().ShouldBe(1000);
        discounts.ShouldAllBe(d => d >= 333 && d <= 334);
    }

    [Fact]
    public void An_amount_never_goes_below_zero()
        => Discounts.For(Code(DiscountKind.Amount, 9999), [new(A, 1, 500)]).ShouldBe([500]);
}

public class PromotionTests(TestApp app) : IClassFixture<TestApp>
{
    private static Task<HttpResponseMessage> ApplyAsync(Person buyer, Guid order, string code) => buyer.Client.PutAsJsonAsync($"/api/v1/orders/{order}/promo", new { code });

    private async Task<(Person Owner, Guid EventId, Guid Type)> SetUpAsync()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        return (owner, eventId, await owner.AddTypeAsync(eventId));
    }

    [Fact]
    public async Task A_code_with_ten_uses_works_exactly_ten_times()
    {
        var (owner, eventId, type) = await SetUpAsync();
        await (await owner.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/promo-codes", new { code = "EARLY", kind = "Percent", value = 25, maxUses = 10 })).ShouldBeAsync(200);
        var crowd = await app.CrowdAsync(20);
        var orders = await Task.WhenAll(crowd.Select(p => p.HoldAsync(eventId, (type, 1))));

        var results = await Task.WhenAll(crowd.Zip(orders, (p, o) => ApplyAsync(p, o, "early")));
        results.Count(r => (int)r.StatusCode == 204).ShouldBe(10);

        // Someone gives up, and their use goes back.
        var winner = Array.FindIndex(results, r => r.IsSuccessStatusCode);
        var loser = Array.FindIndex(results, r => !r.IsSuccessStatusCode);
        (await crowd[winner].OrderAsync(orders[winner])).Total.ShouldBe(15_000);
        await (await crowd[winner].Client.PostAsync($"/api/v1/orders/{orders[winner]}/cancel", null)).ShouldBeAsync(204);
        await Wait.UntilAsync(async () => (await ApplyAsync(crowd[loser], orders[loser], "EARLY")).IsSuccessStatusCode, "the freed use to be available");
    }

    [Fact]
    public async Task A_code_can_be_removed_and_has_a_limit_per_person()
    {
        var (owner, eventId, type) = await SetUpAsync();
        await (await owner.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/promo-codes", new { code = "ALLFREE", kind = "Percent", value = 100, maxUsesPerPerson = 1 })).ShouldBeAsync(200);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.HoldAsync(eventId, (type, 1));
        await (await ApplyAsync(buyer, order, "WRONG")).ProblemAsync(400);
        await (await ApplyAsync(buyer, order, "ALLFREE")).ShouldBeAsync(204);
        await (await ApplyAsync(buyer, order, "")).ShouldBeAsync(204);
        (await buyer.OrderAsync(order)).Total.ShouldBe(20_000);
        await (await ApplyAsync(buyer, order, "ALLFREE")).ShouldBeAsync(204);
        await (await buyer.Client.PostAsync($"/api/v1/orders/{order}/confirm", null)).ShouldBeAsync(204);

        var again = await buyer.HoldAsync(eventId, (type, 1));
        (await (await ApplyAsync(buyer, again, "ALLFREE")).ProblemAsync(400)).ShouldContain("already used");
        await Wait.UntilAsync(async () => (await owner.Client.GetJsonAsync<List<PromoCodeResponse>>($"/api/v1/events/{eventId}/promo-codes")).Single().Used == 1, "the use to be counted");
    }

    [Fact]
    public async Task Guests_take_real_seats_and_get_their_tickets_after_confirming_their_email()
    {
        var (owner, eventId, _) = await SetUpAsync();
        var type = await owner.AddTypeAsync(eventId, "VIP", quantity: 3);
        var guest = await app.NewPersonAsync();

        await (await owner.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/guests", new { name = "Star", email = guest.Email, ticketTypeId = type, quantity = 2 })).ShouldBeAsync(200);
        await (await owner.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/guests", new { name = "Two", email = "two@test.local", ticketTypeId = type, quantity = 2 })).ProblemAsync(409);

        // Not theirs yet: they haven't shown the email is really theirs.
        (await guest.Client.GetJsonAsync<List<TicketResponse>>("/api/v1/me/tickets")).ShouldBeEmpty();
        var confirm = await app.EmailAsync(guest.Email, "Confirm");
        await (await guest.Client.PostAsJsonAsync("/api/v1/auth/confirm-email", new { userId = guest.Id, token = confirm.FromLink("token") })).ShouldBeAsync(204);
        await Wait.UntilAsync(async () => (await guest.Client.GetJsonAsync<List<TicketResponse>>("/api/v1/me/tickets")).Count == 2, "the guest tickets");
    }
}
