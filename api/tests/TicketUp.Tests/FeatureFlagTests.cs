using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using TicketUp.FeatureFlags;
using TicketUp.FeatureFlags.Endpoints;
using TicketUp.SharedKernel.Features;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

public class FeatureFlagRuleTests
{
    private static FlagContext For(Guid? user) => new(user, "Testing");

    [Fact]
    public void On_and_off_apply_to_everyone()
    {
        new FeatureFlag { Name = "x", State = FlagState.On }.IsOnFor(For(null)).ShouldBeTrue();
        new FeatureFlag { Name = "x", State = FlagState.Off, Percentage = 100 }.IsOnFor(For(Guid.NewGuid())).ShouldBeFalse();
    }

    [Fact]
    public void Named_people_get_a_partial_feature_and_strangers_do_not()
    {
        var user = Guid.NewGuid();
        var flag = new FeatureFlag { Name = "x", State = FlagState.Partial, UserIds = [user] };
        flag.IsOnFor(For(user)).ShouldBeTrue();
        flag.IsOnFor(For(Guid.NewGuid())).ShouldBeFalse();
        flag.IsOnFor(For(null)).ShouldBeFalse();
    }

    [Fact]
    public void Percentages_are_steady_and_about_right()
    {
        var people = Enumerable.Range(0, 5000).Select(_ => Guid.NewGuid()).ToList();
        var at30 = new FeatureFlag { Name = "x", State = FlagState.Partial, Percentage = 30 };
        var at60 = new FeatureFlag { Name = "x", State = FlagState.Partial, Percentage = 60 };

        var early = people.Where(p => at30.IsOnFor(For(p))).ToList();
        early.Count.ShouldBeInRange(1300, 1700);
        early.ShouldAllBe(p => at30.IsOnFor(For(p)) && at60.IsOnFor(For(p)));
    }

    [Fact]
    public async Task A_failed_first_read_uses_the_safe_default()
    {
        var services = new ServiceCollection()
            .AddDbContext<FeatureFlagsDbContext>(o => o.UseNpgsql("Host=localhost;Port=1;Timeout=1"))
            .BuildServiceProvider();
        var provider = new DatabaseFeatureFlagProvider(services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().Build(), TimeProvider.System, NullLogger<DatabaseFeatureFlagProvider>.Instance);

        (await provider.IsEnabledAsync(Features.NewOrders, For(null))).ShouldBeTrue();
        (await provider.IsEnabledAsync(Features.Sms, For(null))).ShouldBeFalse();
        (await provider.IsEnabledAsync("Unknown.Flag", For(null))).ShouldBeFalse();
    }
}

public class FeatureFlagApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static Task<Dictionary<string, bool>> FeaturesFor(HttpClient client) => client.GetJsonAsync<Dictionary<string, bool>>("/api/v1/features");

    [Fact]
    public async Task An_admin_change_works_right_away_and_is_audited()
    {
        var admin = await app.AdminAsync();
        (await FeaturesFor(app.CreateClient()))[Features.Sms].ShouldBeFalse();

        await (await admin.Client.PutAsJsonAsync($"/api/v1/admin/features/{Features.Sms}", new { state = "On" })).ShouldBeAsync(200);
        (await FeaturesFor(app.CreateClient()))[Features.Sms].ShouldBeTrue();
        (await admin.Client.GetStringAsync("/api/v1/admin/audit?entity=FeatureFlag")).ShouldContain(Features.Sms);
    }

    [Fact]
    public async Task The_last_known_value_is_used_when_the_table_cannot_be_read()
    {
        var admin = await app.AdminAsync();
        await (await admin.Client.PutAsJsonAsync($"/api/v1/admin/features/{Features.PromoCodes}", new { state = "Off" })).ShouldBeAsync(200);
        (await FeaturesFor(app.CreateClient()))[Features.PromoCodes].ShouldBeFalse();

        await app.QueryAsync<string>("alter table features.flags rename to flags_gone; select 'done'");
        try
        {
            app.Clock.Advance(TimeSpan.FromMinutes(1));
            // The safe default is on, so "off" proves it remembered.
            (await FeaturesFor(app.CreateClient()))[Features.PromoCodes].ShouldBeFalse();
        }
        finally
        {
            await app.QueryAsync<string>("alter table features.flags_gone rename to flags; select 'done'");
            app.Clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    [Fact]
    public async Task Bad_changes_are_refused()
    {
        var admin = await app.AdminAsync();
        await (await admin.Client.PutAsJsonAsync("/api/v1/admin/features/Nope", new { state = "On" })).ProblemAsync(404);
        await (await admin.Client.PutAsJsonAsync($"/api/v1/admin/features/{Features.Sms}", new { state = "Partial", percentage = 101 })).ProblemAsync(400);
        var person = await app.NewPersonAsync();
        await (await person.Client.PutAsJsonAsync($"/api/v1/admin/features/{Features.Sms}", new { state = "On" })).ShouldBeAsync(403);
    }
}
