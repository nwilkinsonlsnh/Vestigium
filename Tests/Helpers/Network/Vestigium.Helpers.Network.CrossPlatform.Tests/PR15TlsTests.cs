using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15TlsTests
{
    private static X509Certificate2 CreateSelfSigned(string sanDns, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={sanDns}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(sanDns);
        san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        var cert = req.CreateSelfSigned(notBefore, notAfter);
        // Round-trip through PFX so Windows SChannel can use the private key cleanly.
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    private static async Task<TlsProbeResult> ProbeLocalCertAsync(X509Certificate2 cert, string sni)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsServerAsync(cert, clientCertificateRequired: false, checkCertificateRevocation: false);
            await Task.Delay(50);
        });

        var res = await NetworkHelper.ProbeTls("127.0.0.1", port, new TlsProbeOptions
        {
            ServerName = sni,
            Timeout = TimeSpan.FromSeconds(5)
        }).RunAsync();

        await serverTask;
        return res;
    }

    [Fact]
    public async Task PR15_U38_ProbeTls_reports_chain_SAN_cipher_name_match_and_expiry()
    {
        var now = DateTimeOffset.UtcNow;

        using var matching = CreateSelfSigned("valid.example.test", now.AddDays(-1), now.AddDays(30));
        var r1 = await ProbeLocalCertAsync(matching, "valid.example.test");
        Assert.Equal(TlsProbeStatus.Handshook, r1.Status);
        Assert.True(r1.NameMatches);
        Assert.True(r1.IsTimeValid);
        Assert.NotNull(r1.NotBefore);
        Assert.NotNull(r1.CipherSuite);
        Assert.NotNull(r1.Sha256Thumbprint);
        Assert.Equal("127.0.0.1", r1.ResolvedAddress);
        Assert.Equal("valid.example.test", r1.ServerName);
        Assert.Contains("valid.example.test", r1.SubjectAlternativeNames);
        Assert.NotEmpty(r1.Chain);

        var rMismatch = await ProbeLocalCertAsync(matching, "other.example.test");
        Assert.Equal(TlsProbeStatus.Handshook, rMismatch.Status);
        Assert.False(rMismatch.NameMatches);

        using var expired = CreateSelfSigned("expired.example.test", now.AddDays(-30), now.AddDays(-1));
        var rExpired = await ProbeLocalCertAsync(expired, "expired.example.test");
        Assert.Equal(TlsProbeStatus.Handshook, rExpired.Status);
        Assert.False(rExpired.IsTimeValid);
        Assert.False(rExpired.ChainValid);
    }

    [Fact]
    public async Task PR15_U39_ProbeTls_defaults_revocation_off_and_reports_Unresolved()
    {
        Assert.False(new TlsProbeOptions().CheckRevocation);

        var res = await NetworkHelper.ProbeTls("invalid..host name.invalid", 443, new TlsProbeOptions
        {
            Timeout = TimeSpan.FromSeconds(2)
        }).RunAsync();
        Assert.Equal(TlsProbeStatus.Unresolved, res.Status);
    }
}
