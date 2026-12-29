namespace TicketUp.Exports;

/// <summary>
/// The zip code behind Excel files makes a few tiny blocking writes, which the web server refuses.
/// This holds those bytes and sends them with the next async write.
/// </summary>
internal sealed class NoBlockingStream(Stream target) : Stream
{
    private readonly MemoryStream _held = new();

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count) => _held.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => _held.Write(buffer);
    public override void Flush() { }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        await SendHeldAsync(ct);
        await target.WriteAsync(buffer, ct);
    }

    public override async Task FlushAsync(CancellationToken ct)
    {
        await SendHeldAsync(ct);
        await target.FlushAsync(ct);
    }

    public override async ValueTask DisposeAsync()
    {
        await SendHeldAsync(default);
        await base.DisposeAsync();
    }

    private async Task SendHeldAsync(CancellationToken ct)
    {
        if (_held.Length == 0) return;
        await target.WriteAsync(_held.GetBuffer().AsMemory(0, (int)_held.Length), ct);
        _held.SetLength(0);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
