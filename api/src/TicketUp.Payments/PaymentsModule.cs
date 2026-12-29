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

        var enabled = (config.GetSection("Payments:Providers").Get<string[]>() ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Mock goes first, so it's the one already picked at checkout when it's on.
        foreach (var name in enabled.OrderByDescending(n => n.Equals(MockProvider.ProviderName, StringComparison.OrdinalIgnoreCase)))
        {
            switch (name.ToLowerInvariant())
            {
                case "mock":
                    // This is not a feature flag on purpose. Nobody should be able to switch it on by accident.
                    if (env.IsProduction()) throw new InvalidOperationException("The Mock payment provider gives away free tickets, so it can't run in Production. Change Payments:Providers.");
                    services.AddScoped<IPaymentProvider, MockProvider>();
                    break;
                case "paystack": Add<PaystackProvider, PaystackSettings>("Paystack", PaystackSettings.Read); break;
                case "flutterwave": Add<FlutterwaveProvider, FlutterwaveSettings>("Flutterwave", FlutterwaveSettings.Read); break;
                case "wave": Add<WaveProvider, WaveSettings>("Wave", WaveSettings.Read); break;
                case "mtn": Add<MtnProvider, MtnSettings>("Mtn", MtnSettings.Read); break;
                case "airtel": Add<AirtelProvider, AirtelSettings>("Airtel", AirtelSettings.Read); break;
                case "mpesa": Add<MpesaProvider, MpesaSettings>("Mpesa", MpesaSettings.Read); break;
                case "stripe": Add<StripeProvider, StripeSettings>("Stripe", StripeSettings.Read); break;
                default: throw new InvalidOperationException($"Unknown payment provider '{name}' in Payments:Providers.");
            }
        }

        void Add<TProvider, TSettings>(string name, Func<ProviderConfig, TSettings> read) where TProvider : class, IPaymentProvider where TSettings : class, IProviderSettings
        {
            var settings = read(new ProviderConfig(config, name));
            if (env.IsProduction() && settings.IsTest) throw new InvalidOperationException($"{name} has test keys or a test address, which would give away free tickets, so it can't run in Production.");
            services.AddSingleton(settings);
            services.AddHttpClient<TProvider>(http => http.Timeout = TimeSpan.FromSeconds(20));
            services.AddScoped<IPaymentProvider>(sp => sp.GetRequiredService<TProvider>());
        }

        services.AddSingleton<ProviderTokens>();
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
    public IPaymentProvider? FindByCallback(string name) => providers.FirstOrDefault(p => p.CallbackName.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>For payments we already took. They must still work after a provider is removed from checkout, so its settings have to stay.</summary>
    public IPaymentProvider Get(string name) => Find(name) ?? throw new InvalidOperationException($"Payments with {name} exist, but it isn't set up. Add it back to Payments:Providers.");
}
