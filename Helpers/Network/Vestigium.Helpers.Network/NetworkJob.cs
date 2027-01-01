namespace Vestigium.Helpers.Network;

public enum NetworkJobStatus
{
    Pending,
    Running,
    Success,
    Failed,
    Cancelled,
    TimedOut
}

public sealed class NetworkProgress
{
    public string JobId { get; init; } = "";
    public string Phase { get; set; } = "Pending";
    public int Sent { get; set; }
    public int Received { get; set; }
    public int Sequence { get; set; }
    public string? LastStatus { get; set; }
    public long? LastRoundtripMs { get; set; }
}

public sealed class NetworkJob<TResult>
{
    private readonly Func<CancellationToken, IProgress<NetworkProgress>?, Task<TResult>> _run;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _progressGate = new();
    private int _started;

    internal NetworkJob(
        string jobId,
        string kind,
        Func<CancellationToken, IProgress<NetworkProgress>?, Task<TResult>> run)
    {
        JobId = jobId;
        Kind = kind;
        Progress = new NetworkProgress { JobId = jobId };
        _run = run;
    }

    public string JobId { get; }
    public string Kind { get; }
    public NetworkProgress Progress { get; }
    public event EventHandler<NetworkProgress>? ProgressChanged;

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async Task<TResult> RunAsync(CancellationToken cancellation = default)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            throw new InvalidOperationException("This NetworkJob has already been started.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _cts.Token);
        var progress = new SyncProgress(ApplyProgress);
        return await _run(linked.Token, progress).ConfigureAwait(false);
    }

    private void ApplyProgress(NetworkProgress p)
    {
        // Copy the reported values before any later report can change them.
        // Deliver on the reporting thread, one callback at a time, so a callback
        // has finished before RunAsync returns and concurrent reports cannot
        // overwrite the object a handler is reading.
        var snapshot = new NetworkProgress
        {
            JobId = string.IsNullOrEmpty(p.JobId) ? JobId : p.JobId,
            Phase = p.Phase,
            Sent = p.Sent,
            Received = p.Received,
            Sequence = p.Sequence,
            LastStatus = p.LastStatus,
            LastRoundtripMs = p.LastRoundtripMs
        };
        lock (_progressGate)
        {
            Progress.Phase = snapshot.Phase;
            Progress.Sent = snapshot.Sent;
            Progress.Received = snapshot.Received;
            Progress.Sequence = snapshot.Sequence;
            Progress.LastStatus = snapshot.LastStatus;
            Progress.LastRoundtripMs = snapshot.LastRoundtripMs;
            ProgressChanged?.Invoke(this, snapshot);
        }
    }

    private sealed class SyncProgress : IProgress<NetworkProgress>
    {
        private readonly Action<NetworkProgress> _handler;

        public SyncProgress(Action<NetworkProgress> handler) => _handler = handler;

        public void Report(NetworkProgress value) => _handler(value);
    }
}
