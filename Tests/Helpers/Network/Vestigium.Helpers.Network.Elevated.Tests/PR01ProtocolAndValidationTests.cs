using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR01ProtocolAndValidationTests
{
    [Fact]
    public void PR01_U01_Project_files_and_solution_match_R01_to_R05()
    {
        var root = TestRepoPaths.FindRepoRoot();

        var elevCsproj = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj"));
        var hostCsproj = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "Vestigium.Helpers.Network.Elevated.Host.csproj"));
        var netCsproj = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj"));
        var testCsproj = File.ReadAllText(Path.Combine(root, "Tests", "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Tests", "Vestigium.Helpers.Network.Elevated.Tests.csproj"));
        var slnx = File.ReadAllText(Path.Combine(root, "Vestigium.slnx"));

        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", elevCsproj);
        Assert.Contains("<IsPackable>true</IsPackable>", elevCsproj);
        Assert.Contains("<Version>1.7.0</Version>", elevCsproj);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", elevCsproj);
        Assert.Contains("<DebugType>embedded</DebugType>", elevCsproj);
        Assert.Contains("Vestigium.Helpers.Network.csproj", elevCsproj);

        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", hostCsproj);
        Assert.Contains("<IsPackable>false</IsPackable>", hostCsproj);
        Assert.Contains("WinExe", hostCsproj);
        Assert.Contains("app.manifest", hostCsproj);
        Assert.Contains("<DebugType>embedded</DebugType>", hostCsproj);

        Assert.DoesNotContain("Vestigium.Helpers.Network.Elevated.csproj", netCsproj);
        Assert.Contains(@"InternalsVisibleTo Include=""Vestigium.Helpers.Network.Elevated""", netCsproj);
        Assert.Contains(@"InternalsVisibleTo Include=""Vestigium.Helpers.Network.Elevated.Host""", netCsproj);

        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", testCsproj);
        Assert.Contains("xunit", testCsproj);

        Assert.Contains("Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj", slnx);
        Assert.Contains("Helpers/Network/Vestigium.Helpers.Network.Elevated.Host/Vestigium.Helpers.Network.Elevated.Host.csproj", slnx);
        Assert.Contains("Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests/Vestigium.Helpers.Network.Elevated.Tests.csproj", slnx);
    }

    [Fact]
    public async Task PR01_U02_Allow_list_accepts_all_11_operations_and_refuses_unknown()
    {
        var allOps = Enum.GetValues<NetworkOperation>();
        Assert.Equal(12, allOps.Length);

        foreach (var op in allOps)
        {
            Assert.True(RequestValidator.TryParseOperation(op.ToString(), out var parsed));
            Assert.Equal(op, parsed);
        }

        // Route changes and arbitrary operations are refused (R-06, R-11).
        Assert.False(RequestValidator.TryParseOperation("AddRoute", out _));
        Assert.False(RequestValidator.TryParseOperation("RemoveRoute", out _));
        Assert.False(RequestValidator.TryParseOperation("ChangeRoute", out _));
        Assert.False(RequestValidator.TryParseOperation("RunCommand", out _));
        Assert.False(RequestValidator.TryParseOperation("", out _));

        await using var pair = new InMemoryChannelPair();
        var server = new ElevationHostServer(
            pair.Server,
            expectedToken: "tok-1",
            expectedClientPid: Environment.ProcessId,
            idleTimeout: TimeSpan.FromSeconds(10),
            monitorClientPid: false);

        var serverTask = server.RunAsync();

        await pair.Client.WriteAsync(new ElevationMessage
        {
            Kind = ElevationMessageKind.Hello,
            Version = ElevationProtocol.ProtocolVersion,
            Token = "tok-1",
            Pid = Environment.ProcessId
        }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

        var ack = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        Assert.NotNull(ack);
        Assert.True(ack.Accepted);

        await pair.Client.WriteAsync(new ElevationMessage
        {
            Kind = ElevationMessageKind.Request,
            Id = "bad-1",
            Operation = "AddRoute",
            Payload = ElevationFrame.SerializePayload(new EmptyElevationRequest())
        }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

        var err = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        Assert.NotNull(err);
        Assert.Equal(ElevationMessageKind.Error, err.Kind);
        Assert.Equal("bad-1", err.Id);
        Assert.Equal("UnknownOperation", err.Code);

        await pair.Client.WriteAsync(new ElevationMessage { Kind = ElevationMessageKind.Shutdown }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);
        await serverTask;
    }

    [Fact]
    public void PR01_U03_Validator_refuses_out_of_range_and_malformed_inputs()
    {
        // Target validation
        Assert.NotNull(RequestValidator.ValidateTarget(""));
        Assert.NotNull(RequestValidator.ValidateTarget("127.0.0.1; rm -rf /"));
        Assert.NotNull(RequestValidator.ValidateTarget("../etc/passwd"));
        Assert.NotNull(RequestValidator.ValidateTarget(@"a\b"));
        Assert.Null(RequestValidator.ValidateTarget("127.0.0.1"));
        Assert.Null(RequestValidator.ValidateTarget("::1"));
        Assert.Null(RequestValidator.ValidateTarget("example.com"));

        // IcmpEcho limits
        Assert.NotNull(RequestValidator.ValidateIcmpEcho(new IcmpEchoElevationRequest("127.0.0.1", -1, 1000, 100, 32, 64, false, null, false, 0, null, RouteFamily.All)));
        Assert.NotNull(RequestValidator.ValidateIcmpEcho(new IcmpEchoElevationRequest("127.0.0.1", 4, 1, 100, 32, 64, false, null, false, 0, null, RouteFamily.All)));
        Assert.NotNull(RequestValidator.ValidateIcmpEcho(new IcmpEchoElevationRequest("127.0.0.1", 4, 1000, 100, 99999, 64, false, null, false, 0, null, RouteFamily.All)));
        Assert.NotNull(RequestValidator.ValidateIcmpEcho(new IcmpEchoElevationRequest("127.0.0.1", 4, 1000, 100, 32, 0, false, null, false, 0, "not-an-ip", RouteFamily.All)));
        Assert.Null(RequestValidator.ValidateIcmpEcho(new IcmpEchoElevationRequest("127.0.0.1", 4, 1000, 100, 32, 64, false, null, false, 0, null, RouteFamily.All)));

        // Trace limits
        Assert.NotNull(RequestValidator.ValidateTrace(new TraceElevationRequest("127.0.0.1", 0, 3, 1, 1000, 32, false, null, 80, 0, null, RouteFamily.All, false, false)));
        Assert.NotNull(RequestValidator.ValidateTrace(new TraceElevationRequest("127.0.0.1", 30, 3, 1, 1000, 32, false, null, 70000, 0, null, RouteFamily.All, false, false)));
        Assert.Null(RequestValidator.ValidateTrace(new TraceElevationRequest("127.0.0.1", 30, 3, 1, 1000, 32, false, null, 80, 0, null, RouteFamily.All, false, false)));

        // PathMtu limits
        Assert.NotNull(RequestValidator.ValidatePathMtu(new PathMtuElevationRequest("127.0.0.1", 1000, 1500, 1000, true, 0, null, RouteFamily.All, 5000, 32)));
        Assert.Null(RequestValidator.ValidatePathMtu(new PathMtuElevationRequest("127.0.0.1", 1000, 64, 1472, true, 0, null, RouteFamily.All, 5000, 32)));

        // Pathping limits
        Assert.NotNull(RequestValidator.ValidatePathping(new PathpingElevationRequest("127.0.0.1", 30, 3, 1001, 1000, 200, 32, false, null, false, 80, 0, null, RouteFamily.All, null)));
        Assert.Null(RequestValidator.ValidatePathping(new PathpingElevationRequest("127.0.0.1", 30, 3, 10, 1000, 200, 32, false, null, false, 80, 0, null, RouteFamily.All, null)));

        // GetConnections limits
        Assert.NotNull(RequestValidator.ValidateGetConnections(new GetConnectionsElevationRequest(null, false, false, RouteFamily.All, 70000, null, null)));
        Assert.NotNull(RequestValidator.ValidateGetConnections(new GetConnectionsElevationRequest(null, false, false, RouteFamily.All, null, -5, null)));
        Assert.Null(RequestValidator.ValidateGetConnections(new GetConnectionsElevationRequest(TransportProtocol.Tcp, true, false, RouteFamily.All, 443, null, null)));

        // ProbeNeighbor limits
        Assert.NotNull(RequestValidator.ValidateProbeNeighbor(new ProbeNeighborElevationRequest("not-an-ip", 1000)));
        Assert.NotNull(RequestValidator.ValidateProbeNeighbor(new ProbeNeighborElevationRequest("127.0.0.1", 1)));
        Assert.Null(RequestValidator.ValidateProbeNeighbor(new ProbeNeighborElevationRequest("127.0.0.1", 1000)));
        Assert.Null(RequestValidator.ValidateProbeNeighbor(new ProbeNeighborElevationRequest("::1", 1000)));

        // DHCP action adapter validation
        Assert.NotNull(RequestValidator.ValidateDhcpAction(new DhcpActionElevationRequest("en0; id"), () => ["en0"]));
        Assert.NotNull(RequestValidator.ValidateDhcpAction(new DhcpActionElevationRequest("nonexistent99"), () => ["en0"]));
        Assert.Null(RequestValidator.ValidateDhcpAction(new DhcpActionElevationRequest("en0"), () => ["en0", "lo0"]));
    }

    [Fact]
    public async Task PR01_U04_Frames_oversized_refused_progress_cancel_and_concurrency_limit()
    {
        // 1. Oversized frame refused (> 64 KiB)
        using var ms = new MemoryStream();
        var hugeMsg = new ElevationMessage
        {
            Kind = ElevationMessageKind.Request,
            Id = "oversize",
            Operation = "IcmpEcho",
            Message = new string('x', ElevationProtocol.MaxRequestFrameBytes + 1024)
        };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ElevationFrame.WriteAsync(ms, hugeMsg, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None));

        // 2. Progress, Cancel, and Concurrency limit (max 4)
        await using var pair = new InMemoryChannelPair();
        var gates = new List<TaskCompletionSource>();
        var startedCount = 0;

        var server = new ElevationHostServer(
            pair.Server,
            expectedToken: "tok-4",
            expectedClientPid: Environment.ProcessId,
            idleTimeout: TimeSpan.FromSeconds(30),
            monitorClientPid: false,
            dispatchOverride: async (op, payload, sendProgress, ct) =>
            {
                if (op == NetworkOperation.Trace)
                {
                    await sendProgress("IcmpTraceHop", ElevationFrame.SerializePayload(new IcmpTraceHop(1, "127.0.0.1", [], "localhost"))).ConfigureAwait(false);
                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (gates) gates.Add(gate);
                    Interlocked.Increment(ref startedCount);
                    using var reg = ct.Register(() => gate.TrySetCanceled(ct));
                    await gate.Task.ConfigureAwait(false);
                    return ElevationFrame.SerializePayload(new EmptyElevationRequest());
                }
                return ElevationFrame.SerializePayload(new EmptyElevationRequest());
            });

        var serverTask = server.RunAsync();

        await pair.Client.WriteAsync(new ElevationMessage
        {
            Kind = ElevationMessageKind.Hello,
            Version = ElevationProtocol.ProtocolVersion,
            Token = "tok-4",
            Pid = Environment.ProcessId
        }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

        var ack = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        Assert.True(ack?.Accepted);

        // Start 4 concurrent requests
        for (var i = 1; i <= 4; i++)
        {
            await pair.Client.WriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Request,
                Id = $"req-{i}",
                Operation = nameof(NetworkOperation.Trace),
                Payload = ElevationFrame.SerializePayload(new EmptyElevationRequest())
            }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);
        }

        // Collect 4 progress messages
        var progressIds = new HashSet<string>();
        for (var i = 0; i < 4; i++)
        {
            var p = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
            Assert.NotNull(p);
            Assert.Equal(ElevationMessageKind.Progress, p.Kind);
            progressIds.Add(p.Id!);
        }
        Assert.Equal(4, progressIds.Count);

        // 5th concurrent request must be refused with ConcurrencyLimit (R-09)
        await pair.Client.WriteAsync(new ElevationMessage
        {
            Kind = ElevationMessageKind.Request,
            Id = "req-5",
            Operation = nameof(NetworkOperation.Trace),
            Payload = ElevationFrame.SerializePayload(new EmptyElevationRequest())
        }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

        var limitErr = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        Assert.NotNull(limitErr);
        Assert.Equal(ElevationMessageKind.Error, limitErr.Kind);
        Assert.Equal("req-5", limitErr.Id);
        Assert.Equal("ConcurrencyLimit", limitErr.Code);

        // Cancel req-1 (R-09)
        await pair.Client.WriteAsync(new ElevationMessage
        {
            Kind = ElevationMessageKind.Cancel,
            Id = "req-1"
        }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

        var cancelErr = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        Assert.NotNull(cancelErr);
        Assert.Equal(ElevationMessageKind.Error, cancelErr.Kind);
        Assert.Equal("req-1", cancelErr.Id);
        Assert.Equal("Cancelled", cancelErr.Code);

        // Shutdown cleans up remaining requests
        await pair.Client.WriteAsync(new ElevationMessage { Kind = ElevationMessageKind.Shutdown }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);
        await serverTask;
    }

    [Fact]
    public void PR01_U05_Source_scan_allows_process_starts_only_in_launchers_and_MacDhcpCommand()
    {
        var root = TestRepoPaths.FindRepoRoot();
        var dirs = new[]
        {
            Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated"),
            Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host")
        };

        var allowedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WindowsLauncher.cs",
            "UnixLauncher.cs",
            "MacDhcpCommand.cs"
        };

        var pattern = new Regex(@"\b(Process\.Start|new\s+Process\s*\(|ProcessStartInfo)\b");

        foreach (var dir in dirs)
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    continue;

                var content = File.ReadAllText(file);
                if (pattern.IsMatch(content))
                {
                    var name = Path.GetFileName(file);
                    Assert.True(allowedFiles.Contains(name), $"Unexpected process start in '{name}'. Only launchers and MacDhcpCommand may start processes (R-10).");
                }
            }
        }

        // Also verify MacDhcpCommand argument list and interface validation (R-10, Q-05)
        Assert.Equal("en0", MacDhcpCommand.ResolveVerifiedInterfaceName("en0", ["en0", "lo0"]));
        Assert.Null(MacDhcpCommand.ResolveVerifiedInterfaceName("en0; id", ["en0", "lo0"]));
        Assert.Null(MacDhcpCommand.ResolveVerifiedInterfaceName("en99", ["en0", "lo0"]));

        var releasePsi = MacDhcpCommand.BuildStartInfo("en0", release: true);
        Assert.Equal("/usr/sbin/ipconfig", releasePsi.FileName);
        Assert.False(releasePsi.UseShellExecute);
        Assert.Equal(["set", "en0", "NONE"], releasePsi.ArgumentList.ToArray());

        var renewPsi = MacDhcpCommand.BuildStartInfo("en0", release: false);
        Assert.Equal("/usr/sbin/ipconfig", renewPsi.FileName);
        Assert.False(renewPsi.UseShellExecute);
        Assert.Equal(["set", "en0", "DHCP"], renewPsi.ArgumentList.ToArray());
    }
}
