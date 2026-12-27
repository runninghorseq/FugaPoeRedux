using PoeRedux.Services;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace PoeRedux.Tests;

/// <summary>
/// Answers as the update server and GitHub do for the newest release and its program. It is a proxy: a program that is started
/// with <see cref="Proxy"/> in HTTPS_PROXY asks it instead of them, and nothing else on the PC does.
/// </summary>
internal sealed class FakeReleases : IDisposable
{
    private const string Project = $"{GitHubUpdateChecker.Owner}/{GitHubUpdateChecker.Repository}";

    private static readonly string Server = new Uri(GitHubUpdateChecker.UpdateServer).Host;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    public FakeReleases()
    {
        Certificate = MakeCertificate();
        _listener.Start();
        _ = AcceptAsync();
    }

    /// <summary>A program believes the answers only where this one is trusted.</summary>
    public X509Certificate2 Certificate { get; }

    public string Proxy => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>The newest release, such as "v1.2.5".</summary>
    public string Tag { get; set; } = "v0.0.1";

    /// <summary>Whether the update server has the release. Otherwise only GitHub does.</summary>
    public bool OnServer { get; set; } = true;

    /// <summary>What the release says about its program.</summary>
    public byte[] Program { get; set; } = [];

    /// <summary>What a download gets, when that is something else.</summary>
    public byte[]? Sent { get; set; }

    /// <summary>What was asked for, for the message of a test that fails.</summary>
    public ConcurrentQueue<string> Asked { get; } = new();

    private string DownloadUrl => (OnServer ? GitHubUpdateChecker.ServerDownloads : GitHubUpdateChecker.GitHubDownloads(GitHubUpdateChecker.Owner, GitHubUpdateChecker.Repository))
        + $"{Tag}/PoeRedux-{Tag}-win-x64.exe";

    // The page of the release is a file that is not there, so that no browser opens after a failure.
    private string Release => $$"""
        {"tag_name":"{{Tag}}","html_url":"no-such-page.poeredux","prerelease":false,"body":"## What's new\n\n- **Rehearsal**: A made-up release.",
        "assets":[{"name":"PoeRedux-{{Tag}}-win-x64.exe","size":{{Program.Length}},"digest":"sha256:{{Convert.ToHexStringLower(SHA256.HashData(Program))}}",
        "browser_download_url":"{{DownloadUrl}}"}]}
        """;

    private static X509Certificate2 MakeCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=PoeRedux test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Server);
        names.AddDnsName("api.github.com");
        names.AddDnsName("github.com");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // for a server
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        // Windows does not use a key for TLS that is only in memory.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
                _ = AnswerAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var plain = client.GetStream();
                var target = await ReadHeadAsync(plain); // "CONNECT api.github.com:443 HTTP/1.1"
                await plain.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), _stop.Token);
                await using var secure = new SslStream(plain);
                await secure.AuthenticateAsServerAsync(Certificate, false, SslProtocols.None, false);
                var host = target.Split(' ')[1].Split(':')[0];
                var path = (await ReadHeadAsync(secure)).Split(' ')[1];
                Asked.Enqueue(host + path);
                var latest = OnServer ? Server + "/v1/releases/latest" : $"api.github.com/repos/{Project}/releases/latest";
                var body = host + path == latest ? Encoding.UTF8.GetBytes(Release)
                    : "https://" + host + path == DownloadUrl ? Sent ?? Program : null;
                var head = $"HTTP/1.1 {(body is null ? "404 Not Found" : "200 OK")}\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n";
                await secure.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                if (body is not null)
                    await secure.WriteAsync(body, _stop.Token);
                await secure.ShutdownAsync();
            }
            catch (Exception e) when (e is IOException or AuthenticationException or OperationCanceledException or ObjectDisposedException or IndexOutOfRangeException)
            {
                Asked.Enqueue("error: " + e.Message);
            }
        }
    }

    /// <summary>Reads up to the empty line, and nothing after it.</summary>
    /// <returns>The first line.</returns>
    private async Task<string> ReadHeadAsync(Stream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one, _stop.Token);
            head.Append((char)one[0]);
        }
        return head.ToString().Split("\r\n")[0];
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        Certificate.Dispose();
    }
}
