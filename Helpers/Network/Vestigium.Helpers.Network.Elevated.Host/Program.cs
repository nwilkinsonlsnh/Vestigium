using System.Security.Principal;
using Vestigium.Helpers.Network.Elevated;

return await RunAsync(args).ConfigureAwait(false);

static async Task<int> RunAsync(string[] args)
{
    string? pipeName = null;
    string? socketPath = null;
    int clientPid = 0;
    string? userSid = null;
    string? token = null;
    int idleSeconds = (int)ElevationOptions.DefaultIdleTimeout.TotalSeconds;
    bool isSetcap = false;

    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--pipe" when i + 1 < args.Length:
                pipeName = args[++i];
                break;
            case "--socket" when i + 1 < args.Length:
                socketPath = args[++i];
                break;
            case "--client-pid" when i + 1 < args.Length:
                int.TryParse(args[++i], out clientPid);
                break;
            case "--user-sid" when i + 1 < args.Length:
                userSid = args[++i];
                break;
            case "--token" when i + 1 < args.Length:
                token = args[++i];
                break;
            case "--idle-seconds" when i + 1 < args.Length:
                if (int.TryParse(args[++i], out var secs) && secs > 0)
                    idleSeconds = secs;
                break;
            case "--setcap":
                isSetcap = true;
                break;
        }
    }

    if (clientPid <= 0 || string.IsNullOrWhiteSpace(token))
        return 2;

    IElevationChannel? channel = null;
    try
    {
        if (OperatingSystem.IsWindows())
        {
            if (string.IsNullOrWhiteSpace(pipeName) || string.IsNullOrWhiteSpace(userSid))
                return 2;

            var sid = new SecurityIdentifier(userSid);
            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            channel = await WindowsPipeChannel.AcceptClientAsync(pipeName, sid, clientPid, connectCts.Token).ConfigureAwait(false);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(socketPath))
                return 2;

            var expectedUid = PeerCheck.GetExpectedClientUidFromEnvironment() ?? PeerCheck.GetCurrentUid();
            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            channel = await UnixSocketChannel.ConnectToClientAsync(socketPath, clientPid, expectedUid, connectCts.Token).ConfigureAwait(false);
        }

        var server = new ElevationHostServer(
            channel,
            expectedToken: token,
            expectedClientPid: clientPid,
            idleTimeout: TimeSpan.FromSeconds(idleSeconds),
            capabilitiesOnly: isSetcap,
            detachFromTerminal: !OperatingSystem.IsWindows(),
            monitorClientPid: true);

        await server.RunAsync().ConfigureAwait(false);
        return 0;
    }
    catch
    {
        return 1;
    }
    finally
    {
        if (channel is not null)
            await channel.DisposeAsync().ConfigureAwait(false);
    }
}
