using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using TicketUp.Tests.Support;
using TicketUp.Users.Endpoints;
using Xunit;

namespace TicketUp.Tests;

public class AccountTests(TestApp app) : IClassFixture<TestApp>
{
    private HttpClient Browser()
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-TicketUp", "1");
        return client;
    }

    private static object LoginAs(string email, string password = TestApp.Password) => new { email, password };

    [Fact]
    public async Task Cookie_sign_in_works_and_sign_out_ends_it()
    {
        var person = await app.NewPersonAsync();
        var browser = Browser();
        var login = await (await browser.PostAsJsonAsync("/api/v1/auth/login", LoginAs(person.Email))).ShouldBeAsync(204);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("ticketup=")).ToLowerInvariant();
        cookie.ShouldContain("httponly");
        cookie.ShouldContain("samesite=lax");

        (await browser.GetJsonAsync<MeResponse>("/api/v1/me")).Email.ShouldBe(person.Email);
        await (await browser.PostAsync("/api/v1/auth/logout", null)).ShouldBeAsync(204);
        await (await browser.GetAsync("/api/v1/me")).ShouldBeAsync(401);
    }

    [Fact]
    public async Task Changes_with_a_cookie_need_our_header()
    {
        var person = await app.NewPersonAsync();
        var otherSite = app.CreateClient();
        await (await otherSite.PostAsJsonAsync("/api/v1/auth/login", LoginAs(person.Email))).ShouldBeAsync(204);
        var response = await otherSite.PutAsJsonAsync("/api/v1/me", new { fullName = "Hacked", smsEnabled = false });
        (await response.ProblemAsync(400)).ShouldContain("X-TicketUp");
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_look_the_same()
    {
        var person = await app.NewPersonAsync();
        var wrong = await (await Browser().PostAsJsonAsync("/api/v1/auth/login", LoginAs(person.Email, "wrong-password"))).ReadProblemDetailAsync(401);
        var unknown = await (await Browser().PostAsJsonAsync("/api/v1/auth/login", LoginAs("nobody@test.local"))).ReadProblemDetailAsync(401);
        unknown.ShouldBe(wrong);
        await (await Browser().PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "nobody@test.local" })).ShouldBeAsync(204);
    }

    [Fact]
    public async Task Five_wrong_tries_lock_the_account()
    {
        var person = await app.NewPersonAsync();
        for (var i = 0; i < 5; i++)
            await (await Browser().PostAsJsonAsync("/api/v1/auth/login", LoginAs(person.Email, "wrong-password"))).ShouldBeAsync(401);
        await (await Browser().PostAsJsonAsync("/api/v1/auth/login", LoginAs(person.Email))).ShouldBeAsync(401);
    }

    [Fact]
    public async Task An_email_can_only_be_used_once()
    {
        var person = await app.NewPersonAsync();
        var response = await Browser().PostAsJsonAsync("/api/v1/auth/register", new { fullName = "Again", email = person.Email.ToUpperInvariant(), password = TestApp.Password });
        (await response.ProblemAsync(400)).ShouldContain("already has an account");
    }

    [Fact]
    public async Task Text_messages_need_a_full_phone_number()
    {
        var person = await app.NewPersonAsync();
        await (await person.Client.PutAsJsonAsync("/api/v1/me", new { fullName = "A", smsEnabled = true })).ShouldBeAsync(400);
        await (await person.Client.PutAsJsonAsync("/api/v1/me", new { fullName = "A", phone = "0700123456", smsEnabled = true })).ShouldBeAsync(400);
        await (await person.Client.PutAsJsonAsync("/api/v1/me", new { fullName = "A", phone = "+256 700 123456", smsEnabled = true })).ShouldBeAsync(204);
        (await person.Client.GetJsonAsync<MeResponse>("/api/v1/me")).Phone.ShouldBe("+256700123456");
    }

    [Fact]
    public async Task Changing_the_password_ends_old_refresh_tokens()
    {
        var person = await app.NewPersonAsync();
        var token = await (await Browser().PostAsJsonAsync("/api/v1/auth/token", LoginAs(person.Email)))
            .ReadAsync<Microsoft.AspNetCore.Authentication.BearerToken.AccessTokenResponse>();
        await (await Browser().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = token.RefreshToken })).ShouldBeAsync(200);

        await (await person.Client.PostAsJsonAsync("/api/v1/me/password", new { currentPassword = "wrong-password", password = "another-long-one" })).ShouldBeAsync(400);
        await (await person.Client.PostAsJsonAsync("/api/v1/me/password", new { currentPassword = TestApp.Password, password = "another-long-one" })).ShouldBeAsync(204);
        await (await Browser().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = token.RefreshToken })).ShouldBeAsync(401);
    }

    [Fact]
    public async Task Only_admins_reach_admin_pages()
    {
        var person = await app.NewPersonAsync();
        await (await app.CreateClient().GetAsync("/api/v1/admin/users")).ProblemAsync(401);
        await (await person.Client.GetAsync("/api/v1/admin/users")).ProblemAsync(403);
        await (await (await app.AdminAsync()).Client.GetAsync($"/api/v1/admin/users?search={person.Email}")).ShouldBeAsync(200);
    }

    [Fact]
    public async Task The_audit_trail_has_changes_but_no_secrets()
    {
        var person = await app.NewPersonAsync();
        await (await person.Client.PutAsJsonAsync("/api/v1/me", new { fullName = "New Name", phone = "+256700123456", smsEnabled = false })).ShouldBeAsync(204);

        var trail = await (await app.AdminAsync()).Client.GetStringAsync($"/api/v1/admin/audit?entityId={person.Id}&pageSize=100");
        trail.ShouldContain("New Name");
        trail.ShouldContain("***456");
        trail.ShouldNotContain("+256700123456");
        trail.ShouldNotContain("PasswordHash");
        trail.ShouldNotContain("SecurityStamp");
        trail.ShouldContain("\"type\":\"Create\"");
        trail.ShouldContain("\"type\":\"Update\"");
    }

    [Fact]
    public async Task Sent_events_with_secrets_are_wiped()
    {
        await app.NewPersonAsync();
        await Wait.UntilAsync(async () => await app.QueryAsync<long>("select count(*) from users.outbox_messages where processed_at_utc is null") == 0, "events to be sent");
        (await app.QueryAsync<long>("select count(*) from users.outbox_messages where type like '%EmailConfirmationRequested' and payload <> '{}'")).ShouldBe(0);
    }
}

file static class Extra
{
    public static async Task<string?> ReadProblemDetailAsync(this HttpResponseMessage response, int status)
    {
        await response.ShouldBeAsync(status);
        return (await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Detail;
    }
}
