using MediatR;

namespace TicketUp.SharedKernel;

/// <summary>Something that happened in one module that others may care about.</summary>
public abstract record IntegrationEvent : INotification
{
    public Guid MessageId { get; init; } = Guid.CreateVersion7();
}

/// <summary>Marks events that hold secrets, like reset links. Their stored copy is wiped once sent.</summary>
public interface ISensitiveEvent;
