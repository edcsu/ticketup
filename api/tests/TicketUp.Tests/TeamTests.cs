using System.Net.Http.Json;
using Shouldly;
using TicketUp.Organizers.Contracts;
using TicketUp.Organizers.Endpoints;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

public class TeamTests(TestApp app) : IClassFixture<TestApp>
{
    private static async Task<MemberResponse> MemberAsync(Person viewer, Guid organizer, Person who)
        => (await viewer.Client.GetJsonAsync<List<MemberResponse>>($"/api/v1/organizers/{organizer}/members")).Single(m => m.UserId == who.Id);

    [Fact]
    public async Task Each_role_can_only_do_its_own_work()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var eventId = await app.NewEventAsync(owner, organizer);
        var manager = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.Manager);
        var finance = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.Finance);
        var gate = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.GateStaff, eventId);
        var stranger = await app.NewPersonAsync();

        foreach (var (person, editEvent, team) in new[] { (owner, 204, 200), (manager, 204, 403), (finance, 403, 403), (gate, 403, 403), (stranger, 404, 404) })
        {
            await (await person.Client.PutAsJsonAsync($"/api/v1/events/{eventId}", app.EventDetails())).ShouldBeAsync(editEvent);
            await (await person.Client.GetAsync($"/api/v1/organizers/{organizer}/members")).ShouldBeAsync(team);
            await (await person.Client.GetAsync($"/api/v1/organizers/{organizer}/events")).ShouldBeAsync(person == stranger ? 404 : 200);
        }
    }

    [Fact]
    public async Task An_invite_only_works_for_its_email_and_only_once()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var invited = await app.NewPersonAsync();
        var other = await app.NewPersonAsync();

        await (await owner.Client.PostAsJsonAsync($"/api/v1/organizers/{organizer}/invites", new { email = invited.Email.ToUpperInvariant(), role = "Manager" })).ShouldBeAsync(200);
        var token = (await app.EmailAsync(invited.Email.ToUpperInvariant(), "Join")).FromLink("token");

        (await app.CreateClient().GetJsonAsync<InvitePreview>($"/api/v1/invites/{token}")).OrganizerName.ShouldBe("Kampala Nights");
        await (await other.Client.PostAsJsonAsync("/api/v1/invites/accept", new { token })).ProblemAsync(403);
        await (await invited.Client.PostAsJsonAsync("/api/v1/invites/accept", new { token })).ShouldBeAsync(200);
        await (await invited.Client.PostAsJsonAsync("/api/v1/invites/accept", new { token })).ProblemAsync(404);
        await (await owner.Client.PostAsJsonAsync($"/api/v1/organizers/{organizer}/invites", new { email = invited.Email, role = "Manager" })).ProblemAsync(409);
    }

    [Fact]
    public async Task A_team_always_keeps_an_owner_even_when_two_leave_at_once()
    {
        var first = await app.NewPersonAsync();
        var organizer = await first.NewOrganizerAsync();
        var firstId = (await MemberAsync(first, organizer, first)).Id;
        await (await first.Client.DeleteAsync($"/api/v1/organizers/{organizer}/members/{firstId}")).ProblemAsync(409);

        var second = await app.NewTeamMemberAsync(first, organizer, OrganizerRole.Owner);
        var secondId = (await MemberAsync(first, organizer, second)).Id;

        var results = await Task.WhenAll(
            first.Client.DeleteAsync($"/api/v1/organizers/{organizer}/members/{firstId}"),
            second.Client.DeleteAsync($"/api/v1/organizers/{organizer}/members/{secondId}"));
        results.Select(r => (int)r.StatusCode).Order().ShouldBe([204, 409]);
    }

    [Fact]
    public async Task Gate_staff_need_an_event_and_lose_access_when_removed()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        await (await owner.Client.PostAsJsonAsync($"/api/v1/organizers/{organizer}/invites", new { email = "x@test.local", role = "GateStaff" })).ProblemAsync(400);

        var manager = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.Manager);
        var member = await MemberAsync(owner, organizer, manager);
        await (await owner.Client.DeleteAsync($"/api/v1/organizers/{organizer}/members/{member.Id}")).ShouldBeAsync(204);
        await (await manager.Client.GetAsync($"/api/v1/organizers/{organizer}/events")).ShouldBeAsync(404);
    }
}
