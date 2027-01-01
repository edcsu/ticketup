using System.Text.RegularExpressions;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace TicketUp.Web;

/// <summary>An invite's address holds its secret code. Anyone with the code could open the invite, so it stays out of logs and traces.</summary>
internal static partial class PrivateAddresses
{
    [GeneratedRegex("(?<=/invites/)[^/]+", RegexOptions.IgnoreCase)]
    private static partial Regex InviteCode();

    public static string Hide(string? path) => InviteCode().Replace(path ?? "", "(hidden)");

    public static LoggerConfiguration HidePrivateAddresses(this LoggerConfiguration log) => log.Enrich.With<HideInLogs>();

    private sealed class HideInLogs : ILogEventEnricher
    {
        public void Enrich(LogEvent log, ILogEventPropertyFactory properties)
        {
            if (log.Properties.TryGetValue("RequestPath", out var value) && value is ScalarValue { Value: string path })
                log.AddOrUpdateProperty(properties.CreateProperty("RequestPath", Hide(path)));
        }
    }
}
