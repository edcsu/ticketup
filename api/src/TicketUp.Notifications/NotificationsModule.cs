using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Notifications.Handlers;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Notifications;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<NotificationsDbContext>(config, registry, "notifications");
        services.AddScoped<Postbox>();
        services.AddScoped<EventLookup>();
        services.AddSingleton<IMessageSender>(new MockSender(Channel.Email));
        AddSms(services, config);
        services.AddHostedService<MessageWorker>();
        return services;
    }

    /// <summary>Mock unless you pick something else. Mock texts can be read on the development page.</summary>
    private static void AddSms(IServiceCollection services, IConfiguration config)
    {
        var provider = config["Notifications:Sms:Provider"] ?? "Mock";
        if (provider.Equals("Mock", StringComparison.OrdinalIgnoreCase)) services.AddSingleton<IMessageSender>(new MockSender(Channel.Sms));
        else if (provider.Equals("AfricasTalking", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton(AfricasTalkingSettings.Read(config.GetSection("Notifications:Sms:AfricasTalking")));
            services.AddHttpClient(AfricasTalkingSender.HttpName, http => http.Timeout = TimeSpan.FromSeconds(20));
            services.AddSingleton<IMessageSender, AfricasTalkingSender>();
        }
        else throw new InvalidOperationException($"Unknown text message provider '{provider}' in Notifications:Sms:Provider. Use Mock or AfricasTalking.");
    }
}
