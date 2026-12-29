using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel.Data;
using TicketUp.SharedKernel.Features;

namespace TicketUp.FeatureFlags;

public static class FeatureFlagsModule
{
    public static IServiceCollection AddFeatureFlagsModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<FeatureFlagsDbContext>(config, registry, "features");
        services.AddSingleton<DatabaseFeatureFlagProvider>();
        services.AddSingleton<IFeatureFlagProvider>(sp => sp.GetRequiredService<DatabaseFeatureFlagProvider>());
        services.AddScoped<FeatureChecker>();
        return services;
    }
}
