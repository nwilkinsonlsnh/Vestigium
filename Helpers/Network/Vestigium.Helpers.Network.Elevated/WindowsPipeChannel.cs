using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Vestigium.Helpers.Network.Elevated;

internal static class WindowsPipeChannel
{
    public static string GeneratePipeName()
        => $"vestigium-net-elev-{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";

    [SupportedOSPlatform("windows")]
    public static PipeSecurity BuildSecurity(SecurityIdentifier allowedUserSid)
    {
        ArgumentNullException.ThrowIfNull(allowedUserSid);

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            allowedUserSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));
        return security;
    }

    [SupportedOSPlatform("windows")]
    public static NamedPipeServerStream CreateServer(string pipeName, SecurityIdentifier allowedUserSid)
    {
        var security = BuildSecurity(allowedUserSid);
        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 0,
            outBufferSize: 0,
            security);
    }

    [SupportedOSPlatform("windows")]
    public static async Task<IElevationChannel> AcceptClientAsync(
        string pipeName,
        SecurityIdentifier allowedUserSid,
        int expectedClientPid,
        CancellationToken cancellationToken)
    {
        var server = CreateServer(pipeName, allowedUserSid);
        try
        {
            await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

            if (!PeerCheck.TryGetWindowsPipeClientPid(server.SafePipeHandle, out var actualClientPid) ||
                actualClientPid != expectedClientPid)
            {
                server.Dispose();
                throw new UnauthorizedAccessException($"Pipe client PID mismatch (expected {expectedClientPid}, got {actualClientPid}).");
            }

            return new StreamElevationChannel(server);
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    public static async Task<IElevationChannel> ConnectClientAsync(
        string pipeName,
        int? expectedServerPid,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            try
            {
                var remaining = deadline - DateTime.UtcNow;
                var stepMs = (int)Math.Clamp(remaining.TotalMilliseconds, 50, 500);
                await client.ConnectAsync(stepMs, cancellationToken).ConfigureAwait(false);

                if (expectedServerPid is { } expected)
                {
                    if (!PeerCheck.TryGetWindowsPipeServerPid(client.SafePipeHandle, out var actualServerPid) ||
                        actualServerPid != expected)
                    {
                        client.Dispose();
                        throw new UnauthorizedAccessException($"Pipe server PID mismatch (expected {expected}, got {actualServerPid}).");
                    }
                }

                return new StreamElevationChannel(client);
            }
            catch (TimeoutException ex)
            {
                client.Dispose();
                lastError = ex;
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                client.Dispose();
                lastError = ex;
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        throw new TimeoutException($"Timed out waiting to connect to elevated helper pipe '{pipeName}'.", lastError);
    }
}
