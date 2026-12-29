namespace TicketUp.Notifications;

/// <summary>One way to deliver messages. Throw if it fails, and it will be tried again.</summary>
internal interface IMessageSender
{
    Channel Channel { get; }

    /// <summary>Mock senders don't deliver anything, so their messages stay readable on the development page.</summary>
    bool IsMock { get; }

    Task SendAsync(Message message, CancellationToken ct);
}

internal sealed class MockSender(Channel channel) : IMessageSender
{
    public Channel Channel => channel;
    public bool IsMock => true;
    public Task SendAsync(Message message, CancellationToken ct) => Task.CompletedTask;
}
