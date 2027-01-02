using System.Net;
using System.Net.NetworkInformation;

namespace Vestigium.Helpers.Network.Elevated;

internal static class RequestValidator
{
    public static readonly IReadOnlySet<NetworkOperation> AllowedOperations = new HashSet<NetworkOperation>
    {
        NetworkOperation.IcmpEcho,
        NetworkOperation.Trace,
        NetworkOperation.PathMtu,
        NetworkOperation.Pathping,
        NetworkOperation.GetConnections,
        NetworkOperation.ProbeNeighbor,
        NetworkOperation.ReleaseDhcp,
        NetworkOperation.RenewDhcp,
        NetworkOperation.FlushDnsCache,
        NetworkOperation.GetDnsCache,
        NetworkOperation.RegisterDns,
        NetworkOperation.IcmpEchoSeries
    };

    public static readonly IReadOnlySet<NetworkOperation> SocketOnlyOperations = new HashSet<NetworkOperation>
    {
        NetworkOperation.IcmpEcho,
        NetworkOperation.Trace,
        NetworkOperation.PathMtu,
        NetworkOperation.Pathping,
        NetworkOperation.ProbeNeighbor,
        NetworkOperation.IcmpEchoSeries
    };

    public static bool TryParseOperation(string? name, out NetworkOperation operation)
    {
        operation = default;
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (!Enum.TryParse<NetworkOperation>(name, ignoreCase: false, out var parsed))
            return false;

        if (!AllowedOperations.Contains(parsed))
            return false;

        operation = parsed;
        return true;
    }

    public static string? ValidateTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return "Target is required.";
        if (target.Length > 255)
            return "Target exceeds 255 characters.";

