namespace TicketUp.SharedKernel.Outbox;

public class OutboxMessage
{
    public Guid Id { get; set; }
    public required string Type { get; set; }
    public required string Payload { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }

    /// <summary>True once we gave up. Someone needs to look at it.</summary>
    public bool Parked { get; set; }
}

/// <summary>Remembers which handler already dealt with which event, so repeats do nothing.</summary>
public class InboxMessage
{
    public Guid MessageId { get; set; }
    public required string Handler { get; set; }
    public DateTime ProcessedAtUtc { get; set; }
}
