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
        services.AddSingleton<IMessageSender>(new MockSender(Channel.Sms));
        services.AddHostedService<MessageWorker>();
        return services;
    }
}
