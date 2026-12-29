namespace TicketUp.Documents.Storage;

/// <summary>Somewhere to keep file bytes. Add a new kind of storage by adding one class.</summary>
internal interface IFileStorage
{
    /// <summary>Saved with each file, so we know where to look later.</summary>
    string Name { get; }

    Task SaveAsync(string key, byte[] content, string contentType, CancellationToken ct);

    /// <summary>Returns null if the file isn't there. The caller closes the stream.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct);

    /// <summary>Does nothing if the file is already gone.</summary>
    Task DeleteAsync(string key, CancellationToken ct);
}

internal sealed class FileStorages(IEnumerable<IFileStorage> all, Microsoft.Extensions.Configuration.IConfiguration config)
{
    /// <summary>Where new files go.</summary>
    public IFileStorage Current => Get(config["Storage:Provider"] ?? DatabaseFileStorage.StorageName);

    public IFileStorage Get(string name) => all.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"File storage '{name}' isn't set up. Check the Storage settings.");
}
