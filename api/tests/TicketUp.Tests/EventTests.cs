using System.Net.Http.Json;
using Shouldly;
using TicketUp.Events.Contracts;
using TicketUp.Events.Endpoints;
using TicketUp.SharedKernel;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

public class EventTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task Drafts_are_hidden_until_published()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var name = $"Hidden {Guid.NewGuid():N}";
        var id = await app.NewEventAsync(owner, organizer, name, publish: false);
        var visitor = app.CreateClient();

        await (await visitor.GetAsync($"/api/v1/events/{id}")).ProblemAsync(404);
        (await visitor.GetJsonAsync<PagedList<EventListItem>>($"/api/v1/events?search={name}")).Total.ShouldBe(0);
        await (await owner.Client.GetAsync($"/api/v1/events/{id}")).ShouldBeAsync(200);

        await (await owner.Client.PostAsync($"/api/v1/events/{id}/publish", null)).ShouldBeAsync(204);
        var found = (await visitor.GetJsonAsync<PagedList<EventListItem>>($"/api/v1/events?search={name}")).Items.Single();
        found.OrganizerName.ShouldBe("Kampala Nights");
        found.Currency.ShouldBe("UGX");
    }

    [Fact]
    public async Task Search_treats_percent_as_plain_text()
        => (await app.CreateClient().GetJsonAsync<PagedList<EventListItem>>("/api/v1/events?search=%25")).Total.ShouldBe(0);

    [Fact]
    public async Task Bad_details_are_refused()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var start = DateTimeOffset.UtcNow.AddDays(5);
        var response = await owner.Client.PostAsJsonAsync($"/api/v1/organizers/{organizer}/events",
            new { name = "", description = "x", venue = "x", startsAt = start, endsAt = start.AddHours(-1), currency = "EUR" });
        var body = await response.ProblemAsync(400);
        foreach (var field in new[] { "\"name\"", "\"endsAt\"", "\"currency\"" }) body.ShouldContain(field);
    }

    [Fact]
    public async Task A_cancelled_event_stays_visible_but_cannot_change()
    {
        var owner = await app.NewPersonAsync();
        var id = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        await (await owner.Client.PostAsync($"/api/v1/events/{id}/cancel", null)).ShouldBeAsync(204);

        (await app.CreateClient().GetJsonAsync<EventResponse>($"/api/v1/events/{id}")).Status.ShouldBe(EventStatus.Cancelled);
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{id}", app.EventDetails())).ProblemAsync(409);
        await (await owner.Client.PostAsync($"/api/v1/events/{id}/publish", null)).ProblemAsync(409);
    }

    [Fact]
    public async Task The_end_date_cannot_move_into_the_past()
    {
        var owner = await app.NewPersonAsync();
        var id = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        await (await owner.Client.PutAsJsonAsync($"/api/v1/events/{id}", app.EventDetails(startsInDays: -3))).ProblemAsync(400);
    }
}
