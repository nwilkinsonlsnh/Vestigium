using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Vestigium.Helpers.Network.Elevated.Tests;

[Collection("Elevated.SharedState")]
public sealed class PR01PlatformAndSessionTests
{
    [Fact]
    public async Task PR01_U06_Manifest_and_Windows_pipe_ACL_and_single_instance()
    {
        var root = TestRepoPaths.FindRepoRoot();
        var manifest = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "app.manifest"));
        Assert.Contains(@"level=""requireAdministrator""", manifest);
        Assert.Contains(@"uiAccess=""false""", manifest);

        if (OperatingSystem.IsWindows())
            await VerifyWindowsPipeAclAndSingleInstanceAsync();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task VerifyWindowsPipeAclAndSingleInstanceAsync()
    {
        var currentUser = WindowsIdentity.GetCurrent().User!;
        var security = WindowsPipeChannel.BuildSecurity(currentUser);
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

        Assert.Contains(rules, r => r.IdentityReference.Equals(currentUser) && r.AccessControlType == AccessControlType.Allow);
        Assert.Contains(rules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null)) && r.AccessControlType == AccessControlType.Deny);
        Assert.Equal(2, rules.Count);

        // Single-instance pipe refuses a second server instance and a second simultaneous client.
        var pipeName = WindowsPipeChannel.GeneratePipeName();
        using var server = WindowsPipeChannel.CreateServer(pipeName, currentUser);

        Assert.ThrowsAny<IOException>(() =>
        {
            using var secondServer = WindowsPipeChannel.CreateServer(pipeName, currentUser);
        });

        var acceptTask = server.WaitForConnectionAsync();
        using var client1 = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await client1.ConnectAsync(3000);
        await acceptTask;

        Assert.True(PeerCheck.TryGetWindowsPipeClientPid(server.SafePipeHandle, out var clientPid));
        Assert.Equal(Environment.ProcessId, clientPid);
        Assert.True(PeerCheck.TryGetWindowsPipeServerPid(client1.SafePipeHandle, out var serverPid));
        Assert.Equal(Environment.ProcessId, serverPid);

        // Second client cannot connect while the single instance is occupied.
        using var client2 = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await Assert.ThrowsAsync<TimeoutException>(() => client2.ConnectAsync(200));
    }

    [Fact]
    public void PR01_U07_Unix_launcher_command_lines_use_absolute_paths()
    {
        var sudoPsi = UnixLauncher.BuildStartInfo(ElevationMethod.Sudo, "/app/elevated/linux-x64/Vestigium.Helpers.Network.Elevated.Host", "/tmp/h.sock", 1234, "tok", 300, isMacOs: false);
        Assert.Equal("/usr/bin/sudo", sudoPsi.FileName);
        Assert.False(sudoPsi.UseShellExecute);
        Assert.Equal("--", sudoPsi.ArgumentList[0]);
        Assert.Equal("/app/elevated/linux-x64/Vestigium.Helpers.Network.Elevated.Host", sudoPsi.ArgumentList[1]);

        var pkexecPsi = UnixLauncher.BuildStartInfo(ElevationMethod.Pkexec, "/app/elevated/linux-x64/Vestigium.Helpers.Network.Elevated.Host", "/tmp/h.sock", 1234, "tok", 300, isMacOs: false);
        Assert.Equal("/usr/bin/pkexec", pkexecPsi.FileName);
        Assert.Equal("/app/elevated/linux-x64/Vestigium.Helpers.Network.Elevated.Host", pkexecPsi.ArgumentList[0]);

        var setcapPsi = UnixLauncher.BuildStartInfo(ElevationMethod.Setcap, "/opt/vestigium/Vestigium.Helpers.Network.Elevated.Host", "/tmp/h.sock", 1234, "tok", 300, isMacOs: false);
        Assert.Equal("/opt/vestigium/Vestigium.Helpers.Network.Elevated.Host", setcapPsi.FileName);
        Assert.Contains("--setcap", setcapPsi.ArgumentList);

        var macPsi = UnixLauncher.BuildStartInfo(ElevationMethod.Pkexec, "/app/elevated/osx-arm64/Vestigium.Helpers.Network.Elevated.Host", "/tmp/h.sock", 1234, "tok", 300, isMacOs: true);
        Assert.Equal("/usr/bin/sudo", macPsi.FileName);
        Assert.Equal("--", macPsi.ArgumentList[0]);
    }

    [Fact]
    public async Task PR01_U08_Unix_socket_modes_and_peer_credential_checks()
    {
        // Peer decision logic runs on all OSes
        var selfPeer = new UnixPeerCredentials(Pid: 42, Uid: 1000, Gid: 1000);
        Assert.True(PeerCheck.IsHelperPeerAccepted(selfPeer, expectedClientPid: 42, expectedClientUid: 1000));
        Assert.False(PeerCheck.IsHelperPeerAccepted(selfPeer, expectedClientPid: 99, expectedClientUid: 1000));
        Assert.False(PeerCheck.IsHelperPeerAccepted(selfPeer, expectedClientPid: 42, expectedClientUid: 1001));

        Assert.True(PeerCheck.IsClientPeerAccepted(new UnixPeerCredentials(10, 0, 0), expectRoot: true, expectedHelperPid: null));
        Assert.False(PeerCheck.IsClientPeerAccepted(selfPeer, expectRoot: true, expectedHelperPid: null));
        Assert.True(PeerCheck.IsClientPeerAccepted(selfPeer, expectRoot: false, expectedHelperPid: 42, allowedSameUserUid: 1000));
        Assert.False(PeerCheck.IsClientPeerAccepted(selfPeer, expectRoot: false, expectedHelperPid: 99, allowedSameUserUid: 1000));

        if (OperatingSystem.IsWindows())
            return;

        string dirPath;
        await using (var listener = UnixSocketListener.Create())
        {
            dirPath = listener.DirectoryPath;
            var dirMode = File.GetUnixFileMode(listener.DirectoryPath);
            var sockMode = File.GetUnixFileMode(listener.SocketPath);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, dirMode);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, sockMode);

            // 1. Matching peer credentials succeed on both sides.
            var acceptOkTask = listener.AcceptHelperAsync(
                expectRoot: false,
                expectedHelperPid: Environment.ProcessId,
                allowedSameUserUid: PeerCheck.GetCurrentEffectiveUid(),
                CancellationToken.None);
            await using (var clientOk = await UnixSocketChannel.ConnectToClientAsync(
                listener.SocketPath,
                expectedClientPid: Environment.ProcessId,
                expectedClientUid: PeerCheck.GetCurrentUid(),
                CancellationToken.None))
            {
                await using var serverOk = await acceptOkTask;
                Assert.NotNull(clientOk);
                Assert.NotNull(serverOk);
            }

            // 2. Wrong expected client PID is refused by UnixSocketChannel.ConnectToClientAsync.
            await using var listener2 = UnixSocketListener.Create();
            var acceptRejectTask = listener2.AcceptHelperAsync(
                expectRoot: false,
                expectedHelperPid: Environment.ProcessId,
                allowedSameUserUid: PeerCheck.GetCurrentEffectiveUid(),
                CancellationToken.None);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                UnixSocketChannel.ConnectToClientAsync(listener2.SocketPath, expectedClientPid: Environment.ProcessId + 99999, expectedClientUid: PeerCheck.GetCurrentUid(), CancellationToken.None));

            // Peer closed immediately after rejecting, so listener side may either complete or refuse with UnauthorizedAccessException on macOS.
            try
            {
                await using var _ = await acceptRejectTask;
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        // Private directory is removed on dispose (R-17).
        Assert.False(Directory.Exists(dirPath));
    }

    [Fact]
    public async Task PR01_U09_Wrong_token_or_version_closes_channel()
    {
        // Wrong token
        await using (var pair = new InMemoryChannelPair())
        {
            var server = new ElevationHostServer(pair.Server, "expected-secret", Environment.ProcessId, TimeSpan.FromSeconds(10), monitorClientPid: false);
            var serverTask = server.RunAsync();

            await pair.Client.WriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Hello,
                Version = ElevationProtocol.ProtocolVersion,
                Token = "wrong-secret",
                Pid = Environment.ProcessId
            }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

            var ack = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
            Assert.NotNull(ack);
            Assert.False(ack.Accepted);
            await serverTask;
        }

        // Wrong protocol version
        await using (var pair = new InMemoryChannelPair())
        {
            var server = new ElevationHostServer(pair.Server, "expected-secret", Environment.ProcessId, TimeSpan.FromSeconds(10), monitorClientPid: false);
            var serverTask = server.RunAsync();

            await pair.Client.WriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Hello,
                Version = ElevationProtocol.ProtocolVersion + 99,
                Token = "expected-secret",
                Pid = Environment.ProcessId
            }, ElevationProtocol.MaxRequestFrameBytes, CancellationToken.None);

            var ack = await pair.Client.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
            Assert.NotNull(ack);
            Assert.False(ack.Accepted);
            await serverTask;
        }
    }

    [Fact]
    public void PR01_U10_Helper_locator_searches_only_elevated_rid_and_restores_exec_bit_on_Unix()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"velev-loc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var rid = HelperLocator.GetCurrentRid();
            var exeName = HelperLocator.GetHelperExecutableName(rid);

            // Empty base directory -> returns null (never falls back to PATH).
            var missing = HelperLocator.Locate(new ElevationOptions { HelperBaseDirectory = tempRoot }, out var isSetcap);
            Assert.Null(missing);
            Assert.False(isSetcap);

            // Create elevated/<rid>/<exeName> without execute bit on Unix
            var helperDir = Path.Combine(tempRoot, "elevated", rid);
            Directory.CreateDirectory(helperDir);
            var helperPath = Path.Combine(helperDir, exeName);
            File.WriteAllText(helperPath, "placeholder");

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(helperPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(helperPath) & UnixFileMode.UserExecute);
            }

            var located = HelperLocator.Locate(new ElevationOptions { HelperBaseDirectory = tempRoot }, out isSetcap);
            Assert.Equal(helperPath, located);
            Assert.False(isSetcap);

            if (!OperatingSystem.IsWindows())
            {
                Assert.NotEqual(UnixFileMode.None, File.GetUnixFileMode(helperPath) & UnixFileMode.UserExecute);
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PR01_U11_Provider_session_lifetimes_idle_timeout_one_command_already_elevated_and_declined()
    {
        // 1. Declined start returns Declined and does not retry (R-25)
        var decliner = new DecliningLauncher();
        await using (var provider = new ElevatedNetworkProvider(new ElevationOptions { Launcher = decliner, IsElevatedOverride = () => false }))
        {
            var res = await provider.StartAsync(ElevationSessionKind.Interactive);
            Assert.Equal(ElevationStartStatus.Declined, res.Status);
            Assert.False(provider.IsEnabled);
            Assert.Equal(1, decliner.LaunchCount);
        }

        // 2. Already elevated enables without launching a helper (R-22)
        var neverCalled = new DecliningLauncher();
        await using (var provider = new ElevatedNetworkProvider(new ElevationOptions { Launcher = neverCalled, IsElevatedOverride = () => true }))
        {
            var res = await provider.StartAsync(ElevationSessionKind.Interactive);
            Assert.Equal(ElevationStartStatus.AlreadyElevated, res.Status);
            Assert.True(provider.IsEnabled);
            Assert.Equal(0, neverCalled.LaunchCount);

            var conns = await provider.ExecuteAsync<GetConnectionsElevationRequest, IReadOnlyList<NetworkConnection>>(
                NetworkOperation.GetConnections,
                new GetConnectionsElevationRequest(null, false, false, RouteFamily.All, null, null, null),
                null,
                CancellationToken.None);
            Assert.NotNull(conns);
        }

        // 3. Real helper process: interactive start, execute GetConnections, StopAsync -> helper exits (R-21, R-23)
        var launcher = new SameUserHostLauncher();
        await using (var provider = new ElevatedNetworkProvider(new ElevationOptions
        {
            Launcher = launcher,
            IsElevatedOverride = () => false,
            IdleTimeout = TimeSpan.FromSeconds(30)
        }))
        {
            var ended = new TaskCompletionSource<ElevationSessionEndedReason>(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.SessionEnded += (_, e) => ended.TrySetResult(e.Reason);

            var start = await provider.StartAsync(ElevationSessionKind.Interactive);
            Assert.Equal(ElevationStartStatus.Started, start.Status);
            Assert.True(provider.IsEnabled);

            var conns = await provider.ExecuteAsync<GetConnectionsElevationRequest, IReadOnlyList<NetworkConnection>>(
                NetworkOperation.GetConnections,
                new GetConnectionsElevationRequest(null, false, false, RouteFamily.All, null, null, null),
                null,
                CancellationToken.None);
            Assert.NotNull(conns);

            await provider.StopAsync();
            Assert.False(provider.IsEnabled);
            Assert.Equal(ElevationSessionEndedReason.Stopped, await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)));

            Assert.NotNull(launcher.LastProcess);
            Assert.True(launcher.LastProcess.WaitForExit(5000), "Helper process did not exit after StopAsync.");
        }

        // 4. Interactive idle timeout: helper exits automatically and SessionEnded fires (R-23)
        var idleLauncher = new SameUserHostLauncher();
        await using (var provider = new ElevatedNetworkProvider(new ElevationOptions
        {
            Launcher = idleLauncher,
            IsElevatedOverride = () => false,
            IdleTimeout = TimeSpan.FromSeconds(1)
        }))
        {
            var ended = new TaskCompletionSource<ElevationSessionEndedReason>(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.SessionEnded += (_, e) => ended.TrySetResult(e.Reason);

            var start = await provider.StartAsync(ElevationSessionKind.Interactive);
            Assert.Equal(ElevationStartStatus.Started, start.Status);

            var reason = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(ElevationSessionEndedReason.IdleTimeout, reason);
            Assert.False(provider.IsEnabled);
            Assert.True(idleLauncher.LastProcess!.WaitForExit(5000), "Helper process did not exit on idle timeout.");
        }

        // 5. One-command session: helper exits as soon as the command finishes (R-21, R-23)
        var oneCmdLauncher = new SameUserHostLauncher();
        await using (var provider = new ElevatedNetworkProvider(new ElevationOptions
        {
            Launcher = oneCmdLauncher,
            IsElevatedOverride = () => false,
            IdleTimeout = TimeSpan.FromMinutes(5)
        }))
        {
            var ended = new TaskCompletionSource<ElevationSessionEndedReason>(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.SessionEnded += (_, e) => ended.TrySetResult(e.Reason);

            var start = await provider.StartAsync(ElevationSessionKind.OneCommand);
            Assert.Equal(ElevationStartStatus.Started, start.Status);

            var conns = await provider.ExecuteAsync<GetConnectionsElevationRequest, IReadOnlyList<NetworkConnection>>(
                NetworkOperation.GetConnections,
                new GetConnectionsElevationRequest(null, false, false, RouteFamily.All, null, null, null),
                null,
                CancellationToken.None);
            Assert.NotNull(conns);

            Assert.False(provider.IsEnabled);
            Assert.Equal(ElevationSessionEndedReason.CommandCompleted, await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(oneCmdLauncher.LastProcess!.WaitForExit(5000), "Helper process did not exit after one-command session.");
        }

        // 6. Setcap helper reports that sudo is needed for non-socket operations (R-15)
        var setcapLauncher = new SameUserHostLauncher(setcap: true);
        await using (var provider = new ElevatedNetworkProvider(new ElevationOptions
        {
            Launcher = setcapLauncher,
            IsElevatedOverride = () => false,
            IdleTimeout = TimeSpan.FromSeconds(30)
        }))
        {
            var start = await provider.StartAsync(ElevationSessionKind.Interactive);
            Assert.Equal(ElevationStartStatus.Started, start.Status);
            Assert.DoesNotContain(NetworkOperation.GetConnections, provider.SupportedOperations);
            Assert.Contains(NetworkOperation.IcmpEcho, provider.SupportedOperations);

            var ex = await Assert.ThrowsAsync<ElevationException>(() =>
                provider.ExecuteAsync<GetConnectionsElevationRequest, IReadOnlyList<NetworkConnection>>(
                    NetworkOperation.GetConnections,
                    new GetConnectionsElevationRequest(null, false, false, RouteFamily.All, null, null, null),
                    null,
                    CancellationToken.None));
            Assert.Equal("NeedsSudo", ex.Code);
            Assert.Contains("sudo", ex.Message, StringComparison.OrdinalIgnoreCase);

            await provider.StopAsync();
        }
    }

    [Fact]
    public async Task PR01_U12_Pack_produces_six_RIDs_no_pdb_targets_MIT_and_version_1_0_0()
    {
        var root = TestRepoPaths.FindRepoRoot();
        var projPath = Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj");
        var outDir = Path.Combine(Path.GetTempPath(), $"velev-pack-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outDir);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("pack");
            psi.ArgumentList.Add(projPath);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Release");
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(outDir);
            psi.ArgumentList.Add("-p:EnableWindowsTargeting=true");
            psi.ArgumentList.Add("--disable-build-servers");
            psi.ArgumentList.Add("-nr:false");

            using var proc = Process.Start(psi)!;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            using var packCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await proc.WaitForExitAsync(packCts.Token);
            var stdout = await stdoutTask.WaitAsync(TimeSpan.FromSeconds(10));
            var stderr = await stderrTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(proc.ExitCode == 0, $"dotnet pack failed ({proc.ExitCode}):\n{stdout}\n{stderr}");

            var nupkgPath = Path.Combine(outDir, "Vestigium.Helpers.Network.Elevated.1.7.0.nupkg");
            Assert.True(File.Exists(nupkgPath), "Expected 1.7.0 nupkg.");

            using var zip = ZipFile.OpenRead(nupkgPath);
            var entries = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();

            // Six RIDs (R-26)
            var expectedRids = new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" };
            foreach (var rid in expectedRids)
            {
                var exe = rid.StartsWith("win-") ? "Vestigium.Helpers.Network.Elevated.Host.exe" : "Vestigium.Helpers.Network.Elevated.Host";
                Assert.Contains($"tools/{rid}/{exe}", entries);
                Assert.Contains($"tools/{rid}/Vestigium.Helpers.Network.Elevated.Host.dll", entries);
                Assert.Contains($"tools/{rid}/Vestigium.Helpers.Network.Elevated.Host.runtimeconfig.json", entries);
            }

            // No .pdb files (R-27)
            Assert.DoesNotContain(entries, e => e.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));

            // Targets in build/ and buildTransitive/ (R-28)
            Assert.Contains("build/Vestigium.Helpers.Network.Elevated.targets", entries);
            Assert.Contains("buildTransitive/Vestigium.Helpers.Network.Elevated.targets", entries);
            Assert.Contains("README.md", entries);

            // Nuspec metadata: MIT license, version 1.0.0, Helpers.Network 2.2.0 dependency (R-30, R-32)
            var nuspecEntry = zip.GetEntry("Vestigium.Helpers.Network.Elevated.nuspec");
            Assert.NotNull(nuspecEntry);
            using var reader = new StreamReader(nuspecEntry.Open());
            var nuspec = await reader.ReadToEndAsync();
            Assert.Contains("<version>1.7.0</version>", nuspec);
            Assert.Contains(@"<license type=""expression"">MIT</license>", nuspec);
            Assert.Contains(@"id=""Vestigium.Helpers.Network"" version=""2.10.0""", nuspec);
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch { }
        }
    }
}
