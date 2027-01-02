using System.Text.Json;

namespace Vestigium.Helpers.Network.Elevated;

internal sealed class OperationDispatcher(bool capabilitiesOnly = false)
{
    public bool CapabilitiesOnly { get; } = capabilitiesOnly;

    public async Task<JsonElement> DispatchAsync(
        NetworkOperation operation,
        JsonElement? payload,
        Func<string, JsonElement, Task> sendProgress,
        CancellationToken cancellationToken)
    {
        if (!RequestValidator.AllowedOperations.Contains(operation))
            throw new ElevationException("UnknownOperation", $"Operation '{operation}' is not on the allow-list.");

        if (CapabilitiesOnly && !RequestValidator.SocketOnlyOperations.Contains(operation))
            throw new ElevationException("NeedsSudo", $"Operation '{operation}' requires root rights via sudo; setcap covers socket operations only.");

        switch (operation)
        {
            case NetworkOperation.IcmpEcho:
            {
                var req = ElevationFrame.DeserializePayload<IcmpEchoElevationRequest>(payload);
                if (RequestValidator.ValidateIcmpEcho(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var opts = new IcmpEchoOptions
                {
                    Count = req.Count,
                    Timeout = TimeSpan.FromMilliseconds(req.TimeoutMs),
                    Interval = TimeSpan.FromMilliseconds(req.IntervalMs),
                    BufferSize = req.BufferSize,
                    Ttl = req.Ttl,
                    DontFragment = req.DontFragment,
                    MaxDuration = req.MaxDurationMs is { } md ? TimeSpan.FromMilliseconds(md) : null,
                    AllowBurst = req.AllowBurst,
                    InterfaceIndex = req.InterfaceIndex,
                    SourceAddress = req.SourceAddress,
                    Family = req.Family
                };
                var job = NetworkHelper.IcmpEcho(req.Target, opts);
                using var reg = cancellationToken.Register(job.Cancel);
                var result = await job.RunAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.Trace:
            {
                var req = ElevationFrame.DeserializePayload<TraceElevationRequest>(payload);
                if (RequestValidator.ValidateTrace(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var opts = new IcmpTraceOptions
                {
                    MaxHops = req.MaxHops,
                    ProbesPerHop = req.ProbesPerHop,
                    ParallelHops = req.ParallelHops,
                    Timeout = TimeSpan.FromMilliseconds(req.TimeoutMs),
                    BufferSize = req.BufferSize,
                    PreferUdp = req.PreferUdp,
                    Protocol = req.Protocol,
                    TcpPort = req.TcpPort,
                    InterfaceIndex = req.InterfaceIndex,
                    SourceAddress = req.SourceAddress,
                    Family = req.Family,
                    ResolveNames = req.ResolveNames,
                    AllProbes = req.AllProbes,
                    OnHop = hop =>
                    {
                        var hopJson = ElevationFrame.SerializePayload(hop);
                        _ = sendProgress("IcmpTraceHop", hopJson);
                    }
                };
                var job = NetworkHelper.Trace(req.Target, opts);
                using var reg = cancellationToken.Register(job.Cancel);
                var result = await job.RunAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.PathMtu:
            {
                var req = ElevationFrame.DeserializePayload<PathMtuElevationRequest>(payload);
                if (RequestValidator.ValidatePathMtu(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var opts = new PathMtuOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(req.TimeoutMs),
                    MinPayload = req.MinPayload,
                    InterfaceIndex = req.InterfaceIndex,
                    SourceAddress = req.SourceAddress,
                    Family = req.Family,
                    MaxDuration = TimeSpan.FromMilliseconds(req.MaxDurationMs),
                    MaxProbes = req.MaxProbes,
                    LimitToAdapterMtu = req.LimitToAdapterMtu ?? false,
                    StartWithMaxPayload = req.StartWithMaxPayload ?? false
                };
                if (req.HasExplicitMaxPayload)
                    opts.MaxPayload = req.MaxPayload;

                var job = NetworkHelper.PathMtu(req.Target, opts);
                using var reg = cancellationToken.Register(job.Cancel);
                var result = await job.RunAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.Pathping:
            {
                var req = ElevationFrame.DeserializePayload<PathpingElevationRequest>(payload);
                try
                {
                    if (RequestValidator.ValidatePathping(req) is { } err)
                        throw new ElevationException("InvalidInput", err);
                }
                catch (ArgumentOutOfRangeException ex)
                {
                    var clean = ex.Message.Split(" (Parameter ", 2)[0];
                    throw new ElevationException("InvalidInput", clean);
                }

                var progressQueue = new PathpingProgressQueue(sendProgress);
                var opts = new PathpingOptions
                {
                    MaxHops = req.MaxHops,
                    ProbesPerHop = req.ProbesPerHop,
                    SamplesPerHop = req.SamplesPerHop,
                    Timeout = TimeSpan.FromMilliseconds(req.TimeoutMs),
                    SampleInterval = req.SampleIntervalTicks is { } ticks ? TimeSpan.FromTicks(ticks) : TimeSpan.FromMilliseconds(req.SampleIntervalMs),
                    BufferSize = req.BufferSize,
                    PreferUdp = req.PreferUdp,
                    Protocol = req.Protocol,
                    ResolveNames = req.ResolveNames,
                    TcpPort = req.TcpPort,
                    InterfaceIndex = req.InterfaceIndex,
                    SourceAddress = req.SourceAddress,
                    Family = req.Family,
                    MaxDuration = req.MaxDurationMs is { } md ? TimeSpan.FromMilliseconds(md) : null,
                    ParallelHops = req.ParallelHops ?? PathpingOptions.DefaultParallelHops,
                    OnWalkHop = hop => progressQueue.Enqueue("IcmpTraceHop", ElevationFrame.SerializePayload(hop)),
                    OnHopCompleted = hop => progressQueue.Enqueue("PathpingHop", ElevationFrame.SerializePayload(hop))
                };
                var job = NetworkHelper.Pathping(req.Target, opts);
                using var reg = cancellationToken.Register(job.Cancel);
                var result = await job.RunAsync(cancellationToken).ConfigureAwait(false);
                await progressQueue.CompleteAsync().ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.IcmpEchoSeries:
            {
                var req = ElevationFrame.DeserializePayload<IcmpEchoSeriesElevationRequest>(payload);
                if (RequestValidator.ValidateIcmpEchoSeries(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var progressQueue = new IcmpEchoSeriesProgressQueue(sendProgress);
                var opts = new IcmpEchoSeriesOptions
                {
                    Count = req.Count,
                    Interval = TimeSpan.FromTicks(req.IntervalTicks),
                    Timeout = TimeSpan.FromTicks(req.TimeoutTicks),
                    BufferSize = req.BufferSize,
                    Ttl = req.Ttl,
                    DontFragment = req.DontFragment,
                    MaxDuration = req.MaxDurationTicks is { } md ? TimeSpan.FromTicks(md) : null,
                    InterfaceIndex = req.InterfaceIndex,
                    SourceAddress = req.SourceAddress,
                    Family = req.Family,
                    ResolveEach = req.ResolveEach,
                    OnEcho = entry => progressQueue.Enqueue(entry)
                };
                var result = await IcmpEchoSeriesEngine.RunAsync(
                    "elev-series-" + Guid.NewGuid().ToString("N")[..8],
                    req.Target,
                    opts,
                    cancellationToken,
                    progress: null,
                    allowElevationForwarding: false).ConfigureAwait(false);
                await progressQueue.CompleteAsync().ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.GetConnections:
            {
                var req = ElevationFrame.DeserializePayload<GetConnectionsElevationRequest>(payload);
                if (RequestValidator.ValidateGetConnections(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var query = new NetworkConnectionQuery(req.Protocol, req.ListeningOnly, req.EstablishedOnly)
                {
                    Family = req.Family,
                    Port = req.Port,
                    ProcessId = req.ProcessId,
                    ProcessName = req.ProcessName
                };
                var result = NetworkHelper.GetConnections(query);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.ProbeNeighbor:
            {
                var req = ElevationFrame.DeserializePayload<ProbeNeighborElevationRequest>(payload);
                if (RequestValidator.ValidateProbeNeighbor(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var result = await NeighborProbeEngine.ProbeAsync(
                    req.Address,
                    new NeighborProbeOptions { Timeout = TimeSpan.FromMilliseconds(req.TimeoutMs) },
                    cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.ReleaseDhcp:
            {
                var req = ElevationFrame.DeserializePayload<DhcpActionElevationRequest>(payload);
                if (RequestValidator.ValidateDhcpAction(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var result = OperatingSystem.IsMacOS()
                    ? await MacDhcpCommand.ExecuteAsync(req.AdapterName, release: true, cancellationToken).ConfigureAwait(false)
                    : await NetworkHelper.ReleaseDhcpAsync(req.AdapterName, cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.RenewDhcp:
            {
                var req = ElevationFrame.DeserializePayload<DhcpActionElevationRequest>(payload);
                if (RequestValidator.ValidateDhcpAction(req) is { } err)
                    throw new ElevationException("InvalidInput", err);

                var result = OperatingSystem.IsMacOS()
                    ? await MacDhcpCommand.ExecuteAsync(req.AdapterName, release: false, cancellationToken).ConfigureAwait(false)
                    : await NetworkHelper.RenewDhcpAsync(req.AdapterName, cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.FlushDnsCache:
            {
                var result = await NetworkHelper.FlushDnsCacheAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.GetDnsCache:
            {
                var result = await NetworkHelper.GetDnsCacheAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            case NetworkOperation.RegisterDns:
            {
                var result = await NetworkHelper.RegisterDnsAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.SerializePayload(result);
            }

            default:
                throw new ElevationException("UnknownOperation", $"Operation '{operation}' is not supported.");
        }
    }
}

internal sealed class PathpingProgressQueue
{
    private readonly Func<string, JsonElement, Task> _sendProgress;
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;

    public PathpingProgressQueue(Func<string, JsonElement, Task> sendProgress) => _sendProgress = sendProgress;

    public void Enqueue(string type, JsonElement payload)
    {
        lock (_gate)
            _tail = SendAfterAsync(_tail, type, payload);
    }

    public async Task CompleteAsync()
    {
        Task tail;
        lock (_gate)
            tail = _tail;
        await tail.ConfigureAwait(false);
    }

    private async Task SendAfterAsync(Task previous, string type, JsonElement payload)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // A failed progress write does not stop later frames or replace the result.
        }

        try
        {
            await _sendProgress(type, payload).ConfigureAwait(false);
        }
        catch
        {
            // A failed progress write does not replace the path ping result.
        }
    }
}

internal sealed class IcmpEchoSeriesProgressQueue
{
    private readonly Func<string, JsonElement, Task> _sendProgress;
    private readonly object _gate = new();
    private readonly List<IcmpEchoSeriesEntry> _pending = new();
    private Task _drainTask = Task.CompletedTask;
    private bool _draining;

    public IcmpEchoSeriesProgressQueue(Func<string, JsonElement, Task> sendProgress) => _sendProgress = sendProgress;

    public void Enqueue(IcmpEchoSeriesEntry entry)
    {
        lock (_gate)
        {
            _pending.Add(entry);
            if (!_draining)
            {
                _draining = true;
                _drainTask = DrainAsync();
            }
        }
    }

    public async Task CompleteAsync()
    {
        while (true)
        {
            Task task;
            lock (_gate)
            {
                if (!_draining && _pending.Count == 0)
                    return;
                task = _drainTask;
            }
            await task.ConfigureAwait(false);
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            List<IcmpEchoSeriesEntry> batch;
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    _draining = false;
                    return;
                }
                batch = new List<IcmpEchoSeriesEntry>(_pending);
                _pending.Clear();
            }

            try
            {
                var payload = ElevationFrame.SerializePayload(new IcmpEchoSeriesProgress(batch));
                await _sendProgress("IcmpEchoSeriesProgress", payload).ConfigureAwait(false);
            }
            catch
            {
                // A failed progress write does not replace the series result.
            }
        }
    }
}
