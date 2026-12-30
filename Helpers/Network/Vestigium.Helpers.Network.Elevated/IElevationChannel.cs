namespace Vestigium.Helpers.Network.Elevated;

internal interface IElevationChannel : IAsyncDisposable
{
    Task<ElevationMessage?> ReadAsync(int maxBytes, CancellationToken cancellationToken);
    Task WriteAsync(ElevationMessage message, int maxBytes, CancellationToken cancellationToken);
}

internal sealed class StreamElevationChannel(Stream stream, Action? onDispose = null) : IElevationChannel
{
    private readonly Stream _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _disposed;

    public Task<ElevationMessage?> ReadAsync(int maxBytes, CancellationToken cancellationToken)
        => ElevationFrame.ReadAsync(_stream, maxBytes, cancellationToken);

    public async Task WriteAsync(ElevationMessage message, int maxBytes, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ElevationFrame.WriteAsync(_stream, message, maxBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        try { _stream.Dispose(); } catch { }
        try { _writeLock.Dispose(); } catch { }
        try { onDispose?.Invoke(); } catch { }
        return ValueTask.CompletedTask;
    }
}
