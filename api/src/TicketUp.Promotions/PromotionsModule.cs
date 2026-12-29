using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Promotions;

public static class PromotionsModule
{
    public static IServiceCollection AddPromotionsModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
        => services.AddModule<PromotionsDbContext>(config, registry, "promotions");
}
