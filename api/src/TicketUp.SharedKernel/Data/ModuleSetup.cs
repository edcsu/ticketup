using System.Reflection;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Outbox;

namespace TicketUp.SharedKernel.Data;

/// <summary>Collects what each module brings, so the host can wire it all up once.</summary>
public sealed class ModuleRegistry
{
    public List<Assembly> Assemblies { get; } = [];
    public List<Type> DbContexts { get; } = [];
}

public static class ModuleSetup
{
    /// <summary>Registers a module's database, its outbox worker and its assembly.</summary>
    public static IServiceCollection AddModule<TContext>(
        this IServiceCollection services, IConfiguration config, ModuleRegistry registry, string schema) where TContext : DbContext
    {
        registry.Assemblies.Add(typeof(TContext).Assembly);
        registry.DbContexts.Add(typeof(TContext));

        services.AddDbContext<TContext>((sp, options) => options
            .UseNpgsql(config.GetConnectionString("Database"), npgsql => npgsql
                .MigrationsHistoryTable("__migrations", schema)
                .MigrationsAssembly(typeof(TContext).Assembly.GetName().Name))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(sp.GetRequiredService<AuditInterceptor>(), sp.GetRequiredService<OutboxInterceptor>()));

        services.AddHostedService<OutboxWorker<TContext>>();
        return services;
    }

    /// <summary>Call once, after every module has been added.</summary>
    public static IServiceCollection AddSharedKernel(this IServiceCollection services, ModuleRegistry registry)
    {
        services.AddScoped<AuditInterceptor>();
        services.AddScoped<OutboxInterceptor>();
        services.AddSingleton<LocalTime>();
        services.AddSingleton(new EventTypes(registry.Assemblies
            .SelectMany(a => a.GetReferencedAssemblies().Where(n => n.Name!.StartsWith("TicketUp.")).Select(Assembly.Load).Append(a))
            .Distinct()));

        services.AddMediatR(mediatr =>
        {
            mediatr.RegisterServicesFromAssemblies([.. registry.Assemblies]);
            mediatr.NotificationPublisher = new RunAllPublisher();
            mediatr.AddOpenBehavior(typeof(LoggingBehavior<,>));
            mediatr.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblies(registry.Assemblies, includeInternalTypes: true);
        return services;
    }

    public static async Task MigrateAllAsync(this IServiceProvider services, ModuleRegistry registry, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        foreach (var type in registry.DbContexts)
            await ((DbContext)scope.ServiceProvider.GetRequiredService(type)).Database.MigrateAsync(ct);
    }
}
