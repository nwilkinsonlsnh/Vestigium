# Vestigium.Helpers.Network.Elevated

Cross-platform elevated network helper for `Vestigium.Helpers.Network` (1.7.0, depends on `Vestigium.Helpers.Network` 2.9.0; pair 2.9.0 with 1.7.0). Administrator rights do not add Windows UDP remote endpoints or owners to connections that have none.

Runs only the fixed allow-list of privileged network operations in a short-lived elevated helper process (`Vestigium.Helpers.Network.Elevated.Host`) while keeping the host application unprivileged.

## Quick Start

```csharp
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

await using var provider = new ElevatedNetworkProvider(new ElevationOptions
{
    Method = ElevationMethod.Auto,
    IdleTimeout = TimeSpan.FromMinutes(5)
});

using var registration = NetworkElevation.Attach(provider);

var start = await provider.StartAsync(ElevationSessionKind.Interactive);
if (!start.Succeeded)
{
    Console.WriteLine($"Elevation did not start: {start.Status} ({start.Reason})");
    return;
}

// NetworkHelper calls now route privileged operations through the helper.
var connections = NetworkHelper.GetConnections();

await provider.StopAsync();
```

For a single command (`vestigium --enable <tool> ...`), pass `ElevationSessionKind.OneCommand`; the helper exits as soon as that command completes.

## Allow-Listed Operations

| Operation | Description |
|---|---|
| `IcmpEcho` | Raw ICMP echo (vPing) |
| `Trace` | ICMP/UDP/TCP traceroute (vTrace) |
| `PathMtu` | Path MTU discovery (vTrace `--mtu`), forwarding `LimitToAdapterMtu` and `StartWithMaxPayload` within one shared search budget |
| `Pathping` | Combined trace + per-hop loss/latency (vPathPing). Runs up to 1,000 samples per hop with fractional-millisecond `SampleIntervalTicks`, enforces `>= 1 ms` when `SamplesPerHop > 1` (default 100 samples every 10 ms), and returns per-sample details, hop statuses, and phase timings. |
| `IcmpEchoSeries` | Paced, non-blocking echo series to one target (up to 10,000 echoes, at most 1,000/s) with live `IcmpEchoSeriesProgress` frames and timings. Requires Elevated 1.4.0. |
| `GetConnections` | Active TCP/UDP connections with process owners (vNetstat) |
| `ProbeNeighbor` | ARP/NDP neighbor probe when access is refused (vArp) |
| `ReleaseDhcp` | Release DHCP lease for an existing interface (vIpConfig `/release`) |
| `RenewDhcp` | Renew DHCP lease for an existing interface (vIpConfig `/renew`) |
| `FlushDnsCache` | Flush OS DNS resolver cache (vIpConfig `/flushdns`) |
| `GetDnsCache` | Read DNS cache where elevated access is required, e.g. Linux systemd-resolved (vIpConfig `/displaydns`) |
| `RegisterDns` | Dynamic DNS registration (vIpConfig `/registerdns`) |

Route changes, arbitrary commands, file paths, and scripts are never accepted.

## Per-System Elevation

- **Windows**: Starts the windowless helper with `UseShellExecute = true` and `Verb = "runas"` (`requireAdministrator` manifest), triggering UAC. Communicates over a single-instance named pipe whose ACL allows only the launching user's SID and denies network logons, with PID verification on both sides.
- **Linux**: Starts the helper with `/usr/bin/sudo -- <helper> ...` (or `/usr/bin/pkexec` when `ElevationMethod.Pkexec` is selected). Optionally, an administrator may install the helper in a root-owned directory with `sudo setcap cap_net_raw,cap_net_admin+ep <helper>` and configure `ElevationOptions.SetcapHelperDirectory` for promptless socket operations (operations requiring root such as D-Bus actions or other users' process owners report that `sudo` is needed).
- **macOS**: Starts the helper with `/usr/bin/sudo -- <helper> ...`. DHCP release and renewal run `/usr/sbin/ipconfig set <interface> NONE` or `DHCP` with no shell and a verified interface name.

## Security & Lifetime

- **IPC**: Length-prefixed JSON frames (64 KiB max request), one-time 256-bit random token and protocol version check on `Hello`, peer credential verification (`SO_PEERCRED` on Linux, `LOCAL_PEERCRED`/`LOCAL_PEERPID` on macOS, named pipe PID + SID ACL on Windows), and `0700` directory / `0600` socket permissions on Unix.
- **Lifetime**: The helper exits on `StopAsync` (`Shutdown`), on client process exit, after 5 idle minutes in an interactive session, or immediately after a one-command session finishes.
- **Packaging**: Ships six framework-dependent RID helper builds (`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`) under `tools/<rid>/` with embedded debug symbols. Consuming projects automatically copy the needed RID(s) to `elevated/<rid>/`.

## Compatibility

Protocol version remains 1. New `PathMtu` request and result fields added in 1.1.0 are optional and nullable; older 1.0.0 helpers ignore unknown request fields and return readable results with the new fields null. Pairing `Vestigium.Helpers.Network` 2.5.0 with `Vestigium.Helpers.Network.Elevated` 1.3.0 is recommended. `Pathping` in 1.3.0 runs the pipelined path ping of `Vestigium.Helpers.Network` 2.5.0, sends each sampled hop when that hop finishes, and accepts optional `ParallelHops` (`null` means 10), 1 to 30 probes per hop, and sample intervals from 0 ms.

## License

MIT — see `LICENSE.md` in the repository root.

## PR20 (1.5.0)

Runs the path ping of `Vestigium.Helpers.Network` 2.7.0. Sampling of a hop starts when that hop is found. The helper returns the per-hop timings and sample completion times. An older helper returns none of those new fields.
