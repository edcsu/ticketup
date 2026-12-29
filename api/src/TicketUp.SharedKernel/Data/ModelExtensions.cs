using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Outbox;

namespace TicketUp.SharedKernel.Data;

public static class ModelExtensions
{
    /// <summary>Adds the outbox, inbox and audit tables to a module's model.</summary>
    public static void AddSharedTables(this ModelBuilder model, string schema, bool ownsAuditTable = false)
    {
        model.HasDefaultSchema(schema);

        model.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox_messages");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Payload).HasColumnType("jsonb");
            b.HasIndex(x => x.NextAttemptAtUtc).HasFilter("processed_at_utc is null and not parked");
        });

        model.Entity<InboxMessage>(b =>
        {
            b.ToTable("inbox_messages");
            b.HasKey(x => new { x.MessageId, x.Handler });
        });

        model.Entity<AuditTrail>(b =>
        {
            // One table for the whole app. Only the Auditing module creates it.
            b.ToTable("audit_trails", "audit", t => { if (!ownsAuditTable) t.ExcludeFromMigrations(); });
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.EntityName).HasMaxLength(100);
            b.Property(x => x.PrimaryKey).HasMaxLength(200);
            b.Property(x => x.OldValues).HasJsonb();
            b.Property(x => x.NewValues).HasJsonb();
            b.Property(x => x.ChangedColumns).HasJsonb();
            b.HasIndex(x => x.DateUtc);
            b.HasIndex(x => new { x.EntityName, x.PrimaryKey });
        });
    }

    /// <summary>Stores a property as Postgres jsonb.</summary>
    public static void HasJsonb<T>(this Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<T> property) where T : class, new()
    {
        property.HasColumnType("jsonb").HasConversion(
            new ValueConverter<T, string>(
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => JsonSerializer.Deserialize<T>(v, JsonSerializerOptions.Default) ?? new T()),
            new ValueComparer<T>(
                (a, b) => JsonSerializer.Serialize(a, JsonSerializerOptions.Default) == JsonSerializer.Serialize(b, JsonSerializerOptions.Default),
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default).GetHashCode(),
                v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonSerializerOptions.Default), JsonSerializerOptions.Default)!));
    }

    /// <summary>Saves every enum as readable text.</summary>
    public static void UseTextEnums(this ModelConfigurationBuilder config)
        => config.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
}

/// <summary>Base for module databases. The Users module can't use it because Identity needs its own base.</summary>
public abstract class ModuleDbContext(DbContextOptions options, string schema) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder config) => config.UseTextEnums();

    protected override void OnModelCreating(ModelBuilder model) => model.AddSharedTables(schema);
}
