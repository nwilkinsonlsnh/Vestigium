using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Vestigium.Helpers.Network.Elevated;

internal sealed class ElevationHostServer(
    IElevationChannel channel,
    string expectedToken,
    int expectedClientPid,
    TimeSpan idleTimeout,
    bool capabilitiesOnly = false,
    bool detachFromTerminal = false,
    bool monitorClientPid = true,
    Func<NetworkOperation, System.Text.Json.JsonElement?, Func<string, System.Text.Json.JsonElement, Task>, CancellationToken, Task<System.Text.Json.JsonElement>>? dispatchOverride = null)
{
    private readonly OperationDispatcher _dispatcher = new(capabilitiesOnly);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new(StringComparer.Ordinal);
    private long _lastActivityTicks = DateTime.UtcNow.Ticks;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // 1. Handshake: Hello must be the first frame (R-19).
        ElevationMessage? hello;
        try
        {
            hello = await channel.ReadAsync(ElevationProtocol.MaxRequestFrameBytes, sessionCts.Token).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (hello is null || hello.Kind != ElevationMessageKind.Hello)
        {
            await TryWriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.HelloAck,
                Version = ElevationProtocol.ProtocolVersion,
                Accepted = false,
                Message = "Expected Hello handshake frame."
            }, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        if (hello.Version != ElevationProtocol.ProtocolVersion ||
            hello.Pid != expectedClientPid ||
            !ConstantTimeEquals(hello.Token, expectedToken))
        {
            await TryWriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.HelloAck,
                Version = ElevationProtocol.ProtocolVersion,
                Accepted = false,
                Message = "Protocol version, client PID, or token mismatch."
            }, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        await TryWriteAsync(new ElevationMessage
        {
            Kind = ElevationMessageKind.HelloAck,
            Version = ElevationProtocol.ProtocolVersion,
            Accepted = true,
            Pid = Environment.ProcessId,
            CapabilitiesOnly = capabilitiesOnly
        }, sessionCts.Token).ConfigureAwait(false);

        // R-24: Leave terminal foreground process group after connecting on Unix.
        if (detachFromTerminal && !OperatingSystem.IsWindows())
            PeerCheck.DetachFromTerminalProcessGroup();

        TouchActivity();

        // Background monitors: idle timeout + client PID liveness (R-23).
        var idleTask = RunIdleMonitorAsync(sessionCts);
        var pidTask = monitorClientPid && expectedClientPid != Environment.ProcessId
            ? RunClientPidMonitorAsync(expectedClientPid, sessionCts)
            : Task.CompletedTask;

        try
        {
            while (!sessionCts.IsCancellationRequested)
            {
                ElevationMessage? msg;
                try
                {
                    msg = await channel.ReadAsync(ElevationProtocol.MaxRequestFrameBytes, sessionCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (InvalidDataException ex)
                {
                    await TryWriteAsync(new ElevationMessage
                    {
                        Kind = ElevationMessageKind.Error,
                        Code = "InvalidFrame",
                        Message = ex.Message
                    }, CancellationToken.None).ConfigureAwait(false);
                    break;
                }
                catch
                {
                    break;
                }

                if (msg is null)
                    break;

                TouchActivity();

                switch (msg.Kind)
                {
                    case ElevationMessageKind.Shutdown:
                        CancelAllActive();
                        await TryWriteAsync(new ElevationMessage { Kind = ElevationMessageKind.ShutdownAck }, CancellationToken.None).ConfigureAwait(false);
                        sessionCts.Cancel();
                        return;

                    case ElevationMessageKind.Cancel:
                        if (!string.IsNullOrEmpty(msg.Id) && _active.TryGetValue(msg.Id, out var activeCts))
                        {
                            try { activeCts.Cancel(); } catch { }
                        }
                        break;

                    case ElevationMessageKind.Request:
                        HandleRequest(msg, sessionCts.Token);
                        break;

                    default:
                        await TryWriteAsync(new ElevationMessage
                        {
                            Kind = ElevationMessageKind.Error,
                            Id = msg.Id,
                            Code = "UnknownMessage",
                            Message = $"Unexpected message kind '{msg.Kind}'."
                        }, sessionCts.Token).ConfigureAwait(false);
                        break;
                }
            }
        }
        finally
        {
            CancelAllActive();
            sessionCts.Cancel();
            try { await Task.WhenAll(idleTask, pidTask).ConfigureAwait(false); } catch { }
        }
    }

    private void HandleRequest(ElevationMessage msg, CancellationToken sessionToken)
    {
        var id = string.IsNullOrWhiteSpace(msg.Id) ? Guid.NewGuid().ToString("N") : msg.Id;

        if (!RequestValidator.TryParseOperation(msg.Operation, out var operation))
        {
            _ = TryWriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Error,
                Id = id,
                Code = "UnknownOperation",
                Message = $"Operation '{msg.Operation}' is not on the allow-list."
            }, sessionToken);
            return;
        }

        if (_active.Count >= ElevationProtocol.MaxConcurrentRequests)
        {
            _ = TryWriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Error,
                Id = id,
                Code = "ConcurrencyLimit",
                Message = $"At most {ElevationProtocol.MaxConcurrentRequests} concurrent requests are allowed."
            }, sessionToken);
            return;
        }

        var reqCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        if (!_active.TryAdd(id, reqCts))
        {
            reqCts.Dispose();
            _ = TryWriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Error,
                Id = id,
                Code = "DuplicateRequestId",
                Message = $"Request ID '{id}' is already active."
            }, sessionToken);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                Task SendProgressAsync(string payloadType, System.Text.Json.JsonElement payload)
                {
                    TouchActivity();
                    return TryWriteAsync(new ElevationMessage
                    {
                        Kind = ElevationMessageKind.Progress,
                        Id = id,
                        PayloadType = payloadType,
                        Payload = payload
                    }, reqCts.Token);
                }

                var resultPayload = dispatchOverride is not null
                    ? await dispatchOverride(operation, msg.Payload, SendProgressAsync, reqCts.Token).ConfigureAwait(false)
                    : await _dispatcher.DispatchAsync(operation, msg.Payload, SendProgressAsync, reqCts.Token).ConfigureAwait(false);

                TouchActivity();
                await TryWriteAsync(new ElevationMessage
                {
                    Kind = ElevationMessageKind.Response,
                    Id = id,
                    Payload = resultPayload
                }, sessionToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await TryWriteAsync(new ElevationMessage
                {
                    Kind = ElevationMessageKind.Error,
                    Id = id,
                    Code = "Cancelled",
                    Message = "The operation was cancelled."
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (ElevationException ex)
            {
                await TryWriteAsync(new ElevationMessage
                {
                    Kind = ElevationMessageKind.Error,
                    Id = id,
                    Code = ex.Code,
                    Message = ex.Message
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await TryWriteAsync(new ElevationMessage
                {
                    Kind = ElevationMessageKind.Error,
                    Id = id,
                    Code = "ExecutionFailed",
                    Message = ex.Message
                }, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                if (_active.TryRemove(id, out var removed))
                    removed.Dispose();
                TouchActivity();
            }
        }, CancellationToken.None);
    }

    private async Task RunIdleMonitorAsync(CancellationTokenSource sessionCts)
    {
        if (idleTimeout <= TimeSpan.Zero || idleTimeout == Timeout.InfiniteTimeSpan)
            return;

        var checkInterval = TimeSpan.FromMilliseconds(Math.Clamp(idleTimeout.TotalMilliseconds / 4, 25, 1000));
        try
        {
            while (!sessionCts.IsCancellationRequested)
            {
                await Task.Delay(checkInterval, sessionCts.Token).ConfigureAwait(false);
                if (_active.IsEmpty)
                {
                    var last = new DateTime(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc);
                    if (DateTime.UtcNow - last >= idleTimeout)
                    {
                        sessionCts.Cancel();
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task RunClientPidMonitorAsync(int clientPid, CancellationTokenSource sessionCts)
    {
        try
        {
            while (!sessionCts.IsCancellationRequested)
            {
                if (!IsProcessAlive(clientPid))
                {
                    sessionCts.Cancel();
                    return;
                }
                await Task.Delay(250, sessionCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    private void TouchActivity()
        => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    private void CancelAllActive()
    {
        foreach (var kv in _active)
        {
            try { kv.Value.Cancel(); } catch { }
        }
    }

    private async Task TryWriteAsync(ElevationMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await channel.WriteAsync(message, ElevationProtocol.MaxResponseFrameBytes, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static bool ConstantTimeEquals(string? actual, string expected)
    {
        if (string.IsNullOrEmpty(actual) || string.IsNullOrEmpty(expected))
            return false;

        var a = Encoding.UTF8.GetBytes(actual);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
