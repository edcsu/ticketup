using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Sinks.OpenTelemetry;

namespace TicketUp.Web;

/// <summary>
/// Sends logs, traces and numbers to a dashboard. Does nothing until OTEL_EXPORTER_OTLP_ENDPOINT is set.
/// Aspire sets it for you. Any other tool that speaks OpenTelemetry works too.
/// </summary>
internal static class Telemetry
{
    private static string? Address(IConfiguration config) => config["OTEL_EXPORTER_OTLP_ENDPOINT"] is { Length: > 0 } address ? address : null;
    private static string AppName(IConfiguration config) => config["OTEL_SERVICE_NAME"] ?? "ticketup-api";

    public static void AddTelemetry(this IServiceCollection services, IConfiguration config)
    {
        if (Address(config) is null) return;

        services.AddOpenTelemetry()
            // Without its own made-up id. Otherwise logs and traces look like they come from two different apps.
            .ConfigureResource(r => r.AddService(AppName(config), autoGenerateServiceInstanceId: false).AddEnvironmentVariableDetector())
            .WithTracing(traces => traces
                .SetSampler(new ParentBasedSampler(new SkipBackgroundQueries()))
                .AddAspNetCoreInstrumentation(o =>
                {
                    // Something asks for /health every few seconds. That would bury everything else.
                    o.Filter = http => !http.Request.Path.StartsWithSegments("/health");
                    o.EnrichWithHttpRequest = (trace, request) =>
                    {
                        trace.SetTag("url.path", PrivateAddresses.Hide(request.Path));
                        // The part after the ? can hold sign-in tokens, the M-Pesa callback key and people's emails.
                        trace.SetTag("url.query", null);
                    };
                })
                .AddHttpClientInstrumentation()
                .AddNpgsql())
            .WithMetrics(numbers => numbers
                .AddAspNetCoreInstrumentation() // Includes how many requests the rate limits turned away.
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .UseOtlpExporter();
    }

    /// <summary>We check the database for new work many times a minute. Only show queries that belong to something else.</summary>
    private sealed class SkipBackgroundQueries : Sampler
    {
        // Npgsql only gives a name at this point, and these are the two it uses.
        public override SamplingResult ShouldSample(in SamplingParameters trace)
            => new(trace.Name == "postgresql" || trace.Name.StartsWith("CONNECT ", StringComparison.Ordinal) ? SamplingDecision.Drop : SamplingDecision.RecordAndSample);
    }

    /// <summary>Serilog takes over all logging, so it has to send the logs itself. It reads the other OTEL_ settings by itself.</summary>
    public static LoggerConfiguration AlsoSendToDashboard(this LoggerConfiguration log, IConfiguration config)
        => Address(config) is null ? log : log.WriteTo.OpenTelemetry(o => o.ResourceAttributes = new Dictionary<string, object> { ["service.name"] = AppName(config) });
}
