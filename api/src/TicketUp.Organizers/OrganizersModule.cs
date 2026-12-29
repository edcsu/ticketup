using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Organizers;

public static class OrganizersModule
{
    public static IServiceCollection AddOrganizersModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<OrganizersDbContext>(config, registry, "organizers");
        services.AddScoped<IOrganizerAccess, OrganizerAccess>();
        return services;
    }
}
