using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Companion.Host.Tests;

/// <summary>The HTTPS/WSS transport: certificate loading, the guards over TLS, and a session over WSS.</summary>
public sealed class TlsTests
{
    private const string Name = "companion.test";

    [Fact]
    public void Loads_a_PEM_certificate_and_key_and_takes_the_hostname_from_the_certificate()
    {
        using var files = TestCertificateFiles.Create([Name]);

        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);

        Assert.Equal(Name, tls.HostName);
        Assert.True(tls.Certificate.HasPrivateKey);
    }

    [Fact]
    public void Refuses_a_certificate_that_is_not_valid_now()
    {
        var now = DateTimeOffset.UtcNow;
        using var files = TestCertificateFiles.Create([Name], notBefore: now.AddDays(-30), notAfter: now.AddDays(-1));

        var error = Assert.Throws<InvalidOperationException>(() => TlsCertificate.Load(files.CertificatePath, files.KeyPath, now));

        Assert.Contains("not valid now", error.Message);
    }

    [Fact]
    public void Refuses_a_key_that_belongs_to_another_certificate()
    {
        using var mine = TestCertificateFiles.Create([Name]);
        using var other = TestCertificateFiles.Create([Name]);

        Assert.Throws<InvalidOperationException>(() => TlsCertificate.Load(mine.CertificatePath, other.KeyPath, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("*.companion.test")]
    [InlineData("companion.test,second.test")]
    public void Refuses_certificates_that_do_not_name_exactly_one_host(string names)
    {
        using var files = TestCertificateFiles.Create(names.Split(','));

        var error = Assert.Throws<InvalidOperationException>(() => TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow));

        Assert.Contains("exactly one host", error.Message);
    }

    [Fact]
    public async Task Serves_the_page_over_HTTPS_under_the_certificate_name_with_a_wss_CSP()
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        await using var host = await HostHarness.StartAsync(o => o with { Tls = tls });
        var port = host.Server.BaseUri.Port;
        using var http = TrustingClient(tls.Certificate);

        using var response = await http.GetAsync(host.Server.BaseUri, TestContext.Current.CancellationToken);

        Assert.True(host.Server.IsSecure);
        Assert.Equal($"https://{Name}:{port}/", host.Server.BaseUri.AbsoluteUri);
        Assert.Contains($"connect-src 'self' wss://{Name}:{port};", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Theory]
    [InlineData("rebind.attacker.example")]
    [InlineData("10.0.0.20")] // An IP would fail the certificate check, so it is not a valid host over HTTPS.
    public async Task Refuses_other_Host_headers_over_HTTPS(string hostHeader)
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        await using var host = await HostHarness.StartAsync(o => o with { Tls = tls });
        using var http = TrustingClient(tls.Certificate);
        using var request = new HttpRequestMessage(HttpMethod.Get, host.Server.BaseUri);
        request.Headers.Host = $"{hostHeader}:{host.Server.BaseUri.Port}";

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("http")] // The same host with the wrong scheme: not this page's origin.
    [InlineData("https", "evil.example")]
    public async Task Refuses_WebSocket_handshakes_from_other_origins(string scheme, string originHost = Name)
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        await using var host = await HostHarness.StartAsync(o => o with { Tls = tls });
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"{scheme}://{originHost}:{host.Server.BaseUri.Port}");
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate?.GetCertHashString() == tls.Certificate.GetCertHashString();
        socket.Options.CollectHttpResponseDetails = true;

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(host.SocketUri, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
    }

    [Fact]
    public async Task Pairing_input_and_release_on_drop_work_over_WSS()
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        await using var host = await HostHarness.StartAsync(o => o with { Tls = tls });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.MoveAsync(12, -3);
        await phone.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left down"), "the press arrived over WSS");
        phone.Abort();

        await Eventually.TrueAsync(() => host.Input.Events.Contains("left up"), "the dropped WSS session released the button");
        Assert.Equal(["move 12,-3", "left down", "left up"], host.Input.Events);
    }

    [Fact]
    public async Task Does_not_serve_plain_HTTP_on_the_HTTPS_port()
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        await using var host = await HostHarness.StartAsync(o => o with { Tls = tls });
        using var http = new HttpClient();

        await Assert.ThrowsAnyAsync<HttpRequestException>(
            () => http.GetAsync($"http://127.0.0.1:{host.Server.BaseUri.Port}/", TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// An HTTPS client for the certificate's name that connects to loopback (as the phone's DNS answer
    /// leads it to the PC) and trusts exactly the test certificate.
    /// </summary>
    private static HttpClient TrustingClient(X509Certificate2 serverCertificate) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (context, cancellationToken) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        },
        SslOptions =
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate?.GetCertHashString() == serverCertificate.GetCertHashString(),
        },
    });
}

