namespace TicketUp.SharedKernel;

/// <summary>Rows we want a "who and when" on, plus a full audit trail.</summary>
public interface IAuditableEntity
{
    DateTime CreatedAtUtc { get; set; }
    DateTime? UpdatedAtUtc { get; set; }
    string CreatedBy { get; set; }
    string? UpdatedBy { get; set; }
}

public interface IRaiseEvents
{
    IReadOnlyCollection<IntegrationEvent> PendingEvents { get; }
    void ClearEvents();
}

/// <summary>Base for most tables: an id, audit columns, and events to send after saving.</summary>
public abstract class Entity : IAuditableEntity, IRaiseEvents
{
    private readonly List<IntegrationEvent> _events = [];

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? UpdatedBy { get; set; }

    IReadOnlyCollection<IntegrationEvent> IRaiseEvents.PendingEvents => _events;
    void IRaiseEvents.ClearEvents() => _events.Clear();

    /// <summary>Queues an event. It is stored in the outbox in the same save as this row.</summary>
    public void Raise(IntegrationEvent e) => _events.Add(e);
}
