using System.Globalization;
using System.Net;
using System.Xml.Linq;

namespace Vestigium.Helpers.Network;

internal sealed record MacAdapterDhcpData(
    DhcpInfo Dhcp,
    IReadOnlyList<string> DnsServers,
    string? DnsSuffix);

internal static class MacSystemConfiguration
{
    private const string LeaseDir = "/var/db/dhcpclient/leases";

    public static MacAdapterDhcpData? TryReadAdapterDhcp(string interfaceName)
    {
        if (!OperatingSystem.IsMacOS())
            return null;

        try
        {
            if (!Directory.Exists(LeaseDir))
                return null;

            foreach (var file in Directory.EnumerateFiles(LeaseDir, $"{interfaceName}-*"))
            {
                try
                {
                    var text = File.ReadAllText(file);
                    var parsed = ParseDhcpLeasePlist(text);
                    if (parsed is not null)
                        return parsed;
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    /// <summary>
    /// Parses a macOS /var/db/dhcpclient/leases XML plist (R-68).
    /// Testable with recorded fixtures on every platform (U-47).
    /// </summary>
    internal static MacAdapterDhcpData? ParseDhcpLeasePlist(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;

        try
        {
            var doc = XDocument.Parse(xml);
            var dict = doc.Root?.Element("dict");
            if (dict is null)
                return null;

            var entries = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
            var elements = dict.Elements().ToList();
            for (var i = 0; i + 1 < elements.Count; i += 2)
            {
                if (elements[i].Name.LocalName == "key")
                    entries[elements[i].Value] = elements[i + 1];
            }

            string? server = null;
            DateTimeOffset? obtained = null;
            DateTimeOffset? expires = null;
            var dns = new List<string>();
            string? suffix = null;

            if (entries.TryGetValue("LeaseStartDate", out var startEl)
                && DateTimeOffset.TryParse(startEl.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
            {
                obtained = dt.ToUniversalTime();
            }

            if (entries.TryGetValue("LeaseLength", out var lenEl)
                && long.TryParse(lenEl.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var secs)
                && obtained.HasValue)
            {
                expires = obtained.Value.AddSeconds(secs);
            }

            if (entries.TryGetValue("RouterIPAddress", out var routerEl) && !string.IsNullOrWhiteSpace(routerEl.Value))
                server = routerEl.Value.Trim();

            if (entries.TryGetValue("ServerIdentifier", out var sidEl) && !string.IsNullOrWhiteSpace(sidEl.Value))
                server = sidEl.Value.Trim();

            if (entries.TryGetValue("DomainNameServers", out var dnsEl))
            {
                if (dnsEl.Name.LocalName == "array")
                {
                    foreach (var s in dnsEl.Elements("string"))
                    {
                        if (IPAddress.TryParse(s.Value.Trim(), out var ip))
                            dns.Add(ip.ToString());
                    }
                }
                else if (IPAddress.TryParse(dnsEl.Value.Trim(), out var ip))
                {
                    dns.Add(ip.ToString());
                }
            }

            if (entries.TryGetValue("DomainName", out var domEl) && !string.IsNullOrWhiteSpace(domEl.Value))
                suffix = domEl.Value.Trim();

            var enabled = entries.ContainsKey("IPAddress") || obtained.HasValue || server is not null;
            return new MacAdapterDhcpData(new DhcpInfo(enabled, server, obtained, expires), dns, suffix);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
