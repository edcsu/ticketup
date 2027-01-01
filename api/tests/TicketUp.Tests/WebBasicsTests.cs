using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using TicketUp.SharedKernel.Features;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

public class WebBasicsTests(TestApp app) : IClassFixture<TestApp>
{
    [Theory]
    [InlineData("/health", 200)]
    [InlineData("/api/v1/features", 200)]
    [InlineData("/api/v1/nothing-here", 404)]
    [InlineData("/api/v1/me", 401)]
    public async Task Security_headers_are_on_every_response(string url, int status)
    {
        var response = await (await app.CreateClient().GetAsync(url)).ShouldBeAsync(status);
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        response.Headers.GetValues("X-Frame-Options").ShouldBe(["DENY"]);
        response.Headers.Contains("Content-Security-Policy").ShouldBeTrue();
    }

    [Theory]
    [InlineData("/api/v1/nothing-here", 404)]
    [InlineData("/api/v1/me", 401)]
    public async Task Errors_are_problem_details_with_a_trace_id(string url, int status)
        => (await (await app.CreateClient().GetAsync(url)).ProblemAsync(status)).ShouldContain("traceId");

    [Fact]
    public async Task Replies_list_the_versions_we_support()
    {
        var response = await app.CreateClient().GetAsync("/api/v1/features");
        response.Headers.GetValues("api-supported-versions").ShouldBe(["1"]);
    }

    [Fact]
    public async Task Unknown_version_is_not_found()
        => await (await app.CreateClient().GetAsync("/api/v9/features")).ShouldBeAsync(404);

    [Fact]
    public async Task Broken_json_is_a_bad_request_and_gives_nothing_away()
    {
        var response = await app.CreateClient().PostAsync("/api/v1/auth/login", new StringContent("{oops", Encoding.UTF8, "application/json"));
        var body = await response.ProblemAsync(400);
        body.ShouldNotContain("Exception");
        body.ShouldNotContain("LoginRequest");
    }

    [Fact]
    public async Task Bad_input_lists_each_field()
    {
        var response = await app.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { fullName = "", email = "nope", password = "long-enough-password" });
        var body = await response.ProblemAsync(400);
        body.ShouldContain("\"fullName\"");
        body.ShouldContain("\"email\"");
    }
}

public class ErrorTests(ErrorTests.BrokenApp app) : IClassFixture<ErrorTests.BrokenApp>
{
    public class BrokenApp : TestApp
    {
        protected override void ConfigureTestServices(IServiceCollection services)
            => services.AddSingleton<IFeatureFlagProvider, Broken>();

        private sealed class Broken : IFeatureFlagProvider
        {
            public Task<bool> IsEnabledAsync(string flagName, FlagContext context, CancellationToken ct)
                => throw new InvalidOperationException("secret detail");
        }
    }

    [Fact]
    public async Task Unexpected_errors_hide_the_details()
    {
        var response = await app.CreateClient().GetAsync("/api/v1/features");
        var body = await response.ProblemAsync(500);
        body.ShouldNotContain("secret detail");
        body.ShouldContain("traceId");
        response.Headers.Contains("X-Content-Type-Options").ShouldBeTrue();
    }
}

public class RateLimitTests(RateLimitTests.StrictApp app) : IClassFixture<RateLimitTests.StrictApp>
{
    public class StrictApp : TestApp
    {
        public StrictApp()
        {
            Settings["RateLimits:login:Requests"] = "3";
            Settings["RateLimits:general:Requests"] = "20";
        }
    }

    [Fact]
    public async Task Too_many_tries_get_a_429_with_a_wait_time()
    {
        var client = app.CreateClient();
        for (var i = 0; i < 3; i++)
            await (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "a@b.c", password = "x" })).ShouldBeAsync(401);

        var blocked = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "a@b.c", password = "x" });
        await blocked.ProblemAsync(429);
        blocked.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ShouldBeInRange(1, 60);
        blocked.Headers.Contains("X-Content-Type-Options").ShouldBeTrue();

        // Other endpoints still work.
        await (await client.GetAsync("/api/v1/features")).ShouldBeAsync(200);
    }
}

public class DocsTests(DocsTests.DevApp app) : IClassFixture<DocsTests.DevApp>
{
    public class DevApp : TestApp
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseEnvironment("Development");
        }
    }

    [Fact]
    public async Task Scalar_and_the_v1_document_load()
    {
        await (await app.CreateClient().GetAsync("/scalar/v1")).ShouldBeAsync(200);
        var document = await app.CreateClient().GetStringAsync("/openapi/v1.json");
        document.ShouldContain("/api/v1/auth/login");
        document.ShouldContain("TicketUp API");
    }
}
