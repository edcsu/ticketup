using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TicketUp.SharedKernel.Features;

namespace TicketUp.FeatureFlags;

/// <summary>
/// Reads flags from the database and keeps them for a short while.
/// If a read fails it uses the last known values, then each flag's safe default.
/// </summary>
internal sealed class DatabaseFeatureFlagProvider(
    IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock, ILogger<DatabaseFeatureFlagProvider> logger)
    : IFeatureFlagProvider
{
    private static readonly Dictionary<string, bool> SafeDefaults = Features.All.ToDictionary(f => f.Name, f => f.SafeDefault);

    private readonly TimeSpan _keepFor = TimeSpan.FromSeconds(config.GetValue("Features:CacheSeconds", 30));
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private Dictionary<string, FeatureFlag>? _flags;
    private DateTimeOffset _reloadAt = DateTimeOffset.MinValue;

    public async Task<bool> IsEnabledAsync(string flagName, FlagContext context, CancellationToken ct = default)
    {
        var flags = await GetFlagsAsync(ct);
        return flags is not null && flags.TryGetValue(flagName, out var flag)
            ? flag.IsOnFor(context)
            : SafeDefaults.GetValueOrDefault(flagName);
    }

    /// <summary>Makes the next check read the database again.</summary>
    public void Forget() => _reloadAt = DateTimeOffset.MinValue;

    private async Task<Dictionary<string, FeatureFlag>?> GetFlagsAsync(CancellationToken ct)
    {
        if (clock.GetUtcNow() < _reloadAt) return _flags;

        await _oneAtATime.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() < _reloadAt) return _flags;
            // Set this first. If the read fails, we wait before trying again.
            _reloadAt = clock.GetUtcNow() + _keepFor;

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FeatureFlagsDbContext>();
            _flags = await db.Flags.AsNoTracking().ToDictionaryAsync(f => f.Name, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _reloadAt = DateTimeOffset.MinValue;
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not read feature flags. Using {Source}.", _flags is null ? "safe defaults" : "the last known values");
        }
        finally
        {
            _oneAtATime.Release();
        }
        return _flags;
    }
}
