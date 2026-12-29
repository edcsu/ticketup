using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace TicketUp.Tests.Support;

/// <summary>The real app on its own fresh Postgres database. The database is dropped at the end.</summary>
public class TestApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@test.local";
    public const string Password = "long-enough-password";

    private static readonly string DatabaseServer =
        Environment.GetEnvironmentVariable("TEST_DATABASE") ?? "Host=localhost;Username=ticketup;Password=ticketup";

    private readonly string _database = $"ticketup_test_{Guid.NewGuid():N}";
    private int _people;

    public TestClock Clock { get; } = new();
    public string ConnectionString => $"{DatabaseServer};Database={_database};Maximum Pool Size=30";

    /// <summary>Extra settings for a special test. Set them before the first request.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Database", ConnectionString);
        builder.UseSetting("Database:MigrateOnStart", "true");
        builder.UseSetting("Admin:Email", AdminEmail);
        builder.UseSetting("Admin:Password", Password);
        builder.UseSetting("Outbox:PollMilliseconds", "50");
        builder.UseSetting("Payments:Providers:0", "Mock");
        builder.UseSetting("Payments:PollMilliseconds", "100");
        builder.UseSetting("Ticketing:SweepMilliseconds", "200");
        builder.UseSetting("Storage:CleanupMilliseconds", "100");
        builder.UseSetting("Serilog:MinimumLevel:Default", "Error");
        builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft", "Fatal");
        // Tests do a lot from one address, so limits are out of the way unless a test sets them.
        foreach (var name in new[] { "general", "login", "waiting-list", "checkout", "upload", "export" })
            builder.UseSetting($"RateLimits:{name}:Requests", "100000");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            // Tests move the clock by weeks, and people should stay signed in.
            services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, o => o.BearerTokenExpiration = TimeSpan.FromDays(3650));
            // Slow hashing protects real passwords. Tests don't need that.
            services.Configure<PasswordHasherOptions>(o => o.IterationCount = 1000);
            ConfigureTestServices(services);
        });
    }

    protected virtual void ConfigureTestServices(IServiceCollection services) { }

    public async ValueTask InitializeAsync() => await RunAsync($"create database {_database}");

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await RunAsync($"drop database if exists {_database} with (force)");
        GC.SuppressFinalize(this);
    }

    private static async Task RunAsync(string sql)
    {
        await using var connection = new NpgsqlConnection($"{DatabaseServer};Database=postgres");
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<T> QueryAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Signs up a new person and returns a client that acts as them.</summary>
    public async Task<Person> NewPersonAsync(string? name = null)
    {
        var number = Interlocked.Increment(ref _people);
        var email = $"person{number}@test.local";
        var client = CreateClient();
        await (await client.PostAsJsonAsync("/api/v1/auth/register", new { fullName = name ?? $"Person {number}", email, password = Password })).ShouldBeAsync(204);
        return await SignInAsync(email);
    }

    public Task<Person> AdminAsync() => SignInAsync(AdminEmail);

    public async Task<Person> SignInAsync(string email)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/token", new { email, password = Password });
        var token = await response.ReadAsync<AccessTokenResponse>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.AccessToken);
        var me = await client.GetJsonAsync<TicketUp.Users.Endpoints.MeResponse>("/api/v1/me");
        return new Person(me.Id, email, client);
    }
}

public sealed record Person(Guid Id, string Email, HttpClient Client);

/// <summary>A clock tests can move forward.</summary>
public sealed class TestClock : TimeProvider
{
    private long _offsetTicks;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));
    public void Advance(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);
}
