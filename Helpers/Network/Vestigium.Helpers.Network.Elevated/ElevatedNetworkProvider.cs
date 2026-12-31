using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Vestigium.Helpers.Network.Elevated;

public sealed class ElevatedNetworkProvider : INetworkElevationProvider, IAsyncDisposable
{
    private readonly ElevationOptions _options;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingRequest> _pending = new(StringComparer.Ordinal);

    private IElevationChannel? _channel;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;
    private Func<TimeSpan, Task>? _waitForExitAsync;
    private Action? _killHelper;
    private ElevationSessionKind _sessionKind = ElevationSessionKind.Interactive;
    private bool _inProcessElevated;
    private bool _capabilitiesOnly;
    private volatile bool _isEnabled;
    private long _nextRequestId;

    public ElevatedNetworkProvider(ElevationOptions? options = null)
    {
        _options = options ?? new ElevationOptions();
    }

    public bool IsEnabled => _isEnabled;

    public ElevationSessionKind SessionKind => _sessionKind;

    public IReadOnlySet<NetworkOperation> SupportedOperations
        => _capabilitiesOnly ? RequestValidator.SocketOnlyOperations : RequestValidator.AllowedOperations;

    public event EventHandler<ElevationSessionEndedEventArgs>? SessionEnded;

    public async Task<ElevationStartResult> StartAsync(
        ElevationSessionKind sessionKind = ElevationSessionKind.Interactive,
        CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_isEnabled)
                return _inProcessElevated ? ElevationStartResult.AlreadyElevated() : ElevationStartResult.Started();

            _sessionKind = sessionKind;

            // R-22: Already elevated process runs in-process without starting a helper.
            var alreadyElevated = _options.IsElevatedOverride?.Invoke() ?? NetworkElevation.IsProcessElevated();
            if (alreadyElevated)
            {
                _inProcessElevated = true;
                _capabilitiesOnly = false;
                _isEnabled = true;
                return ElevationStartResult.AlreadyElevated();
            }

            string helperPath;
            bool isSetcap;

            if (_options.Launcher is not null)
            {
                helperPath = HelperLocator.Locate(_options, out isSetcap) ?? string.Empty;
            }
            else
            {
                var located = HelperLocator.Locate(_options, out isSetcap);
                if (located is null)
                    return ElevationStartResult.NotAvailable(
                        $"Elevated helper was not found under elevated/{HelperLocator.GetCurrentRid()}/.");
                helperPath = located;
            }

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var context = new ElevationLaunchContext(
                HelperPath: helperPath,
                Method: _options.Method,
                ClientPid: Environment.ProcessId,
                Token: token,
                IdleTimeout: _options.IdleTimeout,
                StartTimeout: _options.StartTimeout,
                IsSetcap: isSetcap);

            var launcher = _options.Launcher ?? CreatePlatformLauncher();
            var outcome = await launcher.LaunchAsync(context, cancellationToken).ConfigureAwait(false);
            if (!outcome.StartResult.Succeeded || outcome.Channel is null)
                return outcome.StartResult;

            try
            {
                await outcome.Channel.WriteAsync(new ElevationMessage
                {
                    Kind = ElevationMessageKind.Hello,
                    Version = ElevationProtocol.ProtocolVersion,
                    Token = token,
                    Pid = Environment.ProcessId
                }, ElevationProtocol.MaxRequestFrameBytes, cancellationToken).ConfigureAwait(false);

                using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                ackCts.CancelAfter(_options.StartTimeout);
                var ack = await outcome.Channel.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, ackCts.Token).ConfigureAwait(false);

                if (ack is null || ack.Kind != ElevationMessageKind.HelloAck || ack.Accepted != true)
                {
                    await outcome.Channel.DisposeAsync().ConfigureAwait(false);
                    outcome.Kill?.Invoke();
                    return ElevationStartResult.Failed(ack?.Message ?? "Elevated helper rejected the handshake.");
                }

                _channel = outcome.Channel;
                _waitForExitAsync = outcome.WaitForExitAsync;
                _killHelper = outcome.Kill;
                _capabilitiesOnly = ack.CapabilitiesOnly == true;
                _inProcessElevated = false;
                _isEnabled = true;

