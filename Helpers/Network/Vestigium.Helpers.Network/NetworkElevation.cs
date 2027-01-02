using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network;

public enum NetworkOperation
{
    IcmpEcho,
    Trace,
    PathMtu,
    Pathping,
    GetConnections,
    ProbeNeighbor,
    ReleaseDhcp,
    RenewDhcp,
    FlushDnsCache,
    GetDnsCache,
    RegisterDns,
    IcmpEchoSeries
}

public interface INetworkElevationProvider
{
    bool IsEnabled { get; }
    /// <summary>Operations this provider can forward. This list does not add platform support.</summary>
    IReadOnlySet<NetworkOperation> SupportedOperations { get; }
    Task<TResult> ExecuteAsync<TRequest, TResult>(
        NetworkOperation operation,
        TRequest request,
        Action<object>? onProgress,
        CancellationToken cancellationToken);
}

public sealed record IcmpEchoElevationRequest(
    string Target,
    int Count,
    int TimeoutMs,
    int IntervalMs,
    int BufferSize,
    int Ttl,
    bool DontFragment,
    int? MaxDurationMs,
    bool AllowBurst,
    int InterfaceIndex,
    string? SourceAddress,
    RouteFamily Family);

public sealed record TraceElevationRequest(
    string Target,
    int MaxHops,
    int ProbesPerHop,
    int ParallelHops,
    int TimeoutMs,
    int BufferSize,
    bool PreferUdp,
    ProbeProtocol? Protocol,
    int TcpPort,
    int InterfaceIndex,
    string? SourceAddress,
    RouteFamily Family,
    bool ResolveNames,
    bool AllProbes);

public sealed record PathMtuElevationRequest(
    string Target,
    int TimeoutMs,
    int MinPayload,
    int MaxPayload,
    bool HasExplicitMaxPayload,
    int InterfaceIndex,
    string? SourceAddress,
    RouteFamily Family,
    int MaxDurationMs,
    int MaxProbes)
{
    /// <summary>When <c>true</c>, caps the path MTU search at the outgoing adapter's MTU.</summary>
    public bool? LimitToAdapterMtu { get; init; }

    /// <summary>When <c>true</c>, probes the effective maximum payload first.</summary>
    public bool? StartWithMaxPayload { get; init; }
}

public sealed record PathpingElevationRequest(
    string Target,
    int MaxHops,
    int ProbesPerHop,
    int SamplesPerHop,
    int TimeoutMs,
    int SampleIntervalMs,
    int BufferSize,
    bool PreferUdp,
    ProbeProtocol? Protocol,
    bool ResolveNames,
    int TcpPort,
    int InterfaceIndex,
    string? SourceAddress,
    RouteFamily Family,
    int? MaxDurationMs)
{
    /// <summary>Number of hops discovered and sampled at the same time. <c>null</c> means the default, 10.</summary>
    public int? ParallelHops { get; init; }

    /// <summary>Exact sample interval in <see cref="TimeSpan"/> ticks. When present, helper 1.4.0 uses this instead of <c>SampleIntervalMs</c>.</summary>
    public long? SampleIntervalTicks { get; init; }
}

public sealed record IcmpEchoSeriesElevationRequest(
    string Target,
    int Count,
    long IntervalTicks,
    long TimeoutTicks,
    int BufferSize,
    int Ttl,
    bool DontFragment,
    long? MaxDurationTicks,
    int InterfaceIndex,
    string? SourceAddress,
    RouteFamily Family,
    bool ResolveEach);

public sealed record IcmpEchoSeriesProgress(
    IReadOnlyList<IcmpEchoSeriesEntry> Echos);

public sealed record GetConnectionsElevationRequest(
    TransportProtocol? Protocol,
    bool ListeningOnly,
    bool EstablishedOnly,
    RouteFamily Family,
    int? Port,
    int? ProcessId,
    string? ProcessName);

public sealed record ProbeNeighborElevationRequest(
    string Address,
    int TimeoutMs);

public sealed record DhcpActionElevationRequest(
    string AdapterName);

public sealed record EmptyElevationRequest();

internal enum ElevationRoute
{
    RunInProcess,
    UseProvider,
    BlockedDisabled
}

public static class NetworkElevation
{
    private static readonly object Gate = new();
    private static INetworkElevationProvider? _current;

    public static INetworkElevationProvider? Current
    {
        get
        {
            lock (Gate)
                return _current;
        }
    }

    public static IDisposable Attach(INetworkElevationProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        INetworkElevationProvider? previous;
        lock (Gate)
        {
            previous = _current;
            _current = provider;
        }

        return new Registration(provider, previous);
    }

    internal static ElevationRoute Route(NetworkOperation operation, bool supportedInProcess = true)
    {
        var provider = Current;
        if (provider is null)
            return ElevationRoute.RunInProcess;

        if (!provider.IsEnabled)
            return ElevationRoute.BlockedDisabled;

        // R-78: When enabled, run in-process if IsElevated and the library supports it;
        // otherwise route through the provider (e.g. macOS DHCP release is served by provider even when root).
        if ((ElevatedOverride.Value ?? IsProcessElevated()) && supportedInProcess)
            return ElevationRoute.RunInProcess;

        if (provider.SupportedOperations.Contains(operation))
            return ElevationRoute.UseProvider;

        return supportedInProcess ? ElevationRoute.RunInProcess : ElevationRoute.BlockedDisabled;
    }

    private static readonly AsyncLocal<bool?> ElevatedOverride = new();

    /// <summary>
    /// Test-only override so elevation routing can be tested as a normal user on an elevated process.
    /// It follows the async flow of the caller. Disposing restores the previous value.
    /// </summary>
    internal static IDisposable UseElevationForTests(bool elevated)
    {
        var previous = ElevatedOverride.Value;
        ElevatedOverride.Value = elevated;
        return new ElevationOverrideScope(previous);
    }

    private sealed class ElevationOverrideScope(bool? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            ElevatedOverride.Value = previous;
        }
    }

    internal static bool IsProcessElevated()
    {
        if (OperatingSystem.IsWindows())
            return IsWindowsElevated();
        if (OperatingSystem.IsLinux())
            return LinuxGetEuid() == 0;
        if (OperatingSystem.IsMacOS())
            return MacGetEuid() == 0;
        return false;
    }

    private static bool IsWindowsElevated()
    {
        const uint tokenQuery = 0x0008;
        const int tokenElevationClass = 20;
        if (!OpenProcessToken(GetCurrentProcess(), tokenQuery, out var token))
            return false;
        try
        {
            var elevation = 0;
            if (!GetTokenInformation(token, tokenElevationClass, out elevation, sizeof(int), out _))
                return false;
            return elevation != 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private sealed class Registration(INetworkElevationProvider installed, INetworkElevationProvider? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            lock (Gate)
            {
                if (ReferenceEquals(_current, installed))
                    _current = previous;
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, out int tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint LinuxGetEuid();

    [DllImport("libSystem.B.dylib", EntryPoint = "geteuid")]
    private static extern uint MacGetEuid();
}
