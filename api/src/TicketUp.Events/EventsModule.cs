using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Events;

public static class EventsModule
{
    public static IServiceCollection AddEventsModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<EventsDbContext>(config, registry, "events");
        services.AddScoped<IEventAccess, EventAccess>();
        return services;
    }
}
