using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace TicketUp.Payments.Providers;

/// <summary>What a provider answered. The body is empty if it wasn't JSON.</summary>
internal sealed record Reply(int Status, JsonElement Body)
{
    public bool Ok => Status is >= 200 and < 300;

    /// <summary>They clearly said no. After a timeout, a busy signal or a crash on their side we can't be sure.</summary>
    public bool SaidNo => Status is >= 400 and < 500 and not 408 and not 429;

    public HttpRequestException Unclear(string provider) => new($"{provider} answered with status {Status}. {Body.Text("message")}".Trim());
}

internal static class ProviderCalls
{
    public static async Task<Reply> CallAsync(this HttpClient http, HttpMethod method, string url, object? body, Action<HttpRequestHeaders> headers, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is HttpContent ready) request.Content = ready;
        else if (body is string text) request.Content = new StringContent(text, Encoding.UTF8, "application/json");
        // Names go out exactly as written. By default .NET would change BusinessShortCode to businessShortCode, and M-Pesa wouldn't accept that.
        else if (body is not null) request.Content = JsonContent.Create(body, options: JsonSerializerOptions.Default);
        headers(request.Headers);
        using var response = await http.SendAsync(request, ct);
        return new Reply((int)response.StatusCode, Parse(await response.Content.ReadAsByteArrayAsync(ct)));
    }

    public static JsonElement Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException) { return default; }
    }

    /// <summary>Follows the names down. Gives an empty element if any step is missing.</summary>
    public static JsonElement At(this JsonElement element, params ReadOnlySpan<string> path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return default;
        return element;
    }

    /// <summary>Text or a number, as text. Providers aren't consistent about which one they send.</summary>
    public static string? Text(this JsonElement element, params ReadOnlySpan<string> path)
    {
        var found = element.At(path);
        return found.ValueKind switch
        {
            JsonValueKind.String => found.GetString(),
            JsonValueKind.Number => found.GetRawText(),
            _ => null
        };
    }

    public static decimal? Number(this JsonElement element, params ReadOnlySpan<string> path)
        => decimal.TryParse(element.Text(path), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    public static IEnumerable<JsonElement> List(this JsonElement element, params ReadOnlySpan<string> path)
        => element.At(path) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];

    public static async Task<byte[]> ReadBodyAsync(this HttpRequest request, CancellationToken ct)
    {
        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy, ct);
        return copy.ToArray();
    }

    /// <summary>Compares secrets without giving away how much of a guess was right.</summary>
    public static bool SameSecret(string? given, string expected)
        => given is not null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    public static string Sign(string secret, string text, byte[] body)
        => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text).Concat(body).ToArray()));

    /// <summary>
    /// For Wave and Stripe, which sign like this: t=1639081943,v1=abc,v1=def. There can be several signatures while a secret is being changed.
    /// </summary>
    /// <param name="between">What goes between the time and the body before signing.</param>
    public static bool HasGoodSignature(string header, string secret, string between, byte[] body, TimeProvider clock)
    {
        var parts = header.Split(',', StringSplitOptions.TrimEntries);
        var time = parts.FirstOrDefault(p => p.StartsWith("t=", StringComparison.Ordinal))?[2..];
        if (!long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return false;
        if (Math.Abs(clock.GetUtcNow().ToUnixTimeSeconds() - seconds) > 300) return false; // Someone may be replaying an old one.
        var expected = Sign(secret, time + between, body);
        return parts.Any(p => p.StartsWith("v1=", StringComparison.Ordinal) && SameSecret(p[3..], expected));
    }

    public static string Basic(string user, string password) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));

    /// <summary>
    /// Always turns the same ID into the same new one. If we crash and try again, the provider sees the same request, not a second one.
    /// MTN asks for version 4 IDs and ours are version 7.
    /// </summary>
    public static Guid NextId(Guid id)
    {
        var bytes = SHA256.HashData(id.ToByteArray())[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>One provider's part of the config. A missing key stops the app at the start, not in the middle of a sale.</summary>
internal sealed class ProviderConfig(IConfiguration config, string name)
{
    private readonly IConfigurationSection _section = config.GetSection($"Payments:{name}");

    public string? Optional(string key) => string.IsNullOrWhiteSpace(_section[key]) ? null : _section[key]!.Trim();
    public string Required(string key)
        => Optional(key) ?? throw new InvalidOperationException($"{name} is in Payments:Providers, but Payments:{name}:{key} is missing.");
    public string Url(string key, string normal) => (Optional(key) ?? normal).TrimEnd('/');

    /// <summary>Where providers send their callbacks. The web app passes /webhooks on to the API, so its address works too.</summary>
    public string CallbackUrl(string callbackName)
        => $"{(config["Payments:CallbackBaseUrl"] ?? config["Web:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/')}/webhooks/{callbackName}";
}

/// <summary>Keeps sign-in tokens until just before they run out.</summary>
internal sealed class ProviderTokens(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _tokens = [];

    public async Task<string> GetAsync(string name, Func<Task<Reply>> signIn)
    {
        if (_tokens.TryGetValue(name, out var kept) && kept.Until > clock.GetUtcNow()) return kept.Token;
        var reply = await signIn();
        if (!reply.Ok || reply.Body.Text("access_token") is not { } token) throw new HttpRequestException($"{name} did not accept our keys (status {reply.Status}).");
        var seconds = (double)(reply.Body.Number("expires_in") ?? 300);
        _tokens[name] = (token, clock.GetUtcNow().AddSeconds(Math.Max(seconds - 60, 0)));
        return token;
    }

    public void Forget(string name) => _tokens.TryRemove(name, out _);
}
