namespace Vestigium.Helpers.Network;

/// <summary>
/// TCP counters that can be missing. A <c>null</c> value means the operating system did not provide that counter.
/// A value of 0 is a real zero.
/// </summary>
public sealed record TcpStatisticsCounters
{
    /// <summary>Connections accepted.</summary>
    public long? ConnectionsAccepted { get; init; }

    /// <summary>Connections started by this computer.</summary>
    public long? ConnectionsInitiated { get; init; }

    /// <summary>Connections made, accepted and started together.</summary>
    public long? CumulativeConnections { get; init; }

    /// <summary>Connections open now.</summary>
    public long? CurrentConnections { get; init; }

    /// <summary>Connection attempts that failed.</summary>
    public long? FailedConnectionAttempts { get; init; }

    /// <summary>Connections that were reset.</summary>
    public long? ResetConnections { get; init; }

    /// <summary>Segments received.</summary>
    public long? SegmentsReceived { get; init; }

    /// <summary>Segments sent.</summary>
    public long? SegmentsSent { get; init; }

    /// <summary>Segments received with errors.</summary>
    public long? ErrorsReceived { get; init; }
}

/// <summary>
/// UDP counters that can be missing. A <c>null</c> value means the operating system did not provide that counter.
/// A value of 0 is a real zero.
/// </summary>
public sealed record UdpStatisticsCounters
{
    /// <summary>Datagrams received.</summary>
    public long? DatagramsReceived { get; init; }

    /// <summary>Datagrams sent.</summary>
    public long? DatagramsSent { get; init; }

    /// <summary>Incoming datagrams discarded.</summary>
    public long? IncomingDatagramsDiscarded { get; init; }

    /// <summary>Incoming datagrams with errors.</summary>
    public long? IncomingDatagramsWithErrors { get; init; }
}