                _readerCts = new CancellationTokenSource();
                _readerTask = Task.Run(() => RunReaderLoopAsync(outcome.Channel, _readerCts.Token), CancellationToken.None);

                return ElevationStartResult.Started();
            }
            catch (Exception ex)
            {
                await outcome.Channel.DisposeAsync().ConfigureAwait(false);
                outcome.Kill?.Invoke();
                return ElevationStartResult.Failed($"Handshake with elevated helper failed: {ex.Message}");
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
        => StopInternalAsync(ElevationSessionEndedReason.Stopped, detail: null, cancellationToken);

    public async Task<TResult> ExecuteAsync<TRequest, TResult>(
        NetworkOperation operation,
        TRequest request,
        Action<object>? onProgress,
        CancellationToken cancellationToken)
    {
        if (!_isEnabled)
            throw new InvalidOperationException("Elevation session is not active. Call StartAsync first.");

        if (!RequestValidator.AllowedOperations.Contains(operation))
            throw new ElevationException("UnknownOperation", $"Operation '{operation}' is not on the allow-list.");

        var isOneCommand = _sessionKind == ElevationSessionKind.OneCommand;

        try
        {
            if (_inProcessElevated)
            {
                var dispatcher = new OperationDispatcher(capabilitiesOnly: false);
                var reqPayload = ElevationFrame.SerializePayload(request);
                var resPayload = await dispatcher.DispatchAsync(
                    operation,
                    reqPayload,
                    (payloadType, progressJson) =>
                    {
                        ForwardProgress(payloadType, progressJson, onProgress);
                        return Task.CompletedTask;
                    },
                    cancellationToken).ConfigureAwait(false);

                return ElevationFrame.DeserializePayload<TResult>(resPayload);
            }

            var channel = _channel ?? throw new InvalidOperationException("Elevation channel is not connected.");
            var requestId = Interlocked.Increment(ref _nextRequestId).ToString();
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = new PendingRequest(tcs, onProgress);

            if (!_pending.TryAdd(requestId, pending))
                throw new InvalidOperationException("Duplicate request ID.");

            using var cancelReg = cancellationToken.Register(() =>
            {
                _ = SendCancelAsync(channel, requestId);
            });

            try
            {
                await channel.WriteAsync(new ElevationMessage
                {
                    Kind = ElevationMessageKind.Request,
                    Id = requestId,
                    Operation = operation.ToString(),
                    Payload = ElevationFrame.SerializePayload(request)
                }, ElevationProtocol.MaxRequestFrameBytes, cancellationToken).ConfigureAwait(false);

                var resultJson = await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return ElevationFrame.DeserializePayload<TResult>(resultJson);
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }
        finally
        {
            if (isOneCommand)
            {
                await StopInternalAsync(ElevationSessionEndedReason.CommandCompleted, detail: null, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopInternalAsync(ElevationSessionEndedReason.Stopped, detail: null, CancellationToken.None).ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }

    private async Task StopInternalAsync(ElevationSessionEndedReason reason, string? detail, CancellationToken cancellationToken)
    {
        var shouldFire = false;
        IElevationChannel? channel;
        CancellationTokenSource? readerCts;
        Task? readerTask;
        Func<TimeSpan, Task>? waitForExit;
        Action? kill;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_isEnabled && _channel is null)
                return;

            shouldFire = _isEnabled;
            _isEnabled = false;
            _inProcessElevated = false;
            _capabilitiesOnly = false;

            channel = _channel;
            _channel = null;
            readerCts = _readerCts;
            _readerCts = null;
            readerTask = _readerTask;
            _readerTask = null;
            waitForExit = _waitForExitAsync;
            _waitForExitAsync = null;
            kill = _killHelper;
            _killHelper = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (channel is not null)
        {
            try
            {
                using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await channel.WriteAsync(new ElevationMessage { Kind = ElevationMessageKind.Shutdown }, ElevationProtocol.MaxRequestFrameBytes, shutdownCts.Token).ConfigureAwait(false);
            }
            catch { }

            try { readerCts?.Cancel(); } catch { }
            await channel.DisposeAsync().ConfigureAwait(false);
        }

        if (readerTask is not null)
        {
            try { await readerTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        readerCts?.Dispose();

        if (waitForExit is not null)
        {
            await waitForExit(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        kill?.Invoke();

        FailAllPending(new OperationCanceledException("Elevation session ended."));

        if (shouldFire)
            SessionEnded?.Invoke(this, new ElevationSessionEndedEventArgs(reason, detail));
    }

    private async Task RunReaderLoopAsync(IElevationChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var msg = await channel.ReadAsync(ElevationProtocol.MaxResponseFrameBytes, cancellationToken).ConfigureAwait(false);
                if (msg is null)
                    break;

                switch (msg.Kind)
                {
                    case ElevationMessageKind.Progress:
                        if (!string.IsNullOrEmpty(msg.Id) &&
                            msg.Payload is { } progressPayload &&
                            _pending.TryGetValue(msg.Id, out var progPending))
                        {
                            ForwardProgress(msg.PayloadType, progressPayload, progPending.OnProgress);
                        }
                        break;

                    case ElevationMessageKind.Response:
                        if (!string.IsNullOrEmpty(msg.Id) && _pending.TryRemove(msg.Id, out var resPending))
                        {
                            if (msg.Payload is { } resPayload)
                                resPending.Completion.TrySetResult(resPayload);
                            else
                                resPending.Completion.TrySetException(new ElevationException("InvalidResponse", "Response payload was missing."));
                        }
                        break;

                    case ElevationMessageKind.Error:
                        if (!string.IsNullOrEmpty(msg.Id) && _pending.TryRemove(msg.Id, out var errPending))
                        {
                            if (string.Equals(msg.Code, "Cancelled", StringComparison.Ordinal))
                                errPending.Completion.TrySetCanceled();
                            else
                                errPending.Completion.TrySetException(new ElevationException(msg.Code ?? "Error", msg.Message ?? "Elevated operation failed."));
                        }
                        break;

                    case ElevationMessageKind.ShutdownAck:
                        return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
        }

        // Unexpected EOF / helper exited (e.g. idle timeout).
        if (!cancellationToken.IsCancellationRequested && _isEnabled)
        {
            await HandleUnexpectedDisconnectAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleUnexpectedDisconnectAsync()
    {
        var shouldFire = false;
        IElevationChannel? channel;
        Action? kill;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_isEnabled)
                return;

            shouldFire = true;
            _isEnabled = false;
            _capabilitiesOnly = false;
            channel = _channel;
            _channel = null;
            _readerTask = null;
            _readerCts?.Dispose();
            _readerCts = null;
            _waitForExitAsync = null;
            kill = _killHelper;
            _killHelper = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (channel is not null)
            await channel.DisposeAsync().ConfigureAwait(false);
        kill?.Invoke();

        FailAllPending(new IOException("The elevated helper closed the session."));

        if (shouldFire)
            SessionEnded?.Invoke(this, new ElevationSessionEndedEventArgs(ElevationSessionEndedReason.IdleTimeout, "Elevated helper session ended."));
    }

    private void FailAllPending(Exception ex)
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var pending))
                pending.Completion.TrySetException(ex);
        }
    }

    private static async Task SendCancelAsync(IElevationChannel channel, string requestId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await channel.WriteAsync(new ElevationMessage
            {
                Kind = ElevationMessageKind.Cancel,
                Id = requestId
            }, ElevationProtocol.MaxRequestFrameBytes, cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    private static void ForwardProgress(string? payloadType, JsonElement payload, Action<object>? onProgress)
    {
        if (onProgress is null)
            return;

        try
        {
            object? item = payloadType switch
            {
                "IcmpTraceHop" => payload.Deserialize<IcmpTraceHop>(ElevationProtocol.JsonOptions),
                "PathpingHop" => payload.Deserialize<PathpingHop>(ElevationProtocol.JsonOptions),
                "IcmpEchoSeriesProgress" => payload.Deserialize<IcmpEchoSeriesProgress>(ElevationProtocol.JsonOptions),
                _ => null
            };
            if (item is not null)
                onProgress(item);
        }
        catch
        {
            // Ignore malformed progress updates.
        }
    }

    private static IElevationLauncher CreatePlatformLauncher()
        => OperatingSystem.IsWindows() ? new WindowsLauncher() : new UnixLauncher();

    private sealed record PendingRequest(TaskCompletionSource<JsonElement> Completion, Action<object>? OnProgress);
}
