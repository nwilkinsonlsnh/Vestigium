using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vestigium.Helpers.Network.Elevated;

internal readonly record struct UnixPeerCredentials(int Pid, uint Uid, uint Gid);

internal static class PeerCheck
{
    public static bool TryGetWindowsPipeClientPid(SafePipeHandle pipeHandle, out int clientPid)
    {
        clientPid = 0;
        if (!OperatingSystem.IsWindows())
            return false;

        if (!GetNamedPipeClientProcessId(pipeHandle, out var pid))
            return false;

        clientPid = unchecked((int)pid);
        return clientPid > 0;
    }

    public static bool TryGetWindowsPipeServerPid(SafePipeHandle pipeHandle, out int serverPid)
    {
        serverPid = 0;
        if (!OperatingSystem.IsWindows())
            return false;

        if (!GetNamedPipeServerProcessId(pipeHandle, out var pid))
            return false;

        serverPid = unchecked((int)pid);
        return serverPid > 0;
    }

    public static bool TryGetUnixPeerCredentials(Socket socket, out UnixPeerCredentials credentials)
    {
        credentials = default;
        if (OperatingSystem.IsLinux())
            return TryGetLinuxPeerCredentials(socket, out credentials);
        if (OperatingSystem.IsMacOS())
            return TryGetMacPeerCredentials(socket, out credentials);
        return false;
    }

    public static uint GetCurrentUid()
    {
        if (OperatingSystem.IsLinux())
            return LinuxGetUid();
        if (OperatingSystem.IsMacOS())
            return MacGetUid();
        return 0;
    }

    public static uint GetCurrentEffectiveUid()
    {
        if (OperatingSystem.IsLinux())
            return LinuxGetEuid();
        if (OperatingSystem.IsMacOS())
            return MacGetEuid();
        return 0;
    }

    public static uint? GetExpectedClientUidFromEnvironment()
    {
        var sudoUid = Environment.GetEnvironmentVariable("SUDO_UID");
        if (!string.IsNullOrWhiteSpace(sudoUid) && uint.TryParse(sudoUid, out var parsedSudo))
            return parsedSudo;

        var pkexecUid = Environment.GetEnvironmentVariable("PKEXEC_UID");
        if (!string.IsNullOrWhiteSpace(pkexecUid) && uint.TryParse(pkexecUid, out var parsedPkexec))
            return parsedPkexec;

        return null;
    }

    public static bool IsHelperPeerAccepted(UnixPeerCredentials peer, int expectedClientPid, uint expectedClientUid)
        => peer.Pid == expectedClientPid && peer.Uid == expectedClientUid;

    public static bool IsClientPeerAccepted(UnixPeerCredentials peer, bool expectRoot, int? expectedHelperPid, uint? allowedSameUserUid = null)
    {
        if (expectRoot)
            return peer.Uid == 0;

        if (expectedHelperPid is { } pid && peer.Pid != pid)
            return false;

        if (allowedSameUserUid is { } uid)
            return peer.Uid == uid || peer.Uid == 0;

        return true;
    }

    public static void DetachFromTerminalProcessGroup()
    {
        if (OperatingSystem.IsLinux())
            _ = LinuxSetSid();
        else if (OperatingSystem.IsMacOS())
            _ = MacSetSid();
    }

    public static bool IsRootOwnedSafeDirectory(string directoryPath)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(directoryPath))
            return false;

        try
        {
            var mode = File.GetUnixFileMode(directoryPath);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
                return false;

            // Check owner uid == 0 via statx/stat or /proc isn't needed; use libc stat via FileInfo?
            // .NET doesn't expose uid directly, so call libc lstat.
            return TryGetLinuxFileOwnerUid(directoryPath, out var uid) && uid == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetLinuxPeerCredentials(Socket socket, out UnixPeerCredentials credentials)
    {
        credentials = default;
        const int solSocket = 1;
        const int soPeerCred = 17;

        var handle = socket.SafeHandle;
        var addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            var fd = (int)handle.DangerousGetHandle();
            var cred = default(LinuxUCred);
            var len = Marshal.SizeOf<LinuxUCred>();
            if (LinuxGetSockOpt(fd, solSocket, soPeerCred, ref cred, ref len) != 0)
                return false;

            credentials = new UnixPeerCredentials(cred.Pid, cred.Uid, cred.Gid);
            return true;
        }
        finally
        {
            if (addedRef)
                handle.DangerousRelease();
        }
    }

    private static bool TryGetMacPeerCredentials(Socket socket, out UnixPeerCredentials credentials)
    {
        credentials = default;
        const int solLocal = 0;
        const int localPeerCred = 0x001;
        const int localPeerPid = 0x002;

        var handle = socket.SafeHandle;
        var addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            var fd = (int)handle.DangerousGetHandle();

            var xucred = new MacXUCred();
            var xucredLen = Marshal.SizeOf<MacXUCred>();
            if (MacGetSockOptCred(fd, solLocal, localPeerCred, ref xucred, ref xucredLen) != 0)
                return false;

            var pid = 0;
            var pidLen = sizeof(int);
            if (MacGetSockOptPid(fd, solLocal, localPeerPid, ref pid, ref pidLen) != 0)
                return false;

            credentials = new UnixPeerCredentials(pid, xucred.Uid, xucred.Gid0);
            return true;
        }
        finally
        {
            if (addedRef)
                handle.DangerousRelease();
        }
    }

    private static bool TryGetLinuxFileOwnerUid(string path, out uint uid)
    {
        uid = uint.MaxValue;
        // Use statx (available on Linux 4.11+, arch-independent struct layout).
        const int atFdCwd = -100;
        const int atSymlinkNoFollow = 0x100;
        const uint statxUid = 0x00000008u;

        var buf = new byte[256];
        if (LinuxStatx(atFdCwd, path, atSymlinkNoFollow, statxUid, buf) != 0)
            return false;

        // struct statx: stx_uid is at byte offset 28 (uint32).
        uid = BitConverter.ToUInt32(buf, 28);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxUCred
    {
        public int Pid;
        public uint Uid;
        public uint Gid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacXUCred
    {
        public uint Version;
        public uint Uid;
        public short NGroups;
        public short Pad;
        public uint Gid0;
        // Remaining 15 groups (NGROUPS=16 on macOS)
        public uint Gid1, Gid2, Gid3, Gid4, Gid5, Gid6, Gid7, Gid8, Gid9, Gid10, Gid11, Gid12, Gid13, Gid14, Gid15;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int LinuxGetSockOpt(int sockfd, int level, int optname, ref LinuxUCred optval, ref int optlen);

    [DllImport("libSystem.B.dylib", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int MacGetSockOptCred(int sockfd, int level, int optname, ref MacXUCred optval, ref int optlen);

    [DllImport("libSystem.B.dylib", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int MacGetSockOptPid(int sockfd, int level, int optname, ref int optval, ref int optlen);

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint LinuxGetUid();

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint LinuxGetEuid();

    [DllImport("libSystem.B.dylib", EntryPoint = "getuid")]
    private static extern uint MacGetUid();

    [DllImport("libSystem.B.dylib", EntryPoint = "geteuid")]
    private static extern uint MacGetEuid();

    [DllImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static extern int LinuxSetSid();

    [DllImport("libSystem.B.dylib", EntryPoint = "setsid", SetLastError = true)]
    private static extern int MacSetSid();

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int LinuxStatx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, int flags, uint mask, byte[] statxbuf);
}
