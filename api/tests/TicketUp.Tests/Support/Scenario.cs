using System.Net.Http.Json;
using System.Text.RegularExpressions;
using TicketUp.Events.Endpoints;
using TicketUp.Notifications.Endpoints;
using TicketUp.Organizers.Contracts;

namespace TicketUp.Tests.Support;

/// <summary>Short ways to set up the things most tests need.</summary>
public static class Scenario
{
    public static async Task<Guid> NewOrganizerAsync(this Person owner, string name = "Kampala Nights")
        => await (await owner.Client.PostAsJsonAsync("/api/v1/organizers", new { name, contactEmail = owner.Email })).ReadAsync<Guid>();

    public static object EventDetails(this TestApp app, string name = "Jazz Night", string currency = "UGX", int startsInDays = 30) => new
    {
        name,
        description = "Live music all night.",
        venue = "National Theatre, Kampala",
        startsAt = app.Clock.GetUtcNow().AddDays(startsInDays),
        endsAt = app.Clock.GetUtcNow().AddDays(startsInDays).AddHours(5),
        currency
    };

    public static async Task<Guid> NewEventAsync(this TestApp app, Person owner, Guid organizerId, string name = "Jazz Night", string currency = "UGX", int startsInDays = 30, bool publish = true)
    {
        var id = await (await owner.Client.PostAsJsonAsync($"/api/v1/organizers/{organizerId}/events", app.EventDetails(name, currency, startsInDays))).ReadAsync<Guid>();
        if (publish) await (await owner.Client.PostAsync($"/api/v1/events/{id}/publish", null)).ShouldBeAsync(204);
        return id;
    }

    /// <summary>Waits for an email and returns it.</summary>
    public static async Task<DevMessage> EmailAsync(this TestApp app, string to, string subjectPart)
    {
        DevMessage? found = null;
        await Wait.UntilAsync(async () =>
        {
            var all = await app.CreateClient().GetJsonAsync<List<DevMessage>>($"/api/v1/dev/messages?to={Uri.EscapeDataString(to)}");
            found = all.FirstOrDefault(m => m.Subject.Contains(subjectPart));
            return found is not null;
        }, $"an email to {to} about \"{subjectPart}\"");
        return found!;
    }

    /// <summary>Reads a value such as "token" from the first link in an email.</summary>
    public static string FromLink(this DevMessage message, string key)
        => Uri.UnescapeDataString(Regex.Match(System.Net.WebUtility.HtmlDecode(message.Body), $"[?&]{key}=([^&\"]+)").Groups[1].Value);

    /// <summary>Adds a new person to a team by inviting them and accepting.</summary>
    public static async Task<Person> NewTeamMemberAsync(this TestApp app, Person owner, Guid organizerId, OrganizerRole role, params Guid[] eventIds)
    {
        var person = await app.NewPersonAsync();
        await (await owner.Client.PostAsJsonAsync($"/api/v1/organizers/{organizerId}/invites", new { email = person.Email, role = role.ToString(), eventIds })).ShouldBeAsync(200);
        var token = (await app.EmailAsync(person.Email, "Join")).FromLink("token");
        await (await person.Client.PostAsJsonAsync("/api/v1/invites/accept", new { token })).ShouldBeAsync(200);
        return person;
    }
}
