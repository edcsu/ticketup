using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TicketUp.Documents.Storage;

namespace TicketUp.Documents;

/// <summary>
/// Keeps the metadata and the bytes in step. They can't be saved together when the bytes live elsewhere,
/// so the metadata always goes first when saving and last when deleting. Whatever goes wrong, we never lose track of a file.
/// </summary>
internal sealed class DocumentStore(DocumentsDbContext db, FileStorages storages, TimeProvider clock, ILogger<DocumentStore> logger)
{
    private static readonly TimeSpan UploadTime = TimeSpan.FromHours(1);
    private static readonly TimeSpan DeleteTime = TimeSpan.FromMinutes(5);

    public async Task<EventDocument> SaveAsync(EventDocument document, byte[] content, CancellationToken ct)
    {
        document.Size = content.Length;
        document.Sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        document.Storage = storages.Current.Name;
        document.StorageKey = $"events/{document.EventId}/{document.Id}";
        document.State = FileState.Saving;
        document.NextCleanupAtUtc = clock.GetUtcNow().UtcDateTime + UploadTime;
        db.Documents.Add(document);
        await db.SaveChangesAsync(ct);

        await storages.Current.SaveAsync(document.StorageKey, content, document.ContentType, ct);
        document.State = FileState.Ready;
        await db.SaveChangesAsync(ct);
        return document;
    }

    public Task<Stream?> OpenAsync(EventDocument document, CancellationToken ct) => storages.Get(document.Storage).OpenReadAsync(document.StorageKey, ct);

    /// <summary>Hides the file at once, then removes the bytes. If the storage is down, the cleaner tries again later.</summary>
    public async Task DeleteAsync(EventDocument document, CancellationToken ct)
    {
        document.State = FileState.Deleting;
        // We remove it ourselves just below. The cleaner waits, or the two of us would clash.
        document.NextCleanupAtUtc = clock.GetUtcNow().UtcDateTime + DeleteTime;
        await db.SaveChangesAsync(ct);
        await RemoveAsync(document, ct);
    }

    public async Task RemoveAsync(EventDocument document, CancellationToken ct)
    {
        try
        {
            await storages.Get(document.Storage).DeleteAsync(document.StorageKey, ct);
            db.Documents.Remove(document);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not delete the bytes of file {DocumentId}. It will be tried again.", document.Id);
            document.State = FileState.Deleting;
            document.NextCleanupAtUtc = clock.GetUtcNow().UtcDateTime + DeleteTime;
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Finishes deletes that failed, and removes uploads that never finished.</summary>
internal sealed class FileCleaner(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock, ILogger<FileCleaner> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromMilliseconds(config.GetValue("Storage:CleanupMilliseconds", 60_000));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<DocumentsDbContext>();
                var now = clock.GetUtcNow().UtcDateTime;
                var due = await db.Documents.Where(d => d.State != FileState.Ready && d.NextCleanupAtUtc <= now).Take(50).ToListAsync(stop);
                var store = scope.ServiceProvider.GetRequiredService<DocumentStore>();
                foreach (var document in due) await store.RemoveAsync(document, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            // Another worker or a user may have just removed the same file. That's fine.
            catch (DbUpdateConcurrencyException) { }
            catch (Exception ex) { logger.LogError(ex, "The file cleaner hit a problem. It will try again."); }

            try { await Task.Delay(pause, stop); }
            catch (OperationCanceledException) { return; }
        }
    }
}