        foreach (var ch in target)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '/' or '\\' or ';' or '&' or '|' or '`' or '$')
                return "Target contains disallowed characters.";
        }

        if (IPAddress.TryParse(target, out _))
            return null;

        if (Uri.CheckHostName(target) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return null;

        return "Target must be a valid IP address or host name.";
    }

    public static string? ValidateSourceAddress(string? sourceAddress)
    {
        if (string.IsNullOrEmpty(sourceAddress))
            return null;
        return IPAddress.TryParse(sourceAddress, out _)
            ? null
            : "SourceAddress must be a valid IP address.";
    }

    public static string? ValidateIcmpEcho(IcmpEchoElevationRequest req)
    {
        if (ValidateTarget(req.Target) is { } targetErr) return targetErr;
        if (ValidateSourceAddress(req.SourceAddress) is { } srcErr) return srcErr;
        if (!Enum.IsDefined(req.Family)) return "Invalid address family.";
        if (req.InterfaceIndex < 0) return "InterfaceIndex must be non-negative.";
        if (req.Count < 0 || req.Count > 10_000) return "Count must be between 0 and 10000.";
        if (req.Count == 0 && (req.MaxDurationMs is null || req.MaxDurationMs <= 0))
            return "Continuous echo (Count=0) requires a positive MaxDurationMs.";
        if (req.TimeoutMs < IcmpEchoOptions.MinTimeoutMs || req.TimeoutMs > IcmpEchoOptions.MaxTimeoutMs)
            return $"TimeoutMs must be between {IcmpEchoOptions.MinTimeoutMs} and {IcmpEchoOptions.MaxTimeoutMs}.";
        if (req.IntervalMs < 0 || req.IntervalMs > 60_000)
            return "IntervalMs must be between 0 and 60000.";
        if (req.BufferSize < IcmpEchoOptions.MinBufferSize || req.BufferSize > IcmpEchoOptions.MaxBufferSize)
            return $"BufferSize must be between {IcmpEchoOptions.MinBufferSize} and {IcmpEchoOptions.MaxBufferSize}.";
        if (req.Ttl < 1 || req.Ttl > 255)
            return "Ttl must be between 1 and 255.";
        if (req.MaxDurationMs is { } maxDur && (maxDur < 100 || maxDur > (int)IcmpEchoOptions.MaxJobDuration.TotalMilliseconds))
            return "MaxDurationMs is out of range.";
        return null;
    }

    public static string? ValidateTrace(TraceElevationRequest req)
    {
        if (ValidateTarget(req.Target) is { } targetErr) return targetErr;
        if (ValidateSourceAddress(req.SourceAddress) is { } srcErr) return srcErr;
        if (!Enum.IsDefined(req.Family)) return "Invalid address family.";
        if (req.Protocol is { } proto && !Enum.IsDefined(proto)) return "Invalid probe protocol.";
        if (req.InterfaceIndex < 0) return "InterfaceIndex must be non-negative.";
        if (req.MaxHops < 1 || req.MaxHops > 255) return "MaxHops must be between 1 and 255.";
        if (req.ProbesPerHop < 1 || req.ProbesPerHop > 20) return "ProbesPerHop must be between 1 and 20.";
        if (req.ParallelHops < 1 || req.ParallelHops > 32) return "ParallelHops must be between 1 and 32.";
        if (req.TimeoutMs < IcmpEchoOptions.MinTimeoutMs || req.TimeoutMs > IcmpEchoOptions.MaxTimeoutMs)
            return $"TimeoutMs must be between {IcmpEchoOptions.MinTimeoutMs} and {IcmpEchoOptions.MaxTimeoutMs}.";
        if (req.BufferSize < IcmpEchoOptions.MinBufferSize || req.BufferSize > IcmpEchoOptions.MaxBufferSize)
            return $"BufferSize must be between {IcmpEchoOptions.MinBufferSize} and {IcmpEchoOptions.MaxBufferSize}.";
        if (req.TcpPort < 1 || req.TcpPort > 65535) return "TcpPort must be between 1 and 65535.";
        return null;
    }

    public static string? ValidatePathMtu(PathMtuElevationRequest req)
    {
        if (ValidateTarget(req.Target) is { } targetErr) return targetErr;
        if (ValidateSourceAddress(req.SourceAddress) is { } srcErr) return srcErr;
        if (!Enum.IsDefined(req.Family)) return "Invalid address family.";
        if (req.InterfaceIndex < 0) return "InterfaceIndex must be non-negative.";
        if (req.TimeoutMs < IcmpEchoOptions.MinTimeoutMs || req.TimeoutMs > IcmpEchoOptions.MaxTimeoutMs)
            return $"TimeoutMs must be between {IcmpEchoOptions.MinTimeoutMs} and {IcmpEchoOptions.MaxTimeoutMs}.";
        if (req.MinPayload < IcmpEchoOptions.MinBufferSize || req.MinPayload > IcmpEchoOptions.MaxBufferSize)
            return $"MinPayload must be between {IcmpEchoOptions.MinBufferSize} and {IcmpEchoOptions.MaxBufferSize}.";
        if (req.MaxPayload < req.MinPayload || req.MaxPayload > IcmpEchoOptions.MaxBufferSize)
            return $"MaxPayload must be between MinPayload and {IcmpEchoOptions.MaxBufferSize}.";
        if (req.MaxDurationMs < 100 || req.MaxDurationMs > 600_000)
            return "MaxDurationMs must be between 100 and 600000.";
        if (req.MaxProbes < 1 || req.MaxProbes > 256)
            return "MaxProbes must be between 1 and 256.";
        return null;
    }

    public static string? ValidatePathping(PathpingElevationRequest req)
    {
        if (ValidateTarget(req.Target) is { } targetErr) return targetErr;
        if (ValidateSourceAddress(req.SourceAddress) is { } srcErr) return srcErr;
        if (!Enum.IsDefined(req.Family)) return "Invalid address family.";
        if (req.Protocol is { } proto && !Enum.IsDefined(proto)) return "Invalid probe protocol.";
        if (req.InterfaceIndex < 0) return "InterfaceIndex must be non-negative.";
        if (req.MaxHops < 1 || req.MaxHops > 255) return "MaxHops must be between 1 and 255.";
        if (req.ProbesPerHop < 1 || req.ProbesPerHop > 30) return "ProbesPerHop must be between 1 and 30.";
        if (req.SamplesPerHop < PathpingOptions.MinSamplesPerHop || req.SamplesPerHop > PathpingOptions.MaxSamplesPerHop)
            return $"SamplesPerHop must be between {PathpingOptions.MinSamplesPerHop} and {PathpingOptions.MaxSamplesPerHop}.";
        if (req.TimeoutMs < IcmpEchoOptions.MinTimeoutMs || req.TimeoutMs > IcmpEchoOptions.MaxTimeoutMs)
            return $"TimeoutMs must be between {IcmpEchoOptions.MinTimeoutMs} and {IcmpEchoOptions.MaxTimeoutMs}.";
        if (req.SampleIntervalMs < 0 || req.SampleIntervalMs > 60_000)
            return "SampleIntervalMs must be between 0 and 60000.";
        const long maxIntervalTicks = 60_000L * TimeSpan.TicksPerMillisecond;
        if (req.SampleIntervalTicks is { } ticks && (ticks < 0 || ticks > maxIntervalTicks))
            return "SampleIntervalTicks must be between 0 and 600000000.";
        var effectiveIntervalTicks = req.SampleIntervalTicks ?? (req.SampleIntervalMs * TimeSpan.TicksPerMillisecond);
        if (req.SamplesPerHop > 1 && effectiveIntervalTicks < PathpingOptions.MinSampleInterval.Ticks)
            throw new ArgumentOutOfRangeException(nameof(PathpingOptions.SampleInterval), PathpingEngine.MinSampleIntervalMessage);
        if (req.ParallelHops is { } parallel && (parallel < PathpingOptions.MinParallelHops || parallel > PathpingOptions.MaxParallelHops))
            return $"ParallelHops must be between {PathpingOptions.MinParallelHops} and {PathpingOptions.MaxParallelHops}.";
        if (req.BufferSize < IcmpEchoOptions.MinBufferSize || req.BufferSize > IcmpEchoOptions.MaxBufferSize)
            return $"BufferSize must be between {IcmpEchoOptions.MinBufferSize} and {IcmpEchoOptions.MaxBufferSize}.";
        if (req.TcpPort < 1 || req.TcpPort > 65535) return "TcpPort must be between 1 and 65535.";
        if (req.MaxDurationMs is { } maxDur && (maxDur < 100 || maxDur > (int)IcmpEchoOptions.MaxJobDuration.TotalMilliseconds))
            return "MaxDurationMs is out of range.";
        return null;
    }

    public static string? ValidateIcmpEchoSeries(IcmpEchoSeriesElevationRequest req)
    {
        if (ValidateTarget(req.Target) is { } targetErr) return targetErr;
        if (ValidateSourceAddress(req.SourceAddress) is { } srcErr) return srcErr;
        if (!Enum.IsDefined(req.Family)) return "Invalid address family.";
        if (req.InterfaceIndex < 0) return "InterfaceIndex must be non-negative.";
        if (req.Count < 1 || req.Count > IcmpEchoSeriesOptions.MaxCount)
            return $"Count must be between 1 and {IcmpEchoSeriesOptions.MaxCount}.";
        var minTimeoutTicks = IcmpEchoOptions.MinTimeoutMs * TimeSpan.TicksPerMillisecond;
        var maxTimeoutTicks = IcmpEchoOptions.MaxTimeoutMs * TimeSpan.TicksPerMillisecond;
        if (req.TimeoutTicks < minTimeoutTicks || req.TimeoutTicks > maxTimeoutTicks)
            return "Timeout must be between 10 ms and 60 s.";
        if (req.IntervalTicks < 0)
            return "Interval cannot be negative.";
        if (req.Count > 1 && req.IntervalTicks < IcmpEchoSeriesOptions.MinInterval.Ticks)
            return IcmpEchoSeriesEngine.MinIntervalMessage;
        if ((Int128)req.IntervalTicks * (req.Count - 1) > IcmpEchoOptions.MaxJobDuration.Ticks)
            return "The scheduled series span cannot exceed 24 hours.";
        if (req.BufferSize < IcmpEchoOptions.MinBufferSize || req.BufferSize > IcmpEchoOptions.MaxBufferSize)
            return $"BufferSize must be between {IcmpEchoOptions.MinBufferSize} and {IcmpEchoOptions.MaxBufferSize}.";
        if (req.Ttl < 1 || req.Ttl > 255)
            return "Ttl must be between 1 and 255.";
        if (req.MaxDurationTicks is { } maxDur && (maxDur < 100 * TimeSpan.TicksPerMillisecond || maxDur > IcmpEchoOptions.MaxJobDuration.Ticks))
            return "MaxDurationTicks is out of range.";
        return null;
    }

    public static string? ValidateGetConnections(GetConnectionsElevationRequest req)
    {
        if (req.Protocol is { } proto && !Enum.IsDefined(proto)) return "Invalid transport protocol.";
        if (!Enum.IsDefined(req.Family)) return "Invalid address family.";
        if (req.Port is { } port && (port < 1 || port > 65535)) return "Port must be between 1 and 65535.";
        if (req.ProcessId is { } pid && pid < 0) return "ProcessId must be non-negative.";
        if (req.ProcessName is not null)
        {
            if (req.ProcessName.Length > 260) return "ProcessName exceeds 260 characters.";
            if (req.ProcessName.Any(char.IsControl)) return "ProcessName contains control characters.";
        }
        return null;
    }

    public static string? ValidateProbeNeighbor(ProbeNeighborElevationRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Address) || !IPAddress.TryParse(req.Address, out _))
            return "Address must be a valid IPv4 or IPv6 address.";
        if (req.TimeoutMs < IcmpEchoOptions.MinTimeoutMs || req.TimeoutMs > IcmpEchoOptions.MaxTimeoutMs)
            return $"TimeoutMs must be between {IcmpEchoOptions.MinTimeoutMs} and {IcmpEchoOptions.MaxTimeoutMs}.";
        return null;
    }

    public static string? ValidateDhcpAction(DhcpActionElevationRequest req, Func<IReadOnlyList<string>>? getSystemInterfaceNames = null)
    {
        if (string.IsNullOrWhiteSpace(req.AdapterName))
            return "AdapterName is required.";
        if (req.AdapterName.Length > 256)
            return "AdapterName exceeds 256 characters.";

        foreach (var ch in req.AdapterName)
        {
            if (char.IsControl(ch) || ch is '/' or '\\' or ';' or '&' or '|' or '`' or '$')
                return "AdapterName contains disallowed characters.";
        }

        var existingNames = getSystemInterfaceNames is not null
            ? getSystemInterfaceNames()
            : GetSystemInterfaceNames();

        if (!existingNames.Any(n => string.Equals(n, req.AdapterName, StringComparison.OrdinalIgnoreCase)))
            return $"Adapter '{req.AdapterName}' does not exist on this machine.";

        return null;
    }

    public static IReadOnlyList<string> GetSystemInterfaceNames()
    {
        var names = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!string.IsNullOrWhiteSpace(nic.Name))
                names.Add(nic.Name);
        }
        return names;
    }
}
