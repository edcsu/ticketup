using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Exports;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Auditing;

public static class AuditingModule
{
    public static IServiceCollection AddAuditingModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<AuditingDbContext>(config, registry, "audit");
        services.AddScoped<IExportLog, ExportLog>();
        return services;
    }
}
