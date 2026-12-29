using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Documents;

/// <summary>Who can download a file. Covers are public and always use Everyone.</summary>
public enum Visibility { OrganizerOnly, TicketHolders, Everyone }

/// <summary>Saving means the bytes may not be there yet. Deleting means they may still be there.</summary>
internal enum FileState { Saving, Ready, Deleting }

internal sealed class EventDocument : Entity
{
    public Guid EventId { get; set; }
    public bool IsCover { get; set; }
    public required string Name { get; set; }
    public required string ContentType { get; set; }
    public long Size { get; set; }
    public required string Sha256 { get; set; }
    public Visibility Visibility { get; set; }
    public Guid UploadedById { get; set; }

    /// <summary>Where the bytes are. Old files keep working after you switch storage.</summary>
    public required string Storage { get; set; }
    public required string StorageKey { get; set; }
    public FileState State { get; set; }

    [AuditIgnore]
    public DateTime NextCleanupAtUtc { get; set; }
}

/// <summary>File bytes for the database storage. In their own table, so listing files never loads them.</summary>
internal sealed class StoredFile
{
    public required string Key { get; set; }
    public required byte[] Content { get; set; }
}

internal sealed class DocumentsDbContext(DbContextOptions<DocumentsDbContext> options) : ModuleDbContext(options, "documents")
{
    public DbSet<EventDocument> Documents => Set<EventDocument>();
    public DbSet<StoredFile> Files => Set<StoredFile>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<EventDocument>(b =>
        {
            b.ToTable("documents");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.ContentType).HasMaxLength(100);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.Property(x => x.Storage).HasMaxLength(20);
            b.Property(x => x.StorageKey).HasMaxLength(200);
            b.HasIndex(x => x.EventId);
            b.HasIndex(x => x.NextCleanupAtUtc).HasFilter("state <> 'Ready'");
        });
        model.Entity<StoredFile>(b =>
        {
            b.ToTable("stored_files");
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).HasMaxLength(200);
        });
    }
}
