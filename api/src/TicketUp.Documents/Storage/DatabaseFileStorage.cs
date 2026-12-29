using Microsoft.EntityFrameworkCore;

namespace TicketUp.Documents.Storage;

internal sealed class DatabaseFileStorage(DocumentsDbContext db) : IFileStorage
{
    public const string StorageName = "Database";
    public string Name => StorageName;

    public async Task SaveAsync(string key, byte[] content, string contentType, CancellationToken ct)
    {
        db.Files.Add(new StoredFile { Key = key, Content = content });
        await db.SaveChangesAsync(ct);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        var content = await db.Files.Where(f => f.Key == key).Select(f => f.Content).FirstOrDefaultAsync(ct);
        return content is null ? null : new MemoryStream(content, writable: false);
    }

    public Task DeleteAsync(string key, CancellationToken ct) => db.Files.Where(f => f.Key == key).ExecuteDeleteAsync(ct);
}
