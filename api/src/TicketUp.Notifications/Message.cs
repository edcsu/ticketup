namespace TicketUp.Notifications;

public enum Channel { Email, Sms }
public enum MessageStatus { Pending, Sent, Failed }

/// <summary>One email or text to send. Not audited, because messages can hold private links.</summary>
internal sealed class Message
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Channel Channel { get; set; }
    public required string To { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }

    /// <summary>True if the body holds a secret link. A real sender wipes it once sent.</summary>
    public bool Sensitive { get; set; }

    public MessageStatus Status { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
}
