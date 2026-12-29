using System.Net.Http.Json;
using Shouldly;
using TicketUp.Organizers.Contracts;
using TicketUp.Reporting;
using TicketUp.Tests.Support;
using TicketUp.Ticketing;
using Xunit;

namespace TicketUp.Tests;

public class ReportTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task Reports_match_the_ledger_even_when_events_repeat()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var eventId = await app.NewEventAsync(owner, organizer);
        var (regular, vip) = (await owner.AddTypeAsync(eventId, price: 3_333), await owner.AddTypeAsync(eventId, "VIP", price: 50_000));
        await (await owner.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/promo-codes", new { code = "TEN", kind = "Percent", value = 10 })).ShouldBeAsync(200);
        var (one, two) = (await app.NewPersonAsync(), await app.NewPersonAsync());

        var order = await app.BuyAsync(one, eventId, regular, 3);
        var hold = await two.HoldAsync(eventId, (vip, 1), (regular, 1));
        await (await two.Client.PutAsJsonAsync($"/api/v1/orders/{hold}/promo", new { code = "TEN" })).ShouldBeAsync(204);
        await app.FinishAsync(await two.StartPayingAsync(hold), Payments.MockOutcome.Approve);
        await two.UntilStatusAsync(hold, OrderStatus.Completed);
        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order.Id}/refund", new { ticketIds = new[] { order.Tickets[0].Id }, reason = "Sick" })).ShouldBeAsync(204);

        async Task<Totals?> TotalsAsync() => (await owner.Client.GetJsonAsync<EventReport>($"/api/v1/events/{eventId}/report")).Totals.SingleOrDefault();
        async Task MatchesAsync() => await Wait.UntilAsync(async () =>
        {
            var (totals, balance) = (await TotalsAsync(), await owner.BalanceAsync(organizer));
            return totals is { Sold: 5, Refunded: 1 } && balance is not null && totals.Net == balance.Total && totals.Fees == balance.Fees
                && totals.Gross - totals.Discounts == balance.Sales && totals.Refunds == balance.Refunds;
        }, "the report and the ledger to agree");
        await MatchesAsync();

        // Send every message again. Nothing may be counted twice.
        await app.QueryAsync<int>("""
            with t as (update ticketing.outbox_messages set processed_at_utc = null, next_attempt_at_utc = now() - interval '1 day' returning 1),
                 p as (update payments.outbox_messages set processed_at_utc = null, next_attempt_at_utc = now() - interval '1 day' returning 1)
            select (select count(*) from t)::int + (select count(*) from p)::int
            """);
        await Wait.UntilAsync(async () => await app.QueryAsync<long>("select (select count(*) from ticketing.outbox_messages where processed_at_utc is null) + (select count(*) from payments.outbox_messages where processed_at_utc is null)") == 0, "the repeats to be handled");
        await MatchesAsync();

        var report = await owner.Client.GetJsonAsync<EventReport>($"/api/v1/events/{eventId}/report");
        report.PromoCodes.Single().ShouldBe(new PromoUseTotals("TEN", "UGX", 1, 5_333));
        report.Types.Sum(t => t.Sold).ShouldBe(5);
        (await owner.Client.GetJsonAsync<List<SalesPoint>>($"/api/v1/organizers/{organizer}/reports/sales?groupBy=Month")).Sum(p => p.Totals.Net).ShouldBe(report.Totals.Single().Net);
        (await owner.Client.GetJsonAsync<List<EventTotals>>($"/api/v1/organizers/{organizer}/reports/top-events")).Single().EventName.ShouldBe("Jazz Night");
    }

    [Fact]
    public async Task Only_the_right_people_see_reports()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var eventId = await app.NewEventAsync(owner, organizer);
        var (stranger, admin) = (await app.NewPersonAsync(), await app.AdminAsync());
        var gate = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.GateStaff, eventId);

        string[] own = [$"/api/v1/organizers/{organizer}/reports/sales", $"/api/v1/organizers/{organizer}/reports/top-events", $"/api/v1/events/{eventId}/report"];
        foreach (var url in own)
        {
            await (await owner.Client.GetAsync(url)).ShouldBeAsync(200);
            await (await stranger.Client.GetAsync(url)).ProblemAsync(404);
            await (await gate.Client.GetAsync(url)).ProblemAsync(403);
            await (await stranger.Client.GetAsync($"{url}/export")).ProblemAsync(404);
            foreach (var format in new[] { "csv", "xlsx", "pdf" }) await (await owner.Client.GetAsync($"{url}/export?format={format}")).ShouldBeAsync(200);
        }
        foreach (var name in new[] { "sales", "top-events", "organizers" })
        {
            await (await admin.Client.GetAsync($"/api/v1/admin/reports/{name}?from=2020-01-01")).ShouldBeAsync(200);
            await (await admin.Client.GetAsync($"/api/v1/admin/reports/{name}/export?format=xlsx")).ShouldBeAsync(200);
            await (await owner.Client.GetAsync($"/api/v1/admin/reports/{name}")).ProblemAsync(403);
        }
    }
}
