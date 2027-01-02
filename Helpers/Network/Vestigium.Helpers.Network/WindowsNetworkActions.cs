using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vestigium.Helpers.Network;

internal interface INetworkActionsPlatform
{
    Task<NetworkActionResult> ReleaseDhcpAsync(NetworkAdapter adapter, CancellationToken token);
    Task<NetworkActionResult> RenewDhcpAsync(NetworkAdapter adapter, CancellationToken token);
    Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token);
    Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token);
    Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token);
    NetworkActionSupport GetSupport();
    bool SupportsInProcess(NetworkOperation operation);
}

internal sealed class WindowsNetworkActions : INetworkActionsPlatform
{
    public static readonly WindowsNetworkActions Instance = new();

    public bool SupportsInProcess(NetworkOperation operation) => true;

    public NetworkActionSupport GetSupport()
        => new(true, true, true, true, true);

    public Task<NetworkActionResult> ReleaseDhcpAsync(NetworkAdapter adapter, CancellationToken token)
    {
        if (adapter.Dhcp.IsEnabled == false)
            return Task.FromResult(new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter."));

        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
                return new NetworkActionResult(NetworkActionStatus.NotSupported, adapter.Name, "Windows-only implementation.");
            return InvokeIpDhcp(adapter, release: true);
        }, token);
    }

    public Task<NetworkActionResult> RenewDhcpAsync(NetworkAdapter adapter, CancellationToken token)
    {
        if (adapter.Dhcp.IsEnabled == false)
            return Task.FromResult(new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter."));

        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
                return new NetworkActionResult(NetworkActionStatus.NotSupported, adapter.Name, "Windows-only implementation.");
            return InvokeIpDhcp(adapter, release: false);
        }, token);
    }

    public Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token)
        => Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
                return new NetworkActionResult(NetworkActionStatus.NotSupported, null, "Windows-only implementation.");
            return FlushWindowsDnsCache();
        }, token);

    public Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token)
        => Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
                return new DnsCacheResult(NetworkActionStatus.NotSupported, [], "Windows-only implementation.");
            return ReadWindowsDnsCache();
        }, token);

    public Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token)
        => Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
                return new NetworkActionResult(NetworkActionStatus.NotSupported, null, "Windows-only implementation.");
            return RegisterWindowsDns();
        }, token);

    private static NetworkActionResult InvokeIpDhcp(NetworkAdapter adapter, bool release)
    {
        var ifIndex = adapter.InterfaceIndex ?? 0;
        if (ifIndex <= 0)
            return new NetworkActionResult(NetworkActionStatus.Failed, adapter.Name, "Adapter has no IPv4 interface index.");

        var size = 0;
        GetInterfaceInfo(IntPtr.Zero, ref size);
        if (size <= 0)
            return new NetworkActionResult(NetworkActionStatus.Failed, adapter.Name, "GetInterfaceInfo returned empty buffer.");

        var buf = Marshal.AllocHGlobal(size);
        try
        {
            var err = GetInterfaceInfo(buf, ref size);
            if (err != 0)
                return new NetworkActionResult(NetworkActionStatus.Failed, adapter.Name, $"GetInterfaceInfo failed (Win32 {err}).");

            var count = Marshal.ReadInt32(buf);
            // IP_ADAPTER_INDEX_MAP: uint Index (4 bytes) + wchar[128] Name (256 bytes) = 260 bytes.
            const int entrySize = 260;
            var offset = buf + 4;
            for (var i = 0; i < count; i++)
            {
                var idx = Marshal.ReadInt32(offset);
                if (idx == ifIndex)
                {
                    var rc = release ? IpReleaseAddress(offset) : IpRenewAddress(offset);
                    if (rc == 0)
                        return new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, release ? "DHCP lease released." : "DHCP lease renewed.");
                    if (rc == 5)
                        return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapter.Name, "Administrator rights are required.");
                    return new NetworkActionResult(NetworkActionStatus.Failed, adapter.Name, $"DHCP {(release ? "release" : "renew")} failed (Win32 {rc}).");
                }
                offset += entrySize;
            }

            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "Adapter was not found in IPv4 interface table.");
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [SupportedOSPlatform("windows")]
    private static NetworkActionResult FlushWindowsDnsCache()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\StandardCimv2");
            scope.Connect();
            using var cls = new ManagementClass(scope, new ManagementPath("MSFT_DNSClientCache"), null);
            cls.InvokeMethod("Clear", null, null);
            return new NetworkActionResult(NetworkActionStatus.Succeeded, null, "Windows DNS client cache cleared.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, ex.Message);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, ex.Message);
        }
        catch (Exception)
        {
            if (DnsFlushResolverCache())
                return new NetworkActionResult(NetworkActionStatus.Succeeded, null, "Windows DNS resolver cache cleared.");
            return new NetworkActionResult(NetworkActionStatus.Failed, null, "Failed to clear Windows DNS client cache.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static DnsCacheResult ReadWindowsDnsCache()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\StandardCimv2");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT Entry, Type, TimeToLive, Data FROM MSFT_DNSClientCache"));
            using var results = searcher.Get();
            var rows = new List<DnsCacheEntry>();
            foreach (ManagementBaseObject obj in results)
            {
                var name = obj["Entry"]?.ToString() ?? "";
                var typeCode = obj["Type"] is not null ? Convert.ToUInt16(obj["Type"]) : (ushort)0;
                var ttl = obj["TimeToLive"] is not null ? Convert.ToInt32(obj["TimeToLive"]) : 0;
                var data = obj["Data"]?.ToString() ?? "";
                rows.Add(new DnsCacheEntry(name, MapDnsType(typeCode), ttl, data));
            }
            return new DnsCacheResult(NetworkActionStatus.Succeeded, rows, null);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new DnsCacheResult(NetworkActionStatus.NeedsElevation, [], ex.Message);
        }
        catch (Exception ex)
        {
            return new DnsCacheResult(NetworkActionStatus.Failed, [], ex.Message);
        }
    }

    [SupportedOSPlatform("windows")]
    private static NetworkActionResult RegisterWindowsDns()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\StandardCimv2");
            scope.Connect();
            using var cls = new ManagementClass(scope, new ManagementPath("MSFT_DNSClient"), null);
            cls.InvokeMethod("Register", null, null);
            return new NetworkActionResult(NetworkActionStatus.Succeeded, null, "Dynamic DNS registration requested.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, ex.Message);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, ex.Message);
        }
        catch (Exception ex)
        {
            return new NetworkActionResult(NetworkActionStatus.Failed, null, ex.Message);
        }
    }

    internal static string MapDnsType(ushort type) => type switch
    {
        1 => "A",
        2 => "NS",
        5 => "CNAME",
        6 => "SOA",
        12 => "PTR",
        15 => "MX",
        16 => "TXT",
        28 => "AAAA",
        33 => "SRV",
        _ => type.ToString()
    };

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetInterfaceInfo(IntPtr table, ref int size);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int IpReleaseAddress(IntPtr adapterInfo);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int IpRenewAddress(IntPtr adapterInfo);

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCache();
}
