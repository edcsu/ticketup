using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel.Data;
using TicketUp.Ticketing.Endpoints;

namespace TicketUp.Ticketing;

public static class TicketingModule
{
    public static IServiceCollection AddTicketingModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<TicketingDbContext>(config, registry, "ticketing");
        services.AddSingleton<SeatQueue>();
        services.AddScoped<SeatKeeper>();
        services.AddScoped<OpenHold>();
        services.AddHostedService<HoldSweeper>();
        return services;
    }
}
