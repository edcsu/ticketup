using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TicketUp.Payments.Endpoints;
using TicketUp.Payments.Providers;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Payments;

public static class PaymentsModule
{
    public static IServiceCollection AddPaymentsModule(
        this IServiceCollection services, IConfiguration config, ModuleRegistry registry, IHostEnvironment env)
    {
        services.AddModule<PaymentsDbContext>(config, registry, "payments");

        var enabled = config.GetSection("Payments:Providers").Get<string[]>() ?? [];
        foreach (var name in enabled.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (name.Equals(MockProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
            {
                // This is not a feature flag on purpose. Nobody should be able to switch it on by accident.
                if (env.IsProduction()) throw new InvalidOperationException("The Mock payment provider gives away free tickets, so it can't run in Production. Change Payments:Providers.");
                services.AddScoped<IPaymentProvider, MockProvider>();
            }
            else throw new InvalidOperationException($"Unknown payment provider '{name}' in Payments:Providers.");
        }

        services.AddScoped<ProviderList>();
        services.AddScoped<PaymentMethods>();
        services.AddScoped<PaymentChecker>();
        services.AddScoped<LedgerBook>();
        services.AddHostedService<PaymentWorker>();
        services.AddHostedService<RefundWorker>();
        return services;
    }
}

internal sealed class ProviderList(IEnumerable<IPaymentProvider> providers)
{
    public IEnumerable<IPaymentProvider> All => providers;
    public IPaymentProvider? Find(string name) => providers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>For payments we already took. They must still work after a provider is removed from checkout, so its settings have to stay.</summary>
    public IPaymentProvider Get(string name) => Find(name) ?? throw new InvalidOperationException($"Payments with {name} exist, but it isn't set up. Add it back to Payments:Providers.");
}
