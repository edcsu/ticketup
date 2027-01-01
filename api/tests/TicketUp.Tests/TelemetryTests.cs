using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Shouldly;
using TicketUp.Tests.Support;
using TicketUp.Web;
using Xunit;

namespace TicketUp.Tests;

public class TelemetryTests(TelemetryTests.TracedApp app) : IClassFixture<TelemetryTests.TracedApp>
{
    public class TracedApp : TestApp
    {
        public Kept Traces { get; } = new();

        // Nothing listens on this port. We only look at what would have been sent.
        public TracedApp() => Settings["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:9";

        protected override void ConfigureTestServices(IServiceCollection services)
            => services.ConfigureOpenTelemetryTracerProvider(traces => traces.AddProcessor(Traces));
    }

    public class Kept : BaseProcessor<Activity>
    {
        public ConcurrentQueue<Activity> All { get; } = [];
        public override void OnEnd(Activity trace) => All.Enqueue(trace);
    }

    /// <summary>Everything we know about one call, as text.</summary>
    private async Task<string> TraceOfAsync(string agent, Func<HttpClient, Task> call)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(agent);
        await call(client);

        // The trace is finished just after the reply goes out.
        for (var i = 0; i < 100; i++)
        {
            if (app.Traces.All.FirstOrDefault(t => Equals(t.GetTagItem("user_agent.original"), agent)) is { } request)
                return string.Join("\n", app.Traces.All.Where(t => t.TraceId == request.TraceId).Select(t => $"{t.DisplayName} {string.Join(" ", t.TagObjects)}"));
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        throw new InvalidOperationException("The call left no trace.");
    }

    [Theory]
    [InlineData("invite", "GET", "/api/v1/invites/very-secret")]
    [InlineData("live", "POST", "/hubs/live/negotiate?negotiateVersion=1&access_token=very-secret")]
    [InlineData("mpesa", "POST", "/webhooks/daraja?key=very-secret")]
    public async Task Traces_never_hold_secrets_from_the_address(string name, string method, string url)
    {
        var trace = await TraceOfAsync($"test-{name}", client => client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url)));
        trace.ShouldContain("url.path");
        trace.ShouldNotContain("very-secret");
    }

    [Fact]
    public async Task Traces_show_queries_but_not_what_people_typed()
    {
        var trace = await TraceOfAsync("test-login", client => client.PostAsJsonAsync("/api/v1/auth/login", new { email = "private@person.test", password = "very-secret" }));
        trace.ShouldContain("SELECT");
        trace.ShouldNotContain("private@person.test", Case.Insensitive);
        trace.ShouldNotContain("very-secret");
    }

    [Fact]
    public async Task Background_queries_and_health_checks_are_left_out()
    {
        await app.CreateClient().GetAsync("/health");
        await Task.Delay(500, TestContext.Current.CancellationToken); // Background work runs every 50 to 200 ms in tests.
        app.Traces.All.ShouldNotContain(t => t.ParentId == null && t.TagObjects.Any(tag => tag.Key.StartsWith("db.")));
        app.Traces.All.ShouldNotContain(t => Equals(t.GetTagItem("url.path"), "/health"));
    }

    [Fact]
    public void Logs_never_hold_invite_codes()
    {
        var kept = new KeptLogs();
        using var log = new LoggerConfiguration().HidePrivateAddresses().WriteTo.Sink(kept).CreateLogger();
        log.Information("HTTP GET {RequestPath} responded 200", "/api/v1/invites/very-secret/accept");
        kept.Lines.ShouldBe(["HTTP GET \"/api/v1/invites/(hidden)/accept\" responded 200"]);
    }

    private sealed class KeptLogs : ILogEventSink
    {
        public List<string> Lines { get; } = [];
        public void Emit(LogEvent log) => Lines.Add(log.RenderMessage());
    }
}
