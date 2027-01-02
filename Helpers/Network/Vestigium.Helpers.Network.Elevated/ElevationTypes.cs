namespace Vestigium.Helpers.Network.Elevated;

public enum ElevationMethod
{
    Auto,
    Uac,
    Sudo,
    Pkexec,
    Setcap
}

public enum ElevationSessionKind
{
    Interactive,
    OneCommand
}

public enum ElevationStartStatus
{
    Started,
    AlreadyElevated,
    Declined,
    NotAvailable,
    Failed
}

public enum ElevationSessionEndedReason
{
    Stopped,
    CommandCompleted,
    IdleTimeout,
    ChannelClosed,
    HelperExited
}

public sealed record ElevationStartResult(
    ElevationStartStatus Status,
    string? Reason = null)
{
    public bool Succeeded => Status is ElevationStartStatus.Started or ElevationStartStatus.AlreadyElevated;

    public static ElevationStartResult Started() => new(ElevationStartStatus.Started);
    public static ElevationStartResult AlreadyElevated() => new(ElevationStartStatus.AlreadyElevated);
    public static ElevationStartResult Declined(string? reason = null) => new(ElevationStartStatus.Declined, reason ?? "Elevation was declined by the user.");
    public static ElevationStartResult NotAvailable(string reason) => new(ElevationStartStatus.NotAvailable, reason);
    public static ElevationStartResult Failed(string reason) => new(ElevationStartStatus.Failed, reason);
}

public sealed class ElevationSessionEndedEventArgs(ElevationSessionEndedReason reason, string? detail = null) : EventArgs
{
    public ElevationSessionEndedReason Reason { get; } = reason;
    public string? Detail { get; } = detail;
}

public sealed class ElevationOptions
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultStartTimeout = TimeSpan.FromSeconds(60);

    public ElevationMethod Method { get; set; } = ElevationMethod.Auto;
    public TimeSpan IdleTimeout { get; set; } = DefaultIdleTimeout;
    public TimeSpan StartTimeout { get; set; } = DefaultStartTimeout;
    public string? HelperBaseDirectory { get; set; }
    public string? SetcapHelperDirectory { get; set; }
    internal IElevationLauncher? Launcher { get; set; }
    internal Func<bool>? IsElevatedOverride { get; set; }
}

public sealed class ElevationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

internal sealed record ElevationLaunchContext(
    string HelperPath,
    ElevationMethod Method,
    int ClientPid,
    string Token,
    TimeSpan IdleTimeout,
    TimeSpan StartTimeout,
    bool IsSetcap);

internal sealed record ElevationLaunchOutcome(
    ElevationStartResult StartResult,
    IElevationChannel? Channel = null,
    int? HelperPid = null,
    Func<TimeSpan, Task>? WaitForExitAsync = null,
    Action? Kill = null);

internal interface IElevationLauncher
{
    Task<ElevationLaunchOutcome> LaunchAsync(ElevationLaunchContext context, CancellationToken cancellationToken);
}
