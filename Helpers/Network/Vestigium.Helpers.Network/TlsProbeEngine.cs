using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class TlsProbeEngine
{
    public static NetworkJob<TlsProbeResult> Create(string host, int port, TlsProbeOptions? options)
    {
        var name = HelperGuard.NotBlank(host, nameof(host)).Trim();
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be 1–65535.");

        var o = options ?? new TlsProbeOptions();
        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        var jobId = "tls-" + HelperLog.NewId();
        return new NetworkJob<TlsProbeResult>(jobId, "tlsProbe", (token, progress) => RunAsync(jobId, name, port, o, token, progress));
    }

    private static async Task<TlsProbeResult> RunAsync(
        string jobId,
        string host,
        int port,
        TlsProbeOptions options,
        CancellationToken token,
        IProgress<NetworkProgress>? progress)
    {
        NetworkLog.Pending(HelperLog.Subcategories.Icmp, $"tlsProbe job={jobId} host={host} port={port}");
        var sni = string.IsNullOrWhiteSpace(options.ServerName) ? host : options.ServerName.Trim();
        var dest = await ResolveAsync(host, options.Family, token).ConfigureAwait(false);
        if (dest is null)
        {
            return new TlsProbeResult(jobId, host, port, TlsProbeStatus.Unresolved, null, null, null, null, 0, "unresolved")
            {
                ServerName = sni
            };
        }

        var resolvedText = dest.ToString();
        var started = Stopwatch.StartNew();
        try
        {
            using var socket = new Socket(dest.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            EgressBind.Apply(socket, options.InterfaceIndex, options.SourceAddress);
            using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
            timed.CancelAfter(options.Timeout);
            await socket.ConnectAsync(dest, port, timed.Token).ConfigureAwait(false);

            X509Certificate2? leafCert = null;
            var chainItems = new List<TlsChainCertificate>();
            var chainStatuses = new List<string>();
            var policyErrors = SslPolicyErrors.None;
            var chainBuiltOk = false;

            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var ssl = new SslStream(stream, leaveInnerStreamOpen: true, (_, certificate, chain, errors) =>
            {
                policyErrors = errors;
                if (certificate is not null)
                    leafCert = new X509Certificate2(certificate);

                if (chain is not null)
                {
                    var pos = 0;
                    foreach (var elem in chain.ChainElements)
                    {
                        var elemStatuses = elem.ChainElementStatus
                            .Select(s => s.Status.ToString())
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .Distinct(StringComparer.Ordinal)
                            .ToArray();

                        chainItems.Add(new TlsChainCertificate(
                            pos++,
                            elem.Certificate.Subject,
                            elem.Certificate.Issuer,
                            new DateTimeOffset(elem.Certificate.NotBefore.ToUniversalTime()),
                            new DateTimeOffset(elem.Certificate.NotAfter.ToUniversalTime()),
                            elem.Certificate.GetCertHashString(HashAlgorithmName.SHA256),
                            elemStatuses));
                    }

                    foreach (var st in chain.ChainStatus)
                    {
                        if (st.Status != X509ChainStatusFlags.NoError)
                            chainStatuses.Add(st.Status.ToString());
                    }

                    chainBuiltOk = chain.ChainStatus.Length == 0
                        || chain.ChainStatus.All(s => s.Status == X509ChainStatusFlags.NoError);
                }

                // Always allow handshake to complete so invalid certificates can be reported (R-52).
                return true;
            });

            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = sni,
                CertificateRevocationCheckMode = options.CheckRevocation
                    ? X509RevocationMode.Online
                    : X509RevocationMode.NoCheck
            }, timed.Token).ConfigureAwait(false);

            if (leafCert is null && ssl.RemoteCertificate is not null)
                leafCert = new X509Certificate2(ssl.RemoteCertificate);

            try
            {
                var notBefore = leafCert is null ? (DateTimeOffset?)null : new DateTimeOffset(leafCert.NotBefore.ToUniversalTime());
                var notAfter = leafCert is null ? (DateTimeOffset?)null : new DateTimeOffset(leafCert.NotAfter.ToUniversalTime());
                var now = DateTimeOffset.UtcNow;
                bool? isTimeValid = notBefore.HasValue && notAfter.HasValue
                    ? now >= notBefore.Value && now <= notAfter.Value
                    : null;

                var sans = leafCert is null ? (IReadOnlyList<string>)[] : ExtractSans(leafCert);
                var sha256 = leafCert?.GetCertHashString(HashAlgorithmName.SHA256);
                bool? nameMatches = leafCert?.MatchesHostname(sni, allowWildcards: true, allowCommonName: true);
                bool? chainValid = leafCert is null
                    ? null
                    : (policyErrors & SslPolicyErrors.RemoteCertificateChainErrors) == 0 && chainBuiltOk && isTimeValid == true;

                if (chainItems.Count == 0 && leafCert is not null)
                {
                    chainItems.Add(new TlsChainCertificate(
                        0,
                        leafCert.Subject,
                        leafCert.Issuer,
                        notBefore!.Value,
                        notAfter!.Value,
                        sha256!,
                        chainStatuses.Distinct(StringComparer.Ordinal).ToArray()));
                }

                var cipher = ssl.NegotiatedCipherSuite.ToString();
                var distinctStatus = chainStatuses.Distinct(StringComparer.Ordinal).ToArray();

                var result = new TlsProbeResult(
                    jobId,
                    host,
                    port,
                    TlsProbeStatus.Handshook,
                    leafCert?.Subject,
                    leafCert?.Issuer,
                    notAfter,
                    ssl.SslProtocol.ToString(),
                    started.ElapsedMilliseconds,
                    "handshook")
                {
                    NotBefore = notBefore,
                    SubjectAlternativeNames = sans,
                    Sha256Thumbprint = sha256,
                    ResolvedAddress = resolvedText,
                    ServerName = sni,
                    CipherSuite = cipher,
                    NameMatches = nameMatches,
                    ChainValid = chainValid,
                    ChainStatus = distinctStatus,
                    IsTimeValid = isTimeValid,
                    Chain = chainItems
                };

                progress?.Report(new NetworkProgress { JobId = jobId, Phase = "Tls", LastStatus = result.Protocol, LastRoundtripMs = result.ElapsedMs });
                NetworkLog.Success(HelperLog.Subcategories.Icmp, $"Handshook tlsProbe job={jobId} host={host} port={port} protocol={result.Protocol} cipher={cipher}");
                return result;
            }
            finally
            {
                leafCert?.Dispose();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new TlsProbeResult(jobId, host, port, TlsProbeStatus.TimedOut, null, null, null, null, started.ElapsedMilliseconds, "timeout")
            {
                ResolvedAddress = resolvedText,
                ServerName = sni
            };
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.ConnectionReset)
        {
            return new TlsProbeResult(jobId, host, port, TlsProbeStatus.Refused, null, null, null, null, started.ElapsedMilliseconds, ex.SocketErrorCode.ToString())
            {
                ResolvedAddress = resolvedText,
                ServerName = sni
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new TlsProbeResult(jobId, host, port, TlsProbeStatus.Error, null, null, null, null, started.ElapsedMilliseconds, ex.GetType().Name)
            {
                ResolvedAddress = resolvedText,
                ServerName = sni
            };
        }
    }

    internal static IReadOnlyList<string> ExtractSans(X509Certificate2 cert)
    {
        var list = new List<string>();
        foreach (var ext in cert.Extensions)
        {
            if (ext is X509SubjectAlternativeNameExtension san)
            {
                foreach (var dns in san.EnumerateDnsNames())
                    list.Add(dns);
                foreach (var ip in san.EnumerateIPAddresses())
                    list.Add(ip.ToString());
            }
        }
        return list;
    }

    private static async Task<IPAddress?> ResolveAsync(string host, RouteFamily family, CancellationToken token)
    {
        if (IPAddress.TryParse(host, out var parsed))
        {
            if (family == RouteFamily.Pv4 && parsed.AddressFamily != AddressFamily.InterNetwork)
                return null;
            if (family == RouteFamily.Pv6 && parsed.AddressFamily != AddressFamily.InterNetworkV6)
                return null;
            return parsed;
        }
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
            return TraceResolve.Pick(addrs, family);
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
