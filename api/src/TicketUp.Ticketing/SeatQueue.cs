namespace TicketUp.Ticketing;

/// <summary>
/// Makes people wait their turn in memory, before they take a database connection.
/// Without this, a rush on one event could use up every connection while waiting for the lock,
/// and the person holding the lock would have none left to finish with.
/// Each event always uses the same gate, so at most 16 seat changes run at once.
/// </summary>
internal sealed class SeatQueue
{
    private readonly SemaphoreSlim[] _gates = [.. Enumerable.Range(0, 16).Select(_ => new SemaphoreSlim(1, 1))];

    public async Task<SemaphoreSlim> EnterAsync(Guid eventId, CancellationToken ct)
    {
        var gate = _gates[(uint)eventId.GetHashCode() % _gates.Length];
        await gate.WaitAsync(ct);
        return gate;
    }
}
