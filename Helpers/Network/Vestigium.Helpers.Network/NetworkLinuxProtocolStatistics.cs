using System.Globalization;

namespace Vestigium.Helpers.Network;

internal sealed class LinuxProtocolTables
{
    public Dictionary<string, long>? Tcp { get; init; }
    public Dictionary<string, long>? Udp { get; init; }
    public Dictionary<string, long>? Udp6 { get; init; }
}

internal static class NetworkLinuxProtocolStatistics
{
    public static LinuxProtocolTables Read()
    {
        Dictionary<string, long>? tcp = null;
        Dictionary<string, long>? udp = null;
        Dictionary<string, long>? udp6 = null;

        var snmp = TryRead(NetworkTestHooks.ProcPath("/proc/net/snmp"));
        if (snmp is not null)
        {
            var tables = ParseSnmp(snmp);
            tables.TryGetValue("Tcp", out tcp);
            tables.TryGetValue("Udp", out udp);
        }

        var snmp6 = TryRead(NetworkTestHooks.ProcPath("/proc/net/snmp6"));
        if (snmp6 is not null)
            udp6 = ParseSnmp6(snmp6);

        return new LinuxProtocolTables { Tcp = tcp, Udp = udp, Udp6 = udp6 };
    }

    private static string? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static Dictionary<string, Dictionary<string, long>> ParseSnmp(string content)
    {
        var tables = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < lines.Length; i++)
        {
            var header = lines[i].Trim();
            var values = lines[i + 1].Trim();
            var hColon = header.IndexOf(':');
            var vColon = values.IndexOf(':');
            if (hColon <= 0 || vColon <= 0)
                continue;
            var hKey = header[..hColon].Trim();
            var vKey = values[..vColon].Trim();
            if (!string.Equals(hKey, vKey, StringComparison.OrdinalIgnoreCase))
                continue;

            var cols = header[(hColon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var vals = values[(vColon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var dict = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < Math.Min(cols.Length, vals.Length); c++)
            {
                if (long.TryParse(vals[c], NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
                    dict[cols[c]] = num;
            }

            tables[hKey] = dict;
            i++;
        }

        return tables;
    }

    internal static Dictionary<string, long> ParseSnmp6(string content)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
                map[parts[0]] = val;
        }

        return map;
    }

    public static long? Tcp(LinuxProtocolTables tables, string counter)
    {
        var tcp = tables.Tcp;
        if (tcp is null)
            return null;
        return counter switch
        {
            "ConnectionsAccepted" => Get(tcp, "PassiveOpens"),
            "ConnectionsInitiated" => Get(tcp, "ActiveOpens"),
            "CumulativeConnections" => Sum(Get(tcp, "PassiveOpens"), Get(tcp, "ActiveOpens")),
            "CurrentConnections" => Get(tcp, "CurrEstab"),
            "FailedConnectionAttempts" => Get(tcp, "AttemptFails"),
            "ResetConnections" => Get(tcp, "EstabResets"),
            "SegmentsReceived" => Get(tcp, "InSegs"),
            "SegmentsSent" => Get(tcp, "OutSegs"),
            "ErrorsReceived" => Get(tcp, "InErrs"),
            _ => null,
        };
    }

    public static long? Udp(LinuxProtocolTables tables, bool ipv4, string counter)
    {
        if (ipv4)
        {
            var udp = tables.Udp;
            if (udp is null)
                return null;
            return counter switch
            {
                "DatagramsReceived" => Get(udp, "InDatagrams"),
                "DatagramsSent" => Get(udp, "OutDatagrams"),
                "IncomingDatagramsDiscarded" => Get(udp, "RcvbufErrors"),
                "IncomingDatagramsWithErrors" => Get(udp, "InErrors"),
                _ => null,
            };
        }

        var udp6 = tables.Udp6;
        if (udp6 is null)
            return null;
        return counter switch
        {
            "DatagramsReceived" => Get(udp6, "Udp6InDatagrams"),
            "DatagramsSent" => Get(udp6, "Udp6OutDatagrams"),
            "IncomingDatagramsDiscarded" => Get(udp6, "Udp6RcvbufErrors"),
            "IncomingDatagramsWithErrors" => Get(udp6, "Udp6InErrors"),
            _ => null,
        };
    }

    private static long? Get(Dictionary<string, long> table, string key)
        => table.TryGetValue(key, out var value) ? value : null;

    private static long? Sum(long? left, long? right)
    {
        if (left is null || right is null)
            return null;
        try
        {
            return checked(left.Value + right.Value);
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
