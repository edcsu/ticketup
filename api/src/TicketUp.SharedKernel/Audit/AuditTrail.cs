namespace TicketUp.SharedKernel.Audit;

public enum TrailType { Create, Update, Delete, Export }

public class AuditTrail
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? UserId { get; set; }
    public TrailType TrailType { get; set; }
    public DateTime DateUtc { get; set; }
    public required string EntityName { get; set; }
    public string? PrimaryKey { get; set; }
    public Dictionary<string, object?> OldValues { get; set; } = [];
    public Dictionary<string, object?> NewValues { get; set; } = [];
    public List<string> ChangedColumns { get; set; } = [];
}

/// <summary>Keeps a property out of the audit trail completely.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditIgnoreAttribute : Attribute;

/// <summary>Records that a property changed, but only shows its last 3 characters.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditMaskAttribute : Attribute;
