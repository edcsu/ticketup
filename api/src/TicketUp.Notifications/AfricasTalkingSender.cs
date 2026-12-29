using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;

namespace TicketUp.Notifications;

/// <param name="Username">Use "sandbox" to test. Those texts only show up in their simulator.</param>
/// <param name="SenderId">The name people see. Africa's Talking has to approve it first. Leave it out to use their default.</param>
internal sealed record AfricasTalkingSettings(string Username, string ApiKey, string? SenderId)
{
    public string Url => Username.Equals("sandbox", StringComparison.OrdinalIgnoreCase)
        ? "https://api.sandbox.africastalking.com/version1/messaging"
        : "https://api.africastalking.com/version1/messaging";

    public static AfricasTalkingSettings Read(IConfigurationSection section)
    {
        string? Optional(string key) => string.IsNullOrWhiteSpace(section[key]) ? null : section[key]!.Trim();
        string Required(string key) => Optional(key) ?? throw new InvalidOperationException($"{section.Path}:{key} is missing. Africa's Talking needs it.");
        return new(Required("Username"), Required("ApiKey"), Optional("SenderId"));
    }
}

internal sealed class AfricasTalkingSender(IHttpClientFactory http, AfricasTalkingSettings settings) : IMessageSender
{
    public const string HttpName = "AfricasTalking";

    public Channel Channel => Channel.Sms;
    public bool IsMock => false;

    public async Task SendAsync(Message message, CancellationToken ct)
    {
        Dictionary<string, string> form = new() { ["username"] = settings.Username, ["to"] = message.To, ["message"] = message.Body, ["bulkSMSMode"] = "1" };
        if (settings.SenderId is { } from) form["from"] = from;

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("apikey", settings.ApiKey);
        request.Headers.Add("Accept", "application/json");
        using var response = await http.CreateClient(HttpName).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Africa's Talking answered with status {(int)response.StatusCode}.");

        // They also answer "created" when the text wasn't sent. The real result is per phone number.
        var answer = await response.Content.ReadFromJsonAsync<Answer>(ct);
        var result = answer?.SMSMessageData?.Recipients?.FirstOrDefault();
        if (result?.StatusCode is not (100 or 101 or 102)) // Processed, sent, queued.
            throw new InvalidOperationException($"Africa's Talking didn't send this text: {result?.Status ?? answer?.SMSMessageData?.Message ?? "no reason given"}.");
    }

    private sealed record Answer(MessageData? SMSMessageData);
    private sealed record MessageData(string? Message, List<Recipient>? Recipients);
    private sealed record Recipient(int StatusCode, string? Status);
}
