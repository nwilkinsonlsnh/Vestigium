using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network;

internal sealed record IcmpProbeRequest(
    IPAddress Destination,
    byte[] Payload,
    int TimeoutMs,
    int Ttl,
    bool DontFragment,
    int InterfaceIndex,
    string? SourceAddress,
    int Sequence);

internal enum WindowsTooBigSource
{
    None,
    Error,
    ReplyStatus
}

internal sealed record IcmpProbeReply(
    IcmpEchoStatus Status,
    string? Address,
    long RoundtripTimeMs,
    double RoundtripMs,
    int Ttl,
    bool PayloadRestricted,
    bool IsTooBig,
    bool NeedsElevation,
    string? Detail)
{
    public PathMtuTooBigOrigin? TooBigOrigin { get; init; }
    public string? ReplyAddress { get; init; }
    public WindowsTooBigSource WindowsTooBig { get; init; }
    public double? MeasuredElapsedMs { get; init; }
}

internal interface IIcmpTransport
{
    Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token);

    Task<IcmpProbeReply> SendSampleAsync(IcmpProbeRequest request, CancellationToken token)
        => SendAsync(request, token);

    /// <summary>Returns an error message if the current process cannot open ICMP sockets/handles, or <c>null</c> if allowed.</summary>
    string? CheckAccess(AddressFamily family) => null;
}

internal static class IcmpTransportFactory
{
    private static readonly AsyncLocal<IIcmpTransport?> TestOverride = new();
    private static readonly AsyncLocal<Func<string, RouteFamily, string?, CancellationToken, Task<IPAddress>>?> ResolverOverride = new();

    internal static IDisposable UseResolverForTests(Func<string, RouteFamily, string?, CancellationToken, Task<IPAddress>> resolver)
    {
        var previous = ResolverOverride.Value;
        ResolverOverride.Value = resolver;
        return new ResolverScope(previous);
    }

    private sealed class ResolverScope(Func<string, RouteFamily, string?, CancellationToken, Task<IPAddress>>? previous) : IDisposable
    {
        public void Dispose() => ResolverOverride.Value = previous;
    }

    public static IIcmpTransport Current =>
        TestOverride.Value ?? NetworkPlatform.Dispatch<IIcmpTransport>(
            static () => WindowsIcmpTransport.Instance,
            static () => LinuxIcmpTransport.Instance,
            static () => MacIcmpTransport.Instance,
            static () => UnsupportedIcmpTransport.Instance);

    internal static IDisposable UseForTests(IIcmpTransport transport)
    {
        var previous = TestOverride.Value;
        TestOverride.Value = transport;
        return new Scope(previous);
    }

    private sealed class Scope(IIcmpTransport? previous) : IDisposable
    {
        public void Dispose() => TestOverride.Value = previous;
    }

    public static async Task<IPAddress> ResolveTargetAsync(
        string target,
        RouteFamily family,
        string? sourceAddress,
        CancellationToken token)
    {
        if (ResolverOverride.Value is { } resolver)
            return await resolver(target, family, sourceAddress, token).ConfigureAwait(false);

        if (IPAddress.TryParse(target, out var literal))
        {
            if (family == RouteFamily.Pv4 && literal.AddressFamily != AddressFamily.InterNetwork)
                throw new ArgumentException($"Target '{target}' is not an IPv4 address.", nameof(target));
            if (family == RouteFamily.Pv6 && literal.AddressFamily != AddressFamily.InterNetworkV6)
                throw new ArgumentException($"Target '{target}' is not an IPv6 address.", nameof(target));
            return literal;
        }

        AddressFamily? preferred = family switch
        {
            RouteFamily.Pv4 => AddressFamily.InterNetwork,
            RouteFamily.Pv6 => AddressFamily.InterNetworkV6,
            _ => null
        };

        if (preferred is null && !string.IsNullOrWhiteSpace(sourceAddress) && IPAddress.TryParse(sourceAddress.Trim(), out var src))
            preferred = src.AddressFamily;

        var addresses = await Dns.GetHostAddressesAsync(target, token).ConfigureAwait(false);
        if (preferred is { } pref)
        {
            var match = Array.Find(addresses, a => a.AddressFamily == pref);
            if (match is not null)
                return match;
            if (family != RouteFamily.All)
                throw new SocketException((int)SocketError.HostNotFound);
        }

        return Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetworkV6)
            ?? throw new SocketException((int)SocketError.HostNotFound);
    }

    internal static byte[] BuildEchoPacket(AddressFamily family, ushort id, ushort seq, byte[] payload)
    {
        var packet = new byte[8 + payload.Length];
        packet[0] = family == AddressFamily.InterNetworkV6 ? (byte)128 : (byte)8;
        packet[1] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4, 2), id);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6, 2), seq);
        if (payload.Length > 0)
            Buffer.BlockCopy(payload, 0, packet, 8, payload.Length);

        if (family == AddressFamily.InterNetwork)
        {
            var checksum = ComputeChecksum(packet);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), checksum);
        }

        return packet;
    }

    internal static ushort ComputeChecksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        var i = 0;
        while (i + 1 < data.Length)
        {
            sum += (uint)((data[i] << 8) | data[i + 1]);
            i += 2;
        }

        if (i < data.Length)
            sum += (uint)(data[i] << 8);

        while ((sum >> 16) != 0)
            sum = (sum & 0xFFFF) + (sum >> 16);

        return (ushort)~sum;
    }
}

internal sealed class UnsupportedIcmpTransport : IIcmpTransport
{
    public static readonly UnsupportedIcmpTransport Instance = new();

    public string? CheckAccess(AddressFamily family) => "ICMP transport is not supported on this operating system.";

    public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        => Task.FromResult(new IcmpProbeReply(
            IcmpEchoStatus.ProtocolForbidden,
            request.Destination.ToString(),
            0,
            0,
            0,
            false,
            false,
            true,
            "ICMP transport is not supported on this operating system."));
}

internal sealed class WindowsIcmpTransport : IIcmpTransport
{
    public static readonly WindowsIcmpTransport Instance = new();

    private const byte IpFlagDf = 0x02;
    private const uint IpSuccess = 0;
    private const uint IpDestNetUnreachable = 11002;
    private const uint IpDestHostUnreachable = 11003;
    private const uint IpDestProtUnreachable = 11004;
    private const uint IpDestPortUnreachable = 11005;
    private const uint IpPacketTooBig = 11009;
    private const uint IpReqTimedOut = 11010;
    private const uint IpTtlExpiredTransit = 11013;
    private const uint IpTtlExpiredReassem = 11014;
    private const uint IpDestUnreachable = 11040;
    private const uint IpDestNoRoute = 11041;
    private const uint IpDestAddrUnreachable = 11043;

    private const uint ErrorIoPending = 997;

    internal delegate uint WindowsAsyncStartDelegate(
        IcmpProbeRequest request,
        ManualResetEvent completionEvent,
        IntPtr replyBuffer,
        uint replySize,
        out uint win32Error);

    internal delegate uint WindowsAsyncParseDelegate(
        AddressFamily family,
        IntPtr replyBuffer,
        uint replySize,
        out uint win32Error);

    private sealed record WindowsAsyncHooks(WindowsAsyncStartDelegate Start, WindowsAsyncParseDelegate Parse);

    private static readonly AsyncLocal<WindowsAsyncHooks?> AsyncHooks = new();
    private static int _activeAsyncOperations;

    internal static int ActiveAsyncOperations => Volatile.Read(ref _activeAsyncOperations);

    internal static IDisposable UseAsyncHooksForTests(WindowsAsyncStartDelegate start, WindowsAsyncParseDelegate parse)
    {
        var previous = AsyncHooks.Value;
        AsyncHooks.Value = new WindowsAsyncHooks(start, parse);
        return new AsyncHooksScope(previous);
    }

