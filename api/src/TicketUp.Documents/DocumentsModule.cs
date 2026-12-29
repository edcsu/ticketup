using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Documents.Storage;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Documents;

public static class DocumentsModule
{
    public static IServiceCollection AddDocumentsModule(this IServiceCollection services, IConfiguration config, ModuleRegistry registry)
    {
        services.AddModule<DocumentsDbContext>(config, registry, "documents");

        // Every storage with settings stays available, so files saved before a switch still open.
        services.AddScoped<IFileStorage, DatabaseFileStorage>();
        if (config.GetSection("Storage:S3").Get<S3Settings>() is { Bucket.Length: > 0 } s3) services.AddSingleton<IFileStorage>(_ => new S3FileStorage(s3));
        if (config.GetSection("Storage:Azure").Get<AzureSettings>() is { ConnectionString.Length: > 0 } azure) services.AddSingleton<IFileStorage>(_ => new AzureBlobFileStorage(azure));

        services.AddScoped<FileStorages>();
        services.AddScoped<DocumentStore>();
        services.AddHostedService<FileCleaner>();
        return services;
    }
}