public sealed class HostCommandLineTests
{
    [Fact]
    public void A_certificate_and_key_select_HTTPS_without_the_insecure_flag()
    {
        Assert.True(HostCommandLine.TryParse(["--tls-cert", "chain.pem", "--tls-key", "key.pem"], out var commandLine, out var error), error);

        Assert.True(commandLine.UsesTls);
        Assert.False(commandLine.InsecureDevHttp);
        Assert.Equal("chain.pem", commandLine.TlsCertificate);
        Assert.Equal("key.pem", commandLine.TlsKey);
    }

    [Theory]
    [InlineData("--tls-cert chain.pem")]
    [InlineData("--tls-key key.pem")]
    [InlineData("--tls-cert chain.pem --tls-key key.pem --insecure-dev-http")]
    [InlineData("--tls-cert --tls-key key.pem")]
    public void Refuses_incomplete_or_mixed_transport_options(string args)
    {
        Assert.False(HostCommandLine.TryParse(args.Split(' '), out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void The_development_transport_is_unchanged()
    {
        Assert.True(HostCommandLine.TryParse(["--insecure-dev-http", "--dry-run"], out var commandLine, out _));

        Assert.True(commandLine.InsecureDevHttp);
        Assert.False(commandLine.UsesTls);
    }
}

public sealed class TlsAdviceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Lan = IPAddress.Parse("10.0.0.20");

    [Fact]
    public void Confirms_a_hostname_that_points_at_this_PC()
    {
        var line = Assert.Single(TlsAdvice.Describe("pc.example", Now.AddDays(80), Lan, Now, [Lan]));

        Assert.False(line.IsWarning);
        Assert.Contains("points to this PC", line.Text);
    }

    [Fact]
    public void Warns_when_the_hostname_points_elsewhere_or_cannot_be_looked_up()
    {
        var elsewhere = Assert.Single(TlsAdvice.Describe("pc.example", Now.AddDays(80), Lan, Now, [IPAddress.Parse("10.0.0.77")]));
        var unknown = Assert.Single(TlsAdvice.Describe("pc.example", Now.AddDays(80), Lan, Now, null));

        Assert.True(elsewhere.IsWarning);
        Assert.Contains("not to this PC", elsewhere.Text);
        Assert.True(unknown.IsWarning);
        Assert.Contains("could not look up", unknown.Text);
    }

    [Fact]
    public void Warns_two_weeks_before_the_certificate_expires()
    {
        Assert.Empty(TlsAdvice.Describe("pc.example", Now.AddDays(15), null, Now, null));

        var line = Assert.Single(TlsAdvice.Describe("pc.example", Now.AddDays(13), null, Now, null));

        Assert.True(line.IsWarning);
        Assert.Contains("renew", line.Text);
    }
}

/// <summary>A throwaway self-signed certificate and key as PEM files, like an ACME client writes them.</summary>
internal sealed class TestCertificateFiles : IDisposable
{
    private readonly string _directory;

    private TestCertificateFiles(string directory)
    {
        _directory = directory;
        CertificatePath = Path.Combine(directory, "fullchain.pem");
        KeyPath = Path.Combine(directory, "key.pem");
    }

    public string CertificatePath { get; }

    public string KeyPath { get; }

    public static TestCertificateFiles Create(string[] dnsNames, DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={dnsNames[0]}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var name in dnsNames)
        {
            names.AddDnsName(name);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(notBefore ?? now.AddMinutes(-5), notAfter ?? now.AddDays(1));

        var files = new TestCertificateFiles(Directory.CreateTempSubdirectory("companion-tls-test-").FullName);
        File.WriteAllText(files.CertificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(files.KeyPath, key.ExportPkcs8PrivateKeyPem());
        return files;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
