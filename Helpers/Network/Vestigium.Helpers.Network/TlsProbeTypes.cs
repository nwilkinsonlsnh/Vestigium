namespace Vestigium.Helpers.Network;

public enum TlsProbeStatus
{
    Handshook,
    Refused,
    TimedOut,
    Error,
    Unresolved
}

public sealed class TlsProbeOptions
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public TimeSpan Timeout { get; set; } = DefaultTimeout;
    public int InterfaceIndex { get; set; }
    public string? SourceAddress { get; set; }
    public RouteFamily Family { get; set; } = RouteFamily.All;
    public string? ServerName { get; set; }
    public bool CheckRevocation { get; set; }
}

public sealed record TlsChainCertificate(
    int Position,
    string Subject,
    string Issuer,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Thumbprint,
    IReadOnlyList<string> Status);

public sealed record TlsProbeResult(
    string JobId,
    string Host,
    int Port,
    TlsProbeStatus Status,
    string? Subject,
    string? Issuer,
    DateTimeOffset? NotAfter,
    string? Protocol,
    long ElapsedMs,
    string? Detail)
{
    public DateTimeOffset? NotBefore { get; init; }
    public IReadOnlyList<string> SubjectAlternativeNames { get; init; } = [];
    public string? Sha256Thumbprint { get; init; }
    public string? ResolvedAddress { get; init; }
    public string? ServerName { get; init; }
    public string? CipherSuite { get; init; }
    public bool? NameMatches { get; init; }
    public bool? ChainValid { get; init; }
    public IReadOnlyList<string> ChainStatus { get; init; } = [];
    public bool? IsTimeValid { get; init; }
    public IReadOnlyList<TlsChainCertificate> Chain { get; init; } = [];
}
