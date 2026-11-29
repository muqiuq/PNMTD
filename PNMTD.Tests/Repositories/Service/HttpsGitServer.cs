using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PNMTD.Repositories.Service;

namespace PNMTD.Tests.Repositories.Service;

/// <summary>
/// A git host over HTTPS for the tests (git's "dumb" HTTP: the bare repositories' files as they are), on 127.0.0.1 with a self-signed
/// certificate. Paths can require basic auth, redirect elsewhere or answer slowly; every request is recorded with whether it carried an
/// Authorization header.
/// </summary>
public sealed class HttpsGitServer : IAsyncDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pnmtd-https-git-{Guid.NewGuid():N}");
    private readonly ConcurrentDictionary<string, (string User, string Password)> basic = new();
    private readonly ConcurrentDictionary<string, string> redirects = new();
    private readonly ConcurrentDictionary<string, TimeSpan> delays = new();
    private WebApplication app = null!;

    public ConcurrentQueue<(string Path, bool Authorization, string? Header)> Requests { get; } = new();

    public string BaseUrl { get; private set; } = "";

    public static async Task<HttpsGitServer> StartAsync()
    {
        var server = new HttpsGitServer();
        Directory.CreateDirectory(server.root);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var certificate = SelfSigned();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        server.app = builder.Build();
        server.app.Run(server.HandleAsync);
        await server.app.StartAsync();
        var address = server.app.Urls.First();
        server.BaseUrl = address.Replace("[::1]", "127.0.0.1", StringComparison.Ordinal).TrimEnd('/');
        return server;
    }

    /// <summary>Publishes a local repository as <c>/{name}.git</c>; again after new commits.</summary>
    public string Publish(string name, LocalRemote remote)
    {
        var bare = Path.Combine(root, $"{name}.git");
        if (Directory.Exists(bare))
        {
            Directory.Delete(bare, recursive: true);
        }
        Git(null, "clone", "--bare", "--quiet", remote.Path, bare);
        Git(bare, "update-server-info");
        return $"{BaseUrl}/{name}.git";
    }

    public void RequireBasic(string name, string user, string password) => basic[$"/{name}.git"] = (user, password);

    /// <summary><c>/{from}.git/…</c> answers 301 to <c>/{to}.git/…</c>.</summary>
    public void Redirect(string from, string to) => redirects[$"/{from}.git"] = $"/{to}.git";

    public void Delay(string name, TimeSpan delay) => delays[$"/{name}.git"] = delay;

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        var header = context.Request.Headers.Authorization.ToString();
        Requests.Enqueue((path, header.Length > 0, header.Length > 0 ? header : null));
        var prefix = "/" + path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (delays.TryGetValue(prefix, out var delay))
        {
            await Task.Delay(delay, context.RequestAborted);
        }
        if (redirects.TryGetValue(prefix, out var to))
        {
            context.Response.StatusCode = StatusCodes.Status301MovedPermanently;
            context.Response.Headers.Location = $"{BaseUrl}{to}{path[prefix.Length..]}{context.Request.QueryString}";
            return;
        }
        if (basic.TryGetValue(prefix, out var credentials))
        {
            var expected = "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{credentials.User}:{credentials.Password}"));
            if (header != expected)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Basic realm=\"git\"";
                return;
            }
        }
        var file = Path.GetFullPath(Path.Combine(root, path.TrimStart('/')));
        if (!file.StartsWith(root, StringComparison.Ordinal) || !File.Exists(file))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        // Dumb HTTP: info/refs as plain text, whatever service the client asks for.
        context.Response.ContentType = path.EndsWith("/info/refs", StringComparison.Ordinal) ? "text/plain" : "application/octet-stream";
        await context.Response.SendFileAsync(file, context.RequestAborted);
    }

    private static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    private static void Git(string? workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        if (workingDirectory is not null)
        {
            start.WorkingDirectory = workingDirectory;
        }
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {arguments[0]} failed: {error}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
