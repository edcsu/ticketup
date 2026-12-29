using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace TicketUp.Web;

internal sealed class DatabaseHealth(IConfiguration config) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(config.GetConnectionString("Database"));
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("select 1", connection);
        await command.ExecuteScalarAsync(ct);
        return HealthCheckResult.Healthy();
    }
}