    private sealed class AsyncHooksScope(WindowsAsyncHooks? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            AsyncHooks.Value = previous;
        }
    }

    internal static void WriteIpv4ReplyForTests(IntPtr replyBuffer, IPAddress address, uint status, uint roundTripTimeMs, byte ttl)
    {
        var dstBytes = address.GetAddressBytes();
        var native = new IcmpEchoReplyNative
        {
            Address = BitConverter.ToUInt32(dstBytes, 0),
            Status = status,
            RoundTripTime = roundTripTimeMs,
            Options = new IpOptionInformation { Ttl = ttl }
        };
        Marshal.StructureToPtr(native, replyBuffer, fDeleteOld: false);
    }

    public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var family = request.Destination.AddressFamily;
        var source = EgressBind.ResolveSourceAddress(request.InterfaceIndex, request.SourceAddress, family);

        var task = Task.Run(() => family == AddressFamily.InterNetworkV6
            ? SendV6(request, source)
            : SendV4(request, source), CancellationToken.None);

        return await task.WaitAsync(token).ConfigureAwait(false);
    }

    public string? CheckAccess(AddressFamily family)
    {
        if (AsyncHooks.Value is not null)
            return null;
        var handle = family == AddressFamily.InterNetworkV6 ? Icmp6CreateFile() : IcmpCreateFile();
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            var err = Marshal.GetLastWin32Error();
            var fn = family == AddressFamily.InterNetworkV6 ? "Icmp6CreateFile" : "IcmpCreateFile";
            return $"{fn} failed (Win32 {err}).";
        }
        IcmpCloseHandle(handle);
        return null;
    }

    public Task<IcmpProbeReply> SendSampleAsync(IcmpProbeRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var family = request.Destination.AddressFamily;
        var hooks = AsyncHooks.Value;
        var source = hooks is null
            ? EgressBind.ResolveSourceAddress(request.InterfaceIndex, request.SourceAddress, family)
            : null;
        return SendEventAsync(request, source, family, hooks, token);
    }

    private static async Task<IcmpProbeReply> SendEventAsync(
        IcmpProbeRequest request,
        IPAddress? source,
        AddressFamily family,
        WindowsAsyncHooks? hooks,
        CancellationToken token)
    {
        IntPtr icmpHandle = IntPtr.Zero;
        if (hooks is null)
        {
            icmpHandle = family == AddressFamily.InterNetworkV6 ? Icmp6CreateFile() : IcmpCreateFile();
            if (icmpHandle == IntPtr.Zero || icmpHandle == new IntPtr(-1))
            {
                var err = Marshal.GetLastWin32Error();
                var needsElev = err == 5;
                var fn = family == AddressFamily.InterNetworkV6 ? "Icmp6CreateFile" : "IcmpCreateFile";
                return new IcmpProbeReply(
                    needsElev ? IcmpEchoStatus.ProtocolForbidden : IcmpEchoStatus.Failed,
                    request.Destination.ToString(),
                    0, 0, 0, false, false, needsElev,
                    $"{fn} failed (Win32 {err}).");
            }
        }

        var headerSize = family == AddressFamily.InterNetworkV6 ? 36 : Marshal.SizeOf<IcmpEchoReplyNative>();
        var replySize = (uint)(headerSize + Math.Max(request.Payload.Length, 64) + 64);
        var state = new AsyncEchoState(request, family, icmpHandle, replySize, hooks);
        var pending = false;

        try
        {
            state.AllocateBuffers(source);
            var regWait = ThreadPool.RegisterWaitForSingleObject(
                state.Event,
                static (s, _) => ((AsyncEchoState)s!).OnSignaled(),
                state,
                Timeout.Infinite,
                executeOnlyOnce: true);
            state.AttachWaitHandle(regWait);

            var ret = state.StartNative(out var winErr);
            if (ret == ErrorIoPending || (ret == 0 && winErr == ErrorIoPending))
            {
                // Native call is pending; buffers and handle stay alive until OnSignaled runs.
                pending = true;
                state.ReleaseRef();
                using var cancelReg = token.Register(static s => ((AsyncEchoState)s!).OnCancelled(), state);
                return await state.Task.ConfigureAwait(false);
            }

            if (ret == 0)
            {
                // Immediate failure: Windows will never signal the event.
                var elapsedMs = state.StopClock();
                state.ReleaseImmediately();
                return MapWindowsError(winErr, request.Destination.ToString(), elapsedMs);
            }

            // Unexpected synchronous completion with ret > 0: if event is already signaled, let callback finish it;
            // otherwise parse directly and release immediately.
            if (state.Event.WaitOne(0))
            {
                pending = true;
                state.ReleaseRef();
                using var cancelReg = token.Register(static s => ((AsyncEchoState)s!).OnCancelled(), state);
                return await state.Task.ConfigureAwait(false);
            }

            var syncElapsed = state.StopClock();
            var syncReply = state.ParseBuffer(syncElapsed);
            state.ReleaseImmediately();
            return syncReply;
        }
        catch when (!pending)
        {
            state.ReleaseImmediately();
            throw;
        }
    }

    private sealed class AsyncEchoState
    {
        private readonly IcmpProbeRequest _request;
        private readonly AddressFamily _family;
        private readonly IntPtr _icmpHandle;
        private readonly uint _replySize;
        private readonly WindowsAsyncHooks? _hooks;
        private readonly Stopwatch _started = new();
        private readonly TaskCompletionSource<IcmpProbeReply> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private IntPtr _requestBuf;
        private IntPtr _replyBuf;
        private IntPtr _ipOptBuf;
        private IntPtr _srcSockBuf;
        private IntPtr _dstSockBuf;
        private RegisteredWaitHandle? _waitHandle;
        private int _waitUnregistered;
        private int _refs = 2; // 1 for starter, 1 for signaled callback
        private int _freed;

        public ManualResetEvent Event { get; } = new(false);
        public Task<IcmpProbeReply> Task => _tcs.Task;

        public AsyncEchoState(
            IcmpProbeRequest request,
            AddressFamily family,
            IntPtr icmpHandle,
            uint replySize,
            WindowsAsyncHooks? hooks)
        {
            _request = request;
            _family = family;
            _icmpHandle = icmpHandle;
            _replySize = replySize;
            _hooks = hooks;
            Interlocked.Increment(ref _activeAsyncOperations);
        }

        public void AllocateBuffers(IPAddress? source)
        {
            _replyBuf = Marshal.AllocHGlobal((int)_replySize);
            if (_hooks is not null)
                return;

            if (_request.Payload.Length > 0)
            {
                _requestBuf = Marshal.AllocHGlobal(_request.Payload.Length);
                Marshal.Copy(_request.Payload, 0, _requestBuf, _request.Payload.Length);
            }

            var ipOpt = new IpOptionInformation
            {
                Ttl = (byte)Math.Clamp(_request.Ttl, 1, 255),
                Tos = 0,
                Flags = _request.DontFragment ? IpFlagDf : (byte)0,
                OptionsSize = 0,
                OptionsData = IntPtr.Zero
            };
            _ipOptBuf = Marshal.AllocHGlobal(Marshal.SizeOf<IpOptionInformation>());
            Marshal.StructureToPtr(ipOpt, _ipOptBuf, fDeleteOld: false);

            if (_family == AddressFamily.InterNetworkV6)
            {
                var srcSock = BuildSockAddrIn6(source ?? IPAddress.IPv6Any, _request.InterfaceIndex > 0 ? (uint)_request.InterfaceIndex : 0);
                var dstSock = BuildSockAddrIn6(_request.Destination, (uint)_request.Destination.ScopeId);
                var sockSize = Marshal.SizeOf<SockAddrIn6>();
                _srcSockBuf = Marshal.AllocHGlobal(sockSize);
                _dstSockBuf = Marshal.AllocHGlobal(sockSize);
                Marshal.StructureToPtr(srcSock, _srcSockBuf, fDeleteOld: false);
                Marshal.StructureToPtr(dstSock, _dstSockBuf, fDeleteOld: false);
            }
            else
            {
                _srcAddr = source is not null ? BitConverter.ToUInt32(source.GetAddressBytes(), 0) : 0u;
                _dstAddr = BitConverter.ToUInt32(_request.Destination.GetAddressBytes(), 0);
            }
        }

        private uint _srcAddr;
        private uint _dstAddr;

        public void AttachWaitHandle(RegisteredWaitHandle handle)
        {
            _waitHandle = handle;
        }

        public uint StartNative(out uint win32Error)
        {
            _started.Start();
            if (_hooks is not null)
                return _hooks.Start(_request, Event, _replyBuf, _replySize, out win32Error);

            uint ret;
            if (_family == AddressFamily.InterNetworkV6)
            {
                ret = Icmp6SendEcho2Async(
                    _icmpHandle,
                    Event.SafeWaitHandle.DangerousGetHandle(),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    _srcSockBuf,
                    _dstSockBuf,
                    _requestBuf,
                    (ushort)_request.Payload.Length,
                    _ipOptBuf,
                    _replyBuf,
                    _replySize,
                    (uint)Math.Max(1, _request.TimeoutMs));
            }
            else
            {
                ret = IcmpSendEcho2ExAsync(
                    _icmpHandle,
                    Event.SafeWaitHandle.DangerousGetHandle(),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    _srcAddr,
                    _dstAddr,
                    _requestBuf,
                    (ushort)_request.Payload.Length,
                    _ipOptBuf,
                    _replyBuf,
                    _replySize,
                    (uint)Math.Max(1, _request.TimeoutMs));
            }

            win32Error = (uint)Marshal.GetLastWin32Error();
            return ret;
        }

        public double StopClock()
        {
            _started.Stop();
            return _started.Elapsed.TotalMilliseconds;
        }

        public void OnCancelled()
        {
            _tcs.TrySetCanceled();
        }

        public void OnSignaled()
        {
            try
            {
                var elapsedMs = StopClock();
                if (!_tcs.Task.IsCompleted)
                {
                    var reply = ParseBuffer(elapsedMs);
                    _tcs.TrySetResult(reply);
                }
            }
            catch (Exception ex)
            {
                _tcs.TrySetException(ex);
            }
            finally
            {
                ReleaseRef();
            }
        }

        public IcmpProbeReply ParseBuffer(double elapsedMs)
        {
            uint count;
            uint parseErr;
            if (_hooks is not null)
            {
                count = _hooks.Parse(_family, _replyBuf, _replySize, out parseErr);
            }
            else if (_family == AddressFamily.InterNetworkV6)
            {
                count = Icmp6ParseReplies(_replyBuf, _replySize);
                parseErr = count == 0 ? (uint)Marshal.GetLastWin32Error() : 0u;
            }
            else
            {
                count = IcmpParseReplies(_replyBuf, _replySize);
                parseErr = count == 0 ? (uint)Marshal.GetLastWin32Error() : 0u;
            }

            if (count == 0)
                return MapWindowsError(parseErr, _request.Destination.ToString(), elapsedMs);

            if (_family == AddressFamily.InterNetworkV6)
            {
                var hdr = new byte[36];
                Marshal.Copy(_replyBuf, hdr, 0, 36);
                var addrSpan = hdr.AsSpan(6, 16);
                var scopeId = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(22, 4));
                var status = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(28, 4));
                var rttMs = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(32, 4));

                var replyIp = new IPAddress(addrSpan, scopeId);
                var rawReplyAddr = replyIp.Equals(IPAddress.IPv6Any) ? null : replyIp.ToString();
                var replyAddr = rawReplyAddr ?? _request.Destination.ToString();
                var rttDouble = rttMs > 0 ? rttMs : Math.Round(elapsedMs, 2);
                return MapWindowsStatus(status, replyAddr, rawReplyAddr, rttMs, rttDouble, elapsedMs, 0);
            }
            else
            {
                var native = Marshal.PtrToStructure<IcmpEchoReplyNative>(_replyBuf);
                var rawReplyAddr = native.Address == 0
                    ? null
                    : new IPAddress(native.Address).ToString();
                var replyAddr = rawReplyAddr ?? _request.Destination.ToString();
                var rttMs = native.RoundTripTime;
                var rttDouble = rttMs > 0 ? rttMs : Math.Round(elapsedMs, 2);
                return MapWindowsStatus(native.Status, replyAddr, rawReplyAddr, rttMs, rttDouble, elapsedMs, native.Options.Ttl);
            }
        }

        public void ReleaseRef()
        {
            if (Interlocked.Decrement(ref _refs) == 0)
                FreeAll();
        }

        public void ReleaseImmediately()
        {
            FreeAll();
        }

        private void FreeAll()
        {
            if (Interlocked.Exchange(ref _freed, 1) != 0)
                return;

            try
            {
                var wh = _waitHandle;
                if (wh is not null && Interlocked.Exchange(ref _waitUnregistered, 1) == 0)
                    wh.Unregister(null);
            }
            catch
            {
            }

            try { Event.Dispose(); } catch { }

            if (_icmpHandle != IntPtr.Zero && _icmpHandle != new IntPtr(-1))
                IcmpCloseHandle(_icmpHandle);

            if (_requestBuf != IntPtr.Zero) Marshal.FreeHGlobal(_requestBuf);
            if (_replyBuf != IntPtr.Zero) Marshal.FreeHGlobal(_replyBuf);
            if (_ipOptBuf != IntPtr.Zero) Marshal.FreeHGlobal(_ipOptBuf);
            if (_srcSockBuf != IntPtr.Zero) Marshal.FreeHGlobal(_srcSockBuf);
            if (_dstSockBuf != IntPtr.Zero) Marshal.FreeHGlobal(_dstSockBuf);

            Interlocked.Decrement(ref _activeAsyncOperations);
        }
    }

    private static IcmpProbeReply SendV4(IcmpProbeRequest request, IPAddress? source)
    {
        var handle = IcmpCreateFile();
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            var err = Marshal.GetLastWin32Error();
            var needsElev = err == 5;
            return new IcmpProbeReply(
                needsElev ? IcmpEchoStatus.ProtocolForbidden : IcmpEchoStatus.Failed,
                request.Destination.ToString(),
                0,
                0,
                0,
                false,
                false,
                needsElev,
                $"IcmpCreateFile failed (Win32 {err}).");
        }

        try
        {
            var dstBytes = request.Destination.GetAddressBytes();
            var dstAddr = BitConverter.ToUInt32(dstBytes, 0);
            uint srcAddr = 0;
            if (source is not null)
            {
                var srcBytes = source.GetAddressBytes();
                srcAddr = BitConverter.ToUInt32(srcBytes, 0);
            }

            var ipOpt = new IpOptionInformation
            {
                Ttl = (byte)Math.Clamp(request.Ttl, 1, 255),
                Tos = 0,
                Flags = request.DontFragment ? IpFlagDf : (byte)0,
                OptionsSize = 0,
                OptionsData = IntPtr.Zero
            };

            var headerSize = Marshal.SizeOf<IcmpEchoReplyNative>();
            var replySize = (uint)(headerSize + Math.Max(request.Payload.Length, 64) + 64);
            var replyBuffer = new byte[replySize];
            var started = Stopwatch.StartNew();

            var count = IcmpSendEcho2Ex(
                handle,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                srcAddr,
                dstAddr,
                request.Payload,
                (ushort)request.Payload.Length,
                ref ipOpt,
                replyBuffer,
                replySize,
                (uint)Math.Max(1, request.TimeoutMs));

            started.Stop();
            var elapsedMs = started.Elapsed.TotalMilliseconds;

            if (count == 0)
            {
                var winErr = (uint)Marshal.GetLastWin32Error();
                return MapWindowsError(winErr, request.Destination.ToString(), elapsedMs);
            }

            var native = MemoryMarshal.Read<IcmpEchoReplyNative>(replyBuffer);
            var rawReplyAddr = native.Address == 0
                ? null
                : new IPAddress(native.Address).ToString();
            var replyAddr = rawReplyAddr ?? request.Destination.ToString();
            var rttMs = native.RoundTripTime;
            var rttDouble = rttMs > 0 ? rttMs : Math.Round(elapsedMs, 2);

            return MapWindowsStatus(native.Status, replyAddr, rawReplyAddr, rttMs, rttDouble, elapsedMs, native.Options.Ttl);
        }
        finally
        {
            IcmpCloseHandle(handle);
        }
    }

    private static IcmpProbeReply SendV6(IcmpProbeRequest request, IPAddress? source)
    {
        var handle = Icmp6CreateFile();
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            var err = Marshal.GetLastWin32Error();
            var needsElev = err == 5;
            return new IcmpProbeReply(
                needsElev ? IcmpEchoStatus.ProtocolForbidden : IcmpEchoStatus.Failed,
                request.Destination.ToString(),
                0,
                0,
                0,
                false,
                false,
                needsElev,
                $"Icmp6CreateFile failed (Win32 {err}).");
        }

        try
        {
            var srcSock = BuildSockAddrIn6(source ?? IPAddress.IPv6Any, request.InterfaceIndex > 0 ? (uint)request.InterfaceIndex : 0);
            var dstSock = BuildSockAddrIn6(request.Destination, (uint)request.Destination.ScopeId);

            var ipOpt = new IpOptionInformation
            {
                Ttl = (byte)Math.Clamp(request.Ttl, 1, 255),
                Tos = 0,
                Flags = request.DontFragment ? IpFlagDf : (byte)0,
                OptionsSize = 0,
                OptionsData = IntPtr.Zero
            };

            // ICMPV6_ECHO_REPLY is 36 bytes + payload + 8 bytes ICMP error overhead.
            var replySize = (uint)(36 + Math.Max(request.Payload.Length, 64) + 64);
            var replyBuffer = new byte[replySize];
            var started = Stopwatch.StartNew();

            var count = Icmp6SendEcho2(
                handle,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                ref srcSock,
                ref dstSock,
                request.Payload,
                (ushort)request.Payload.Length,
                ref ipOpt,
                replyBuffer,
                replySize,
                (uint)Math.Max(1, request.TimeoutMs));

            started.Stop();
            var elapsedMs = started.Elapsed.TotalMilliseconds;

            if (count == 0)
            {
                var winErr = (uint)Marshal.GetLastWin32Error();
                return MapWindowsError(winErr, request.Destination.ToString(), elapsedMs);
            }

            // IPV6_ADDRESS_EX (Pack=1): port(0..1), flowinfo(2..5), addr(6..21), scope_id(22..25), pad(26..27)
            // Status at offset 28..31, RoundTripTime at offset 32..35.
            var addrSpan = replyBuffer.AsSpan(6, 16);
            var scopeId = BinaryPrimitives.ReadUInt32LittleEndian(replyBuffer.AsSpan(22, 4));
            var status = BinaryPrimitives.ReadUInt32LittleEndian(replyBuffer.AsSpan(28, 4));
            var rttMs = BinaryPrimitives.ReadUInt32LittleEndian(replyBuffer.AsSpan(32, 4));

            var replyIp = new IPAddress(addrSpan, scopeId);
            var rawReplyAddr = replyIp.Equals(IPAddress.IPv6Any) ? null : replyIp.ToString();
            var replyAddr = rawReplyAddr ?? request.Destination.ToString();
            var rttDouble = rttMs > 0 ? rttMs : Math.Round(elapsedMs, 2);

            return MapWindowsStatus(status, replyAddr, rawReplyAddr, rttMs, rttDouble, elapsedMs, 0);
        }
        finally
        {
            IcmpCloseHandle(handle);
        }
    }

    internal static IcmpProbeReply MapWindowsError(uint winErr, string dest, double elapsedMs)
    {
        if (winErr == 10040)
        {
            return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, dest, (long)elapsedMs, Math.Round(elapsedMs, 2), 0, false, true, false, "MessageTooLong")
            {
                TooBigOrigin = PathMtuTooBigOrigin.Local,
                ReplyAddress = null,
                MeasuredElapsedMs = elapsedMs
            };
        }

        if (winErr == IpPacketTooBig)
        {
            return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, dest, (long)elapsedMs, Math.Round(elapsedMs, 2), 0, false, true, false, "PacketTooBig")
            {
                TooBigOrigin = null,
                ReplyAddress = null,
                WindowsTooBig = WindowsTooBigSource.Error,
                MeasuredElapsedMs = elapsedMs
            };
        }

        if (winErr == 5)
            return new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, dest, 0, 0, 0, false, false, true, "Access denied.");
        return MapWindowsStatus(winErr, dest, null, (long)elapsedMs, Math.Round(elapsedMs, 2), elapsedMs, 0);
    }

    internal static IcmpProbeReply MapWindowsStatus(uint status, string? addr, long rttMs, double rttDouble, int ttl)
        => MapWindowsStatus(status, addr, addr, rttMs, rttDouble, rttDouble, ttl);

    internal static IcmpProbeReply MapWindowsStatus(uint status, string? addr, string? rawReplyAddr, long rttMs, double rttDouble, double measuredElapsedMs, int ttl)
    {
        return status switch
        {
            IpSuccess => new IcmpProbeReply(IcmpEchoStatus.Success, addr, rttMs, rttDouble, ttl, false, false, false, null)
            {
                ReplyAddress = rawReplyAddr ?? addr,
                MeasuredElapsedMs = measuredElapsedMs
            },
            IpReqTimedOut => new IcmpProbeReply(IcmpEchoStatus.TimedOut, addr, rttMs, rttDouble, 0, false, false, false, "TimedOut")
            {
                ReplyAddress = null,
                MeasuredElapsedMs = measuredElapsedMs
            },
            IpTtlExpiredTransit or IpTtlExpiredReassem => new IcmpProbeReply(IcmpEchoStatus.TtlExpired, addr, rttMs, rttDouble, ttl, false, false, false, "TtlExpired")
            {
                ReplyAddress = rawReplyAddr,
                MeasuredElapsedMs = measuredElapsedMs
            },
            IpPacketTooBig => new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, true, false, "PacketTooBig")
            {
                TooBigOrigin = null,
                ReplyAddress = rawReplyAddr,
                WindowsTooBig = WindowsTooBigSource.ReplyStatus,
                MeasuredElapsedMs = measuredElapsedMs
            },
            IpDestNetUnreachable or IpDestHostUnreachable or IpDestProtUnreachable or IpDestPortUnreachable
                or IpDestUnreachable or IpDestNoRoute or IpDestAddrUnreachable =>
                new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, false, false, $"Unreachable({status})")
                {
                    ReplyAddress = rawReplyAddr,
                    MeasuredElapsedMs = measuredElapsedMs
                },
            _ => new IcmpProbeReply(IcmpEchoStatus.Failed, addr, rttMs, rttDouble, ttl, false, false, false, $"Win32({status})")
            {
                ReplyAddress = rawReplyAddr,
                MeasuredElapsedMs = measuredElapsedMs
            }
        };
    }

    private static SockAddrIn6 BuildSockAddrIn6(IPAddress address, uint scopeId)
    {
        var sock = new SockAddrIn6
        {
            Family = 23,
            Port = 0,
            FlowInfo = 0,
            ScopeId = scopeId
        };
        var bytes = address.GetAddressBytes();
        sock.Addr0 = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(0, 8));
        sock.Addr1 = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8, 8));
        return sock;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IpOptionInformation
    {
        public byte Ttl;
        public byte Tos;
        public byte Flags;
        public byte OptionsSize;
        public IntPtr OptionsData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IcmpEchoReplyNative
    {
        public uint Address;
        public uint Status;
        public uint RoundTripTime;
        public ushort DataSize;
        public ushort Reserved;
        public IntPtr Data;
        public IpOptionInformation Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SockAddrIn6
    {
        public ushort Family;
        public ushort Port;
        public uint FlowInfo;
        public ulong Addr0;
        public ulong Addr1;
        public uint ScopeId;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern IntPtr IcmpCreateFile();

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern IntPtr Icmp6CreateFile();

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern bool IcmpCloseHandle(IntPtr icmpHandle);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint IcmpSendEcho2Ex(
        IntPtr icmpHandle,
        IntPtr eventHandle,
        IntPtr apcRoutine,
        IntPtr apcContext,
        uint sourceAddress,
        uint destinationAddress,
        byte[] requestData,
        ushort requestSize,
        ref IpOptionInformation requestOptions,
        byte[] replyBuffer,
        uint replySize,
        uint timeout);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint Icmp6SendEcho2(
        IntPtr icmpHandle,
        IntPtr eventHandle,
        IntPtr apcRoutine,
        IntPtr apcContext,
        ref SockAddrIn6 sourceAddress,
        ref SockAddrIn6 destinationAddress,
        byte[] requestData,
        ushort requestSize,
        ref IpOptionInformation requestOptions,
        byte[] replyBuffer,
        uint replySize,
        uint timeout);

    [DllImport("iphlpapi.dll", EntryPoint = "IcmpSendEcho2Ex", SetLastError = true)]
    private static extern uint IcmpSendEcho2ExAsync(
        IntPtr icmpHandle,
        IntPtr eventHandle,
        IntPtr apcRoutine,
        IntPtr apcContext,
        uint sourceAddress,
        uint destinationAddress,
        IntPtr requestData,
        ushort requestSize,
        IntPtr requestOptions,
        IntPtr replyBuffer,
        uint replySize,
        uint timeout);

    [DllImport("iphlpapi.dll", EntryPoint = "Icmp6SendEcho2", SetLastError = true)]
    private static extern uint Icmp6SendEcho2Async(
        IntPtr icmpHandle,
        IntPtr eventHandle,
        IntPtr apcRoutine,
        IntPtr apcContext,
        IntPtr sourceAddress,
        IntPtr destinationAddress,
        IntPtr requestData,
        ushort requestSize,
        IntPtr requestOptions,
        IntPtr replyBuffer,
        uint replySize,
        uint timeout);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint IcmpParseReplies(IntPtr replyBuffer, uint replySize);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint Icmp6ParseReplies(IntPtr replyBuffer, uint replySize);
}

internal sealed class RawSocketSequenceGate
{
    private readonly ConcurrentDictionary<uint, SemaphoreSlim> _locks = new();

    public static uint Key(ushort id, ushort seq) => ((uint)id << 16) | seq;

    public async Task<IDisposable> AcquireAsync(ushort id, ushort seq, CancellationToken token)
    {
        var sem = _locks.GetOrAdd(Key(id, seq), static _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(token).ConfigureAwait(false);
        return new Releaser(sem);
    }

    private sealed class Releaser(SemaphoreSlim sem) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                sem.Release();
        }
    }
}

internal sealed class LinuxIcmpTransport : IIcmpTransport
{
    public static readonly LinuxIcmpTransport Instance = new();
    internal static readonly RawSocketSequenceGate RawSequenceGate = new();

    public string? CheckAccess(AddressFamily family)
    {
        var icmp = family == AddressFamily.InterNetworkV6 ? ProtocolType.IcmpV6 : ProtocolType.Icmp;
        using var socket = OpenSocket(family, icmp, out _, out var openError);
        return socket is null ? openError : null;
    }

    public async Task<IcmpProbeReply> SendSampleAsync(IcmpProbeRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var family = request.Destination.AddressFamily;
        var icmp = family == AddressFamily.InterNetworkV6 ? ProtocolType.IcmpV6 : ProtocolType.Icmp;

        Socket? socket = null;
        var isDgram = false;
        try
        {
            socket = OpenSocket(family, icmp, out isDgram, out var openError);
            if (socket is null)
            {
                return new IcmpProbeReply(
                    IcmpEchoStatus.ProtocolForbidden,
                    request.Destination.ToString(),
                    0, 0, 0, false, false, true, openError);
            }

            socket.Blocking = false;
            EnableErrorQueue(socket, family);
            EgressBind.Apply(socket, request.InterfaceIndex, request.SourceAddress);
            socket.Ttl = (short)Math.Clamp(request.Ttl, 1, 255);
            EgressBind.ApplyDontFragment(socket, family, request.DontFragment);

            var id = (ushort)((Environment.ProcessId ^ request.Sequence) & 0xFFFF);
            var seq = (ushort)request.Sequence;
            using var rawGuard = !isDgram
                ? await RawSequenceGate.AcquireAsync(id, seq, token).ConfigureAwait(false)
                : null;
            var packet = IcmpTransportFactory.BuildEchoPacket(family, id, seq, request.Payload);
            var started = Stopwatch.StartNew();

            try
            {
                await socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(request.Destination, 0), token).ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
            {
                var eq = TryReadErrorQueue(socket, family, started.Elapsed, out var eqErrReply) ? eqErrReply : null;
                return MapMessageSizeError(isSend: true, eq, request.Destination.ToString(), started.Elapsed);
            }

            var receive = new byte[Math.Max(packet.Length + 128, 256)];
            var anyEp = new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
            using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
            timed.CancelAfter(Math.Max(1, request.TimeoutMs));

            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (TryReadErrorQueue(socket, family, started.Elapsed, out var errReply))
                    return errReply;

                SocketReceiveFromResult got;
                try
                {
                    got = await socket.ReceiveFromAsync(receive, SocketFlags.None, anyEp, timed.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    if (TryReadErrorQueue(socket, family, started.Elapsed, out errReply))
                        return errReply;
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), started.ElapsedMilliseconds, Math.Round(started.Elapsed.TotalMilliseconds, 2), 0, false, false, false, "TimedOut");
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
                {
                    var eq = TryReadErrorQueue(socket, family, started.Elapsed, out var eqErrReply) ? eqErrReply : null;
                    return MapMessageSizeError(isSend: false, eq, request.Destination.ToString(), started.Elapsed);
                }
                catch (SocketException)
                {
                    if (TryReadErrorQueue(socket, family, started.Elapsed, out errReply))
                        return errReply;
                    if (timed.IsCancellationRequested)
                        return new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), started.ElapsedMilliseconds, Math.Round(started.Elapsed.TotalMilliseconds, 2), 0, false, false, false, "TimedOut");
                    continue;
                }

                var remote = (got.RemoteEndPoint as IPEndPoint)?.Address;
                var parsed = ParseLinuxPacket(receive.AsSpan(0, got.ReceivedBytes), family, isDgram, id, seq, started.Elapsed, remote);
                if (parsed is not null)
                    return parsed;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex) when (IcmpEchoEngine.IsForbidden(ex))
        {
            return new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, request.Destination.ToString(), 0, 0, 0, false, false, true, ex.Message);
        }
        catch (SocketException ex)
        {
            return new IcmpProbeReply(IcmpEchoStatus.Failed, request.Destination.ToString(), 0, 0, 0, false, false, false, ex.Message);
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private const int IpRecverr = 11;
    private const int Ipv6Recverr = 25;
    private const int MsgErrQueue = 0x2000;
    private const int MsgDontWait = 0x40;
    private const int SolIp = 0;
    private const int SolIpv6 = 41;
    private const byte SoEeOriginLocal = 1;
    private const byte SoEeOriginIcmp = 2;
    private const byte SoEeOriginIcmp6 = 3;
    private const uint LinuxEmsgsize = 90;

    public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var family = request.Destination.AddressFamily;
        var icmp = family == AddressFamily.InterNetworkV6 ? ProtocolType.IcmpV6 : ProtocolType.Icmp;

        Socket? socket = null;
        var isDgram = false;
        try
        {
            socket = OpenSocket(family, icmp, out isDgram, out var openError);
            if (socket is null)
            {
                return new IcmpProbeReply(
                    IcmpEchoStatus.ProtocolForbidden,
                    request.Destination.ToString(),
                    0,
                    0,
                    0,
                    false,
                    false,
                    true,
                    openError);
            }

            EnableErrorQueue(socket, family);
            EgressBind.Apply(socket, request.InterfaceIndex, request.SourceAddress);
            socket.Ttl = (short)Math.Clamp(request.Ttl, 1, 255);
            EgressBind.ApplyDontFragment(socket, family, request.DontFragment);

            var id = (ushort)((Environment.ProcessId ^ request.Sequence) & 0xFFFF);
            var seq = (ushort)request.Sequence;
            using var rawGuard = !isDgram
                ? await RawSequenceGate.AcquireAsync(id, seq, token).ConfigureAwait(false)
                : null;
            var packet = IcmpTransportFactory.BuildEchoPacket(family, id, seq, request.Payload);
            var started = Stopwatch.StartNew();

            try
            {
                await socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(request.Destination, 0), token).ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
            {
                var eq = TryReadErrorQueue(socket, family, started.Elapsed, out var eqErrReply) ? eqErrReply : null;
                return MapMessageSizeError(isSend: true, eq, request.Destination.ToString(), started.Elapsed);
            }

            var receive = new byte[Math.Max(packet.Length + 128, 256)];
            var anyEp = new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
            var deadline = started.ElapsedMilliseconds + request.TimeoutMs;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                var remainingMs = (int)(deadline - started.ElapsedMilliseconds);
                if (remainingMs <= 0)
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), started.ElapsedMilliseconds, Math.Round(started.Elapsed.TotalMilliseconds, 2), 0, false, false, false, "TimedOut");

                // Check error queue first (ICMP time-exceeded, unreachable, packet-too-big).
                if (TryReadErrorQueue(socket, family, started.Elapsed, out var errReply))
                    return errReply;

                var waitUs = Math.Min(remainingMs, 25) * 1000;
                if (socket.Poll(waitUs, SelectMode.SelectError))
                {
                    if (TryReadErrorQueue(socket, family, started.Elapsed, out errReply))
                        return errReply;
                }

                if (socket.Poll(0, SelectMode.SelectRead))
                {
                    EndPoint remoteEp = anyEp;
                    int got;
                    try
                    {
                        got = socket.ReceiveFrom(receive, 0, receive.Length, SocketFlags.None, ref remoteEp);
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
                    {
                        var eq = TryReadErrorQueue(socket, family, started.Elapsed, out var eqErrReply) ? eqErrReply : null;
                        return MapMessageSizeError(isSend: false, eq, request.Destination.ToString(), started.Elapsed);
                    }
                    catch (SocketException)
                    {
                        if (TryReadErrorQueue(socket, family, started.Elapsed, out errReply))
                            return errReply;
                        continue;
                    }

                    var remote = (remoteEp as IPEndPoint)?.Address;
                    var parsed = ParseLinuxPacket(receive.AsSpan(0, got), family, isDgram, id, seq, started.Elapsed, remote);
                    if (parsed is not null)
                        return parsed;
                }

                await Task.Delay(1, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex) when (IcmpEchoEngine.IsForbidden(ex))
        {
            return new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, request.Destination.ToString(), 0, 0, 0, false, false, true, ex.Message);
        }
        catch (SocketException ex)
        {
            return new IcmpProbeReply(IcmpEchoStatus.Failed, request.Destination.ToString(), 0, 0, 0, false, false, false, ex.Message);
        }
        finally
        {
            socket?.Dispose();
        }
    }

    internal static Socket? OpenSocket(AddressFamily family, ProtocolType icmp, out bool isDgram, out string error)
    {
        try
        {
            isDgram = true;
            error = string.Empty;
            return new Socket(family, SocketType.Dgram, icmp);
        }
        catch (SocketException)
        {
            // Fall back to raw socket only when the process has the right to open one (R-05).
        }

        try
        {
            isDgram = false;
            error = string.Empty;
            return new Socket(family, SocketType.Raw, icmp);
        }
        catch (SocketException ex)
        {
            isDgram = false;
            error = $"ICMP socket refused ({ex.SocketErrorCode}). Configure net.ipv4.ping_group_range or grant CAP_NET_RAW, or enable privileged mode.";
            return null;
        }
    }

    internal static void EnableErrorQueue(Socket socket, AddressFamily family)
    {
        try
        {
            if (family == AddressFamily.InterNetworkV6)
                socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)Ipv6Recverr, 1);
            else
                socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IpRecverr, 1);
        }
        catch (SocketException)
        {
        }
    }

    internal static bool TryReadErrorQueue(Socket socket, AddressFamily family, TimeSpan elapsed, out IcmpProbeReply reply)
    {
        reply = null!;
        if (!OperatingSystem.IsLinux())
            return false;

        var fd = (int)socket.Handle;
        var dataBuf = Marshal.AllocHGlobal(256);
        var ctrlBuf = Marshal.AllocHGlobal(512);
        var iovBuf = Marshal.AllocHGlobal(Marshal.SizeOf<Iovec>());
        try
        {
            var iov = new Iovec { Base = dataBuf, Len = (nuint)256 };
            Marshal.StructureToPtr(iov, iovBuf, false);

            var msg = new MsgHdr
            {
                Name = IntPtr.Zero,
                NameLen = 0,
                Iov = iovBuf,
                IovLen = 1,
                Control = ctrlBuf,
                ControlLen = 512,
                Flags = 0
            };

            var n = LinuxRecvMsg(fd, ref msg, MsgErrQueue | MsgDontWait);
            if (n < 0 || msg.ControlLen == 0)
                return false;

            var ctrlLen = (int)Math.Min(msg.ControlLen, 512);
            var ctrlBytes = new byte[ctrlLen];
            Marshal.Copy(ctrlBuf, ctrlBytes, 0, ctrlLen);

            var parsed = ParseLinuxErrorQueue(ctrlBytes, family, elapsed);
            if (parsed is null)
                return false;

            reply = parsed;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(iovBuf);
            Marshal.FreeHGlobal(ctrlBuf);
            Marshal.FreeHGlobal(dataBuf);
        }
    }

    /// <summary>
    /// Parses a Linux cmsg control buffer returned by recvmsg(..., MSG_ERRQUEUE).
    /// Testable directly with recorded fixtures on every platform (U-04, U-22).
    /// </summary>
    internal static IcmpProbeReply? ParseLinuxErrorQueue(ReadOnlySpan<byte> control, AddressFamily family, TimeSpan elapsed)
    {
        var align = IntPtr.Size;
        var headerSize = align + 8; // nuint cmsg_len + int cmsg_level + int cmsg_type
        var offset = 0;

        while (offset + headerSize <= control.Length)
        {
            var cmsgLen = align == 8
                ? (int)BinaryPrimitives.ReadUInt64LittleEndian(control.Slice(offset, 8))
                : (int)BinaryPrimitives.ReadUInt32LittleEndian(control.Slice(offset, 4));
            if (cmsgLen < headerSize || offset + cmsgLen > control.Length)
                break;

            var level = BinaryPrimitives.ReadInt32LittleEndian(control.Slice(offset + align, 4));
            var type = BinaryPrimitives.ReadInt32LittleEndian(control.Slice(offset + align + 4, 4));

            if ((level == SolIp && type == IpRecverr) || (level == SolIpv6 && type == Ipv6Recverr))
            {
                var data = control.Slice(offset + headerSize, cmsgLen - headerSize);
                return ParseSockExtendedErr(data, family, elapsed);
            }

            var step = (cmsgLen + align - 1) & ~(align - 1);
            if (step <= 0)
                break;
            offset += step;
        }

        return null;
    }

    internal static IcmpProbeReply? ParseSockExtendedErr(ReadOnlySpan<byte> data, AddressFamily family, TimeSpan elapsed)
    {
        // struct sock_extended_err (16 bytes):
        // 0..3: ee_errno (uint)
        // 4: ee_origin (byte)
        // 5: ee_type (byte)
        // 6: ee_code (byte)
        // 7: ee_pad (byte)
        // 8..11: ee_info (uint)
        // 12..15: ee_data (uint)
        // 16..: sockaddr_in or sockaddr_in6
        if (data.Length < 16)
            return null;

        var eeErrno = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4));
        var eeOrigin = data[4];
        var eeType = data[5];
        var eeCode = data[6];
        var eeInfo = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));

        string? offender = null;
        if (eeOrigin == SoEeOriginIcmp && data.Length >= 24)
            offender = new IPAddress(data.Slice(20, 4)).ToString();
        else if (eeOrigin == SoEeOriginIcmp6 && data.Length >= 40)
            offender = new IPAddress(data.Slice(24, 16)).ToString();

        var rttMs = (long)elapsed.TotalMilliseconds;
        var rttDouble = Math.Round(elapsed.TotalMilliseconds, 2);

        if (eeOrigin == SoEeOriginLocal && eeErrno == LinuxEmsgsize)
            return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, offender, rttMs, rttDouble, 0, false, true, false, $"MessageTooLong(mtu={eeInfo})")
            {
                TooBigOrigin = PathMtuTooBigOrigin.Local,
                ReplyAddress = null
            };

        if (eeOrigin == SoEeOriginIcmp)
        {
            if (eeType == 11)
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, offender, rttMs, rttDouble, 0, false, false, false, "TtlExpired") { ReplyAddress = offender };
            if (eeType == 3 && eeCode == 4)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, offender, rttMs, rttDouble, 0, false, true, false, $"FragmentationNeeded(mtu={eeInfo})")
                {
                    TooBigOrigin = PathMtuTooBigOrigin.Path,
                    ReplyAddress = offender
                };
            if (eeType == 3)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, offender, rttMs, rttDouble, 0, false, false, false, $"Unreachable(code={eeCode})") { ReplyAddress = offender };
        }

        if (eeOrigin == SoEeOriginIcmp6)
        {
            if (eeType == 3)
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, offender, rttMs, rttDouble, 0, false, false, false, "TtlExpired") { ReplyAddress = offender };
            if (eeType == 2)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, offender, rttMs, rttDouble, 0, false, true, false, $"PacketTooBig(mtu={eeInfo})")
                {
                    TooBigOrigin = PathMtuTooBigOrigin.Path,
                    ReplyAddress = offender
                };
            if (eeType == 1)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, offender, rttMs, rttDouble, 0, false, false, false, $"Unreachable(code={eeCode})") { ReplyAddress = offender };
        }

        return null;
    }

    internal static IcmpProbeReply? ParseLinuxPacket(
        ReadOnlySpan<byte> raw,
        AddressFamily family,
        bool isDgram,
        ushort expectedId,
        ushort expectedSeq,
        TimeSpan elapsed,
        IPAddress? remote)
    {
        var ttl = 0;
        var icmp = raw;
        if (!isDgram && family == AddressFamily.InterNetwork && raw.Length >= 20 && (raw[0] >> 4) == 4)
        {
            var ihl = (raw[0] & 0x0F) * 4;
            if (ihl < 20 || raw.Length < ihl + 8)
                return null;
            ttl = raw[8];
            icmp = raw[ihl..];
        }

        if (icmp.Length < 8)
            return null;

        var type = icmp[0];
        var code = icmp[1];
        var id = BinaryPrimitives.ReadUInt16BigEndian(icmp.Slice(4, 2));
        var seq = BinaryPrimitives.ReadUInt16BigEndian(icmp.Slice(6, 2));
        var addr = remote?.ToString();
        var rttMs = (long)elapsed.TotalMilliseconds;
        var rttDouble = Math.Round(elapsed.TotalMilliseconds, 2);

        if (family == AddressFamily.InterNetwork)
        {
            if (type == 0)
            {
                // On Linux DGRAM ICMP sockets, the kernel rewrites the ICMP identifier; match by sequence (R-05).
                if (seq != expectedSeq)
                    return null;
                if (!isDgram && id != expectedId)
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.Success, addr, rttMs, rttDouble, ttl, false, false, false, null) { ReplyAddress = addr };
            }

            if (type == 11)
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, addr, rttMs, rttDouble, ttl, false, false, false, "TtlExpired") { ReplyAddress = addr };
            if (type == 3 && code == 4)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, true, false, "FragmentationNeeded")
                {
                    TooBigOrigin = PathMtuTooBigOrigin.Path,
                    ReplyAddress = addr
                };
            if (type == 3)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, false, false, $"Unreachable(code={code})") { ReplyAddress = addr };
        }
        else
        {
            if (type == 129)
            {
                if (seq != expectedSeq)
                    return null;
                if (!isDgram && id != expectedId)
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.Success, addr, rttMs, rttDouble, ttl, false, false, false, null) { ReplyAddress = addr };
            }

            if (type == 3)
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, addr, rttMs, rttDouble, ttl, false, false, false, "TtlExpired") { ReplyAddress = addr };
            if (type == 2)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, true, false, "PacketTooBig")
                {
                    TooBigOrigin = PathMtuTooBigOrigin.Path,
                    ReplyAddress = addr
                };
            if (type == 1)
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, false, false, $"Unreachable(code={code})") { ReplyAddress = addr };
        }

        return null;
    }

    internal static IcmpProbeReply MapMessageSizeError(
        bool isSend,
        IcmpProbeReply? errorQueueReply,
        string destination,
        TimeSpan elapsed)
    {
        if (errorQueueReply is { IsTooBig: true })
            return errorQueueReply;

        var rttMs = (long)elapsed.TotalMilliseconds;
        var rttDouble = Math.Round(elapsed.TotalMilliseconds, 2);
        return new IcmpProbeReply(
            IcmpEchoStatus.DestinationUnreachable,
            destination,
            rttMs,
            rttDouble,
            0,
            false,
            true,
            false,
            "MessageTooLong")
        {
            TooBigOrigin = isSend ? PathMtuTooBigOrigin.Local : PathMtuTooBigOrigin.Unknown,
            ReplyAddress = null,
            MeasuredElapsedMs = elapsed.TotalMilliseconds
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Iovec
    {
        public IntPtr Base;
        public nuint Len;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsgHdr
    {
        public IntPtr Name;
        public uint NameLen;
        public IntPtr Iov;
        public nuint IovLen;
        public IntPtr Control;
        public nuint ControlLen;
        public int Flags;
    }

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static extern nint LinuxRecvMsg(int sockfd, ref MsgHdr msg, int flags);
}

internal sealed class MacIcmpTransport : IIcmpTransport
{
    public static readonly MacIcmpTransport Instance = new();

    public string? CheckAccess(AddressFamily family)
    {
        var icmp = family == AddressFamily.InterNetworkV6 ? ProtocolType.IcmpV6 : ProtocolType.Icmp;
        try
        {
            using var socket = new Socket(family, SocketType.Dgram, icmp);
            return null;
        }
        catch (SocketException ex)
        {
            return $"macOS ICMP datagram socket refused ({ex.SocketErrorCode}). Enable privileged mode.";
        }
    }

    public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var family = request.Destination.AddressFamily;
        var icmp = family == AddressFamily.InterNetworkV6 ? ProtocolType.IcmpV6 : ProtocolType.Icmp;

        Socket? socket = null;
        try
        {
            try
            {
                socket = new Socket(family, SocketType.Dgram, icmp);
            }
            catch (SocketException ex)
            {
                return new IcmpProbeReply(
                    IcmpEchoStatus.ProtocolForbidden,
                    request.Destination.ToString(),
                    0,
                    0,
                    0,
                    false,
                    false,
                    true,
                    $"macOS ICMP datagram socket refused ({ex.SocketErrorCode}). Enable privileged mode.");
            }

            EgressBind.Apply(socket, request.InterfaceIndex, request.SourceAddress);
            socket.Ttl = (short)Math.Clamp(request.Ttl, 1, 255);
            EgressBind.ApplyDontFragment(socket, family, request.DontFragment);

            var id = (ushort)((Environment.ProcessId ^ request.Sequence) & 0xFFFF);
            var seq = (ushort)request.Sequence;
            var packet = IcmpTransportFactory.BuildEchoPacket(family, id, seq, request.Payload);
            var started = Stopwatch.StartNew();

            try
            {
                await socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(request.Destination, 0), token).ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
            {
                return LinuxIcmpTransport.MapMessageSizeError(isSend: true, null, request.Destination.ToString(), started.Elapsed);
            }

            var receive = new byte[Math.Max(packet.Length + 128, 256)];
            var anyEp = new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
            using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
            timed.CancelAfter(request.TimeoutMs);

            while (true)
            {
                SocketReceiveFromResult got;
                try
                {
                    got = await socket.ReceiveFromAsync(receive, SocketFlags.None, anyEp, timed.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), started.ElapsedMilliseconds, Math.Round(started.Elapsed.TotalMilliseconds, 2), 0, false, false, false, "TimedOut");
                }

                var remote = (got.RemoteEndPoint as IPEndPoint)?.Address;
                var parsed = ParseMacReply(receive.AsSpan(0, got.ReceivedBytes), family, id, seq, started.Elapsed, remote);
                if (parsed is not null)
                    return parsed;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex) when (IcmpEchoEngine.IsForbidden(ex))
        {
            return new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, request.Destination.ToString(), 0, 0, 0, false, false, true, ex.Message);
        }
        catch (SocketException ex)
        {
            return new IcmpProbeReply(IcmpEchoStatus.Failed, request.Destination.ToString(), 0, 0, 0, false, false, false, ex.Message);
        }
        finally
        {
            socket?.Dispose();
        }
    }

    /// <summary>
    /// Parses a macOS ICMP datagram packet (including Time Exceeded and Unreachable).
    /// Testable directly with recorded fixtures on every platform (U-05, U-22).
    /// </summary>
    internal static IcmpProbeReply? ParseMacReply(
        ReadOnlySpan<byte> raw,
        AddressFamily family,
        ushort expectedId,
        ushort expectedSeq,
        TimeSpan elapsed,
        IPAddress? remote)
    {
        var ttl = 0;
        var icmp = raw;
        if (family == AddressFamily.InterNetwork && raw.Length >= 20 && (raw[0] >> 4) == 4)
        {
            var ihl = (raw[0] & 0x0F) * 4;
            if (ihl < 20 || raw.Length < ihl + 8)
                return null;
            ttl = raw[8];
            icmp = raw[ihl..];
        }

        if (icmp.Length < 8)
            return null;

        var type = icmp[0];
        var code = icmp[1];
        var id = BinaryPrimitives.ReadUInt16BigEndian(icmp.Slice(4, 2));
        var seq = BinaryPrimitives.ReadUInt16BigEndian(icmp.Slice(6, 2));
        var addr = remote?.ToString();
        var rttMs = (long)elapsed.TotalMilliseconds;
        var rttDouble = Math.Round(elapsed.TotalMilliseconds, 2);

        if (family == AddressFamily.InterNetwork)
        {
            if (type == 0)
            {
                if (id != expectedId || seq != expectedSeq)
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.Success, addr, rttMs, rttDouble, ttl, false, false, false, null) { ReplyAddress = addr };
            }

            if (type == 11)
            {
                if (!MatchesEmbeddedEcho(icmp[8..], family, expectedId, expectedSeq))
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, addr, rttMs, rttDouble, ttl, false, false, false, "TtlExpired") { ReplyAddress = addr };
            }

            if (type == 3)
            {
                if (!MatchesEmbeddedEcho(icmp[8..], family, expectedId, expectedSeq))
                    return null;
                var tooBig = code == 4;
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, tooBig, false, tooBig ? "FragmentationNeeded" : $"Unreachable(code={code})")
                {
                    TooBigOrigin = tooBig ? PathMtuTooBigOrigin.Path : null,
                    ReplyAddress = addr
                };
            }
        }
        else
        {
            if (type == 129)
            {
                if (id != expectedId || seq != expectedSeq)
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.Success, addr, rttMs, rttDouble, ttl, false, false, false, null) { ReplyAddress = addr };
            }

            if (type == 3)
            {
                if (!MatchesEmbeddedEcho(icmp[8..], family, expectedId, expectedSeq))
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, addr, rttMs, rttDouble, ttl, false, false, false, "TtlExpired") { ReplyAddress = addr };
            }

            if (type == 2)
            {
                if (!MatchesEmbeddedEcho(icmp[8..], family, expectedId, expectedSeq))
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, true, false, "PacketTooBig")
                {
                    TooBigOrigin = PathMtuTooBigOrigin.Path,
                    ReplyAddress = addr
                };
            }

            if (type == 1)
            {
                if (!MatchesEmbeddedEcho(icmp[8..], family, expectedId, expectedSeq))
                    return null;
                return new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, ttl, false, false, false, $"Unreachable(code={code})") { ReplyAddress = addr };
            }
        }

        return null;
    }

    private static bool MatchesEmbeddedEcho(ReadOnlySpan<byte> inner, AddressFamily family, ushort expectedId, ushort expectedSeq)
    {
        if (inner.Length == 0)
            return true;

        int headerLen;
        if (family == AddressFamily.InterNetwork)
        {
            if (inner.Length < 28 || (inner[0] >> 4) != 4)
                return true;
            headerLen = (inner[0] & 0x0F) * 4;
        }
        else
        {
            if (inner.Length < 48 || (inner[0] >> 4) != 6)
                return true;
            headerLen = 40;
        }

        if (inner.Length < headerLen + 8)
            return true;

        var innerIcmp = inner[headerLen..];
        var innerId = BinaryPrimitives.ReadUInt16BigEndian(innerIcmp.Slice(4, 2));
        var innerSeq = BinaryPrimitives.ReadUInt16BigEndian(innerIcmp.Slice(6, 2));
        return innerId == expectedId && innerSeq == expectedSeq;
    }
}
