namespace Vestigium.Helpers.Network;

/// <summary>Timing and name lookup state for one path ping hop.</summary>
internal sealed class PathpingHopTiming
{
    private readonly object _gate = new();
    private TimeSpan? _discoveryStart;
    private TimeSpan? _discoveryEnd;
    private TimeSpan? _lookupStart;
    private TimeSpan? _lookupEnd;
    private TimeSpan? _samplingStarted;
    private TimeSpan? _samplingEnd;
    private string? _name;
    private bool _lookupFinished;

    public Task<string?>? LookupTask { get; set; }

    public void RecordDiscoveryStart(TimeSpan elapsed)
    {
        lock (_gate)
            _discoveryStart ??= elapsed;
    }

    public void RecordDiscoveryEnd(TimeSpan elapsed)
    {
        lock (_gate)
            _discoveryEnd = elapsed;
    }

    public void RecordLookupStart(TimeSpan elapsed)
    {
        lock (_gate)
            _lookupStart ??= elapsed;
    }

    public void RecordLookupEnd(TimeSpan elapsed, string? name)
    {
        lock (_gate)
        {
            _lookupEnd = elapsed;
            _name = name;
            _lookupFinished = true;
        }
    }

    public void RecordSamplingStarted(TimeSpan elapsed)
    {
        lock (_gate)
            _samplingStarted ??= elapsed;
    }

    public void RecordSamplingEnd(TimeSpan elapsed)
    {
        lock (_gate)
            _samplingEnd = elapsed;
    }

    public string? CompletedName
    {
        get
        {
            lock (_gate)
                return _lookupFinished ? _name : null;
        }
    }

    public TimeSpan? DiscoveryElapsed
    {
        get
        {
            lock (_gate)
                return Diff(_discoveryStart, _discoveryEnd);
        }
    }

    public TimeSpan? LookupElapsed
    {
        get
        {
            lock (_gate)
                return Diff(_lookupStart, _lookupEnd);
        }
    }

    public TimeSpan? SamplingStarted
    {
        get
        {
            lock (_gate)
                return _samplingStarted;
        }
    }

    public TimeSpan? SamplingElapsed
    {
        get
        {
            lock (_gate)
                return Diff(_samplingStarted, _samplingEnd);
        }
    }

    private static TimeSpan? Diff(TimeSpan? start, TimeSpan? end)
    {
        if (start is null || end is null)
            return null;
        var diff = end.Value - start.Value;
        return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
    }
}
