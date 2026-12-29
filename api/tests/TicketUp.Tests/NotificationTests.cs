using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using TicketUp.Notifications;
using TicketUp.Notifications.Handlers;
using TicketUp.Tests.Support;
using TicketUp.Users.Contracts;
using TicketUp.Users.Endpoints;
using Xunit;

namespace TicketUp.Tests;

public class NotificationTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task The_confirmation_link_confirms_the_email()
    {
        var person = await app.NewPersonAsync();
        var email = await app.EmailAsync(person.Email, "Confirm");
        await (await person.Client.PostAsJsonAsync("/api/v1/auth/confirm-email", new { userId = person.Id, token = "wrong" })).ProblemAsync(400);
        await (await person.Client.PostAsJsonAsync("/api/v1/auth/confirm-email", new { userId = email.FromLink("userId"), token = email.FromLink("token") })).ShouldBeAsync(204);
        (await person.Client.GetJsonAsync<MeResponse>("/api/v1/me")).EmailConfirmed.ShouldBeTrue();
    }

    [Fact]
    public async Task The_reset_link_works_once()
    {
        var person = await app.NewPersonAsync();
        await (await app.CreateClient().PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = person.Email })).ShouldBeAsync(204);
        var token = (await app.EmailAsync(person.Email, "Reset")).FromLink("token");

        await (await app.CreateClient().PostAsJsonAsync("/api/v1/auth/reset-password", new { email = person.Email, token, password = "brand-new-password" })).ShouldBeAsync(204);
        await (await app.CreateClient().PostAsJsonAsync("/api/v1/auth/reset-password", new { email = person.Email, token, password = "yet-another-one" })).ProblemAsync(400);
        await (await app.CreateClient().PostAsJsonAsync("/api/v1/auth/token", new { email = person.Email, password = "brand-new-password" })).ShouldBeAsync(200);
    }

    [Fact]
    public async Task Names_cannot_add_html_to_an_email()
    {
        var person = await app.NewPersonAsync("<img src=x>");
        (await app.EmailAsync(person.Email, "Confirm")).Body.ShouldNotContain("<img");
    }

    [Fact]
    public async Task The_same_event_twice_sends_one_email()
    {
        var e = new EmailConfirmationRequested(Guid.NewGuid(), $"{Guid.NewGuid():N}@test.local", "Twice", "token");
        for (var i = 0; i < 2; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await ActivatorUtilities.CreateInstance<SendEmailConfirmation>(scope.ServiceProvider).Handle(e, default);
        }
        (await app.QueryAsync<long>($"select count(*) from notifications.messages where \"to\" = '{e.Email}'")).ShouldBe(1);
    }
}

public class NotificationRetryTests(NotificationRetryTests.FlakyApp app) : IClassFixture<NotificationRetryTests.FlakyApp>
{
    public class FlakyApp : TestApp
    {
        protected override void ConfigureTestServices(IServiceCollection services)
        {
            var mock = services.First(s => s.ImplementationInstance is MockSender { Channel: Channel.Email });
            services.Remove(mock);
            services.AddSingleton<IMessageSender>(new Flaky());
        }

        private sealed class Flaky : IMessageSender
        {
            private int _tries;
            public Channel Channel => Channel.Email;
            public bool IsMock => false;
            public Task SendAsync(Message message, CancellationToken ct)
                => ++_tries == 1 ? throw new IOException("Mail server is down") : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_failed_email_is_tried_again_and_its_secret_is_wiped_once_sent()
    {
        await app.NewPersonAsync();
        await Wait.UntilAsync(async () => await app.QueryAsync<long>("select count(*) from notifications.messages where error = 'Mail server is down' and status = 'Pending'") == 1, "the first try to fail");
        app.Clock.Advance(TimeSpan.FromMinutes(2));
        await Wait.UntilAsync(async () => await app.QueryAsync<long>("select count(*) from notifications.messages where status = 'Sent' and body = ''") == 1, "the second try to work");
    }
}
