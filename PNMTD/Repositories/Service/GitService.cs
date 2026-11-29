using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using PNMTD.Models.Db;

namespace PNMTD.Repositories.Service;

/// <summary>
/// The git service <c>pnmtd-git</c> (docs/git-repositories-plan.md §4): plain HTTP on Repositories__Port (8081), on the git network only,
/// with the API of GitServiceContracts.cs. Every call but <c>/healthz</c> carries <c>Authorization: Bearer &lt;PNMTD_GIT_KEY&gt;</c>, compared
/// in constant time; without a key it refuses to start. It has no database, no key ring and no <c>.env</c>: only its volume (§4.3), the
/// hosts, and what the app asks. Every input is checked here (<see cref="ServiceInput"/>), whatever the app sends.
/// </summary>
public static class GitService
{
    public const string ServiceName = "pnmtd-git";

    private const long MaxBody = 64 * 1024;

    /// <summary>
    /// The service, built and not started: <paramref name="urls"/> defaults to every address on Repositories__Port; the tests pass
    /// <c>http://127.0.0.1:0</c> and <paramref name="extras"/> (file remotes, fixtures), and may add endpoints with <paramref name="map"/>.
    /// </summary>
    public static WebApplication Build(RepositoryOptions options, GitServiceExtras? extras = null, string? urls = null,
        Action<WebApplication>? map = null, LogLevel logLevel = LogLevel.Information)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceKey))
        {
            throw new InvalidOperationException("Repositories__ServiceKey (PNMTD_GIT_KEY) is not set: the git service doesn't start without its key.");
        }
        extras ??= new GitServiceExtras();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(urls ?? $"http://0.0.0.0:{options.Port}");
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = MaxBody);
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(logLevel)
            .AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddFilter("Microsoft.Hosting", LogLevel.Information);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(extras);
        builder.Services.AddSingleton<GitRunner>();
        builder.Services.AddSingleton(new GitSecrets(Path.Combine(options.DataPath, "secrets")));
        builder.Services.AddSingleton<GitCopies>();
        builder.Services.AddSingleton<GitCredentialStore>();
        var app = builder.Build();
        Directory.CreateDirectory(options.DataPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(Path.Combine(options.DataPath, "repos"));
        Directory.CreateDirectory(Path.Combine(options.DataPath, "secrets"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(options.ServiceKey));
        app.Use(async (context, next) =>
        {
            try
            {
                if (context.Request.Path != "/healthz")
                {
                    var header = context.Request.Headers.Authorization.ToString();
                    var given = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : "";
                    if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), expected))
                    {
                        throw new GitServiceProblemException(StatusCodes.Status401Unauthorized, "unauthorized", "The git service's key is missing or wrong.");
                    }
                }
                await next(context);
            }
            catch (GitServiceProblemException problem) when (!context.Response.HasStarted)
            {
                await ProblemAsync(context, problem.Status, problem.Code, problem.Message);
            }
            catch (Exception ex) when (ex is JsonException or BadHttpRequestException && !context.Response.HasStarted)
            {
                await ProblemAsync(context, StatusCodes.Status400BadRequest, GitFailures.Invalid, "The request's body isn't the expected JSON.");
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The app gave up.
            }
            catch (Exception ex) when (!context.Response.HasStarted)
            {
                app.Logger.LogError(ex, "{Method} {Path} failed", context.Request.Method, context.Request.Path);
                await ProblemAsync(context, StatusCodes.Status500InternalServerError, GitFailures.Failed, "The git service failed: see its log.");
            }
        });
        Map(app);
        map?.Invoke(app);
        app.MapFallback(context => ProblemAsync(context, StatusCodes.Status404NotFound, "no_such_call", "The git service has no such call."));
        return app;
    }

    /// <summary>The address a started service listens on (the tests' port 0 made real).</summary>
    public static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

    private static void Map(WebApplication app)
    {
        var json = GitServiceClient.Json;
        var copies = app.Services.GetRequiredService<GitCopies>();
        var store = app.Services.GetRequiredService<GitCredentialStore>();
        var health = new Lazy<Task<GitHealth>>(() => VersionsAsync(app.Services.GetRequiredService<GitRunner>()));

        app.MapGet("/healthz", async () => Results.Json(await health.Value, json));

        app.MapPost("/v1/repos/{id}", async (string id, HttpContext context) =>
            Results.Json(await store.CreateAsync(ServiceInput.Id(id), await BodyAsync<GitRepoCreate>(context), context.RequestAborted), json));
        app.MapGet("/v1/repos/{id}/credentials", (string id) => Results.Json(store.Credentials(ServiceInput.Id(id)), json));
        app.MapPut("/v1/repos/{id}/credentials", async (string id, HttpContext context) =>
            Results.Json(await store.ReplaceAsync(ServiceInput.Id(id), await BodyAsync<GitCredentialsReplace>(context), context.RequestAborted), json));
        app.MapPut("/v1/repos/{id}/settings", async (string id, HttpContext context) =>
            Results.Json(await store.SettingsAsync(ServiceInput.Id(id), await BodyAsync<GitSettings>(context), context.RequestAborted), json));
        app.MapPost("/v1/repos/{id}/host-key", async (string id, HttpContext context) =>
            Results.Json(await store.TrustAsync(ServiceInput.Id(id), await BodyAsync<GitHostKeyTrust>(context), context.RequestAborted), json));
        app.MapPost("/v1/repos/{id}/check", async (string id, HttpContext context) =>
        {
            var guid = Known(store, id);
            return Results.Json(await copies.CheckAsync(guid, context.RequestAborted), json);
        });
        app.MapPost("/v1/repos/{id}/fetch", async (string id, HttpContext context) =>
        {
            var guid = Known(store, id);
            var request = await BodyAsync<GitFetchRequest>(context);
            return Results.Json(await copies.FetchAsync(guid, ServiceInput.Branch(request.Branch), context.RequestAborted), json);
        });
        app.MapGet("/v1/repos/{id}/tree", async (string id, string? commit, string? path, HttpContext context) =>
            Results.Json(await copies.TreeAsync(Known(store, id), ServiceInput.Commit(commit), ServiceInput.Path(path, allowRoot: true), context.RequestAborted), json));
        app.MapPost("/v1/repos/{id}/stat", async (string id, HttpContext context) =>
        {
            var guid = Known(store, id);
            var request = await BodyAsync<GitStatRequest>(context);
            if (request.Paths is null || request.Paths.Count > 1000)
            {
                throw GitServiceProblemException.Invalid("At most 1000 paths.");
            }
            var paths = request.Paths.Select(p => ServiceInput.Path(p, allowRoot: false)).ToList();
            return Results.Json(await copies.StatAsync(guid, ServiceInput.Commit(request.Commit), paths, context.RequestAborted), json);
        });
        app.MapGet("/v1/repos/{id}/blob", async (string id, string? commit, string? path, long? max, HttpContext context) =>
        {
            var guid = Known(store, id);
            var (copy, blob, size) = await copies.BlobInfoAsync(guid, ServiceInput.Commit(commit), ServiceInput.Path(path, allowRoot: false), context.RequestAborted);
            if (max is { } limit && size > limit)
            {
                throw new GitServiceProblemException(StatusCodes.Status413PayloadTooLarge, GitFailures.BlobTooLarge, $"The file has {size} bytes, more than {limit}.");
            }
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = size;
            context.Response.Headers["X-Git-Blob"] = blob;
            await copies.WriteBlobAsync(copy, blob, context.Response.Body, context.RequestAborted);
            return Results.Empty;
        });
        app.MapGet("/v1/repos/{id}/log", async (string id, string? commit, string? path, int? limit, HttpContext context) =>
            Results.Json(await copies.LogAsync(Known(store, id), ServiceInput.Commit(commit),
                path is null ? null : ServiceInput.Path(path, allowRoot: false), limit ?? 20, context.RequestAborted), json));
        app.MapGet("/v1/storage", () => Results.Json(copies.Storage(), json));
        app.MapDelete("/v1/repos/{id}", async (string id, HttpContext context) =>
        {
            await copies.DeleteAsync(ServiceInput.Id(id), context.RequestAborted);
            return Results.NoContent();
        });
    }

    private static Guid Known(GitCredentialStore store, string id)
    {
        var guid = ServiceInput.Id(id);
        store.EnsureKnown(guid);
        return guid;
    }

    private static async Task<T> BodyAsync<T>(HttpContext context)
    {
        if (context.Request.ContentLength is 0 || !(context.Request.ContentType ?? "").Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            throw GitServiceProblemException.Invalid("A JSON body is needed.");
        }
        return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, GitServiceClient.Json, context.RequestAborted)
            ?? throw GitServiceProblemException.Invalid("A JSON body is needed.");
    }

    private static Task ProblemAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new GitProblem(code, message), GitServiceClient.Json);
    }

    private static async Task<GitHealth> VersionsAsync(GitRunner runner)
    {
        var git = await runner.RunAsync(new GitCall("git", ["--version"], TimeSpan.FromSeconds(10)), CancellationToken.None);
        var ssh = await runner.RunAsync(new GitCall("ssh", ["-V"], TimeSpan.FromSeconds(10)), CancellationToken.None);
        return new GitHealth(git.Text.Trim() is { Length: > 0 } g ? g : "git missing",
            (ssh.Error.Trim() + ssh.Text.Trim()) is { Length: > 0 } s ? s : "ssh missing");
    }
}

/// <summary>
/// The repositories' credentials and settings (docs/git-repositories-plan.md §5.2–§5.4): creating a repository's secrets, its SSH key pair
/// (ssh-keygen in the volume), the basic auth password, the certificate switch, and trusting the host key the last check was offered.
/// Answers carry public keys, fingerprints and the user name only.
/// </summary>
public sealed class GitCredentialStore(GitSecrets secrets, GitCopies copies, GitRunner runner, RepositoryOptions options, GitServiceExtras extras)
{
    public void EnsureKnown(Guid id)
    {
        if (!secrets.Exists(id))
        {
            throw new GitServiceProblemException(StatusCodes.Status404NotFound, GitFailures.UnknownRepository, "The git service doesn't know this repository.");
        }
    }

    public GitCredentials Credentials(Guid id)
    {
        EnsureKnown(id);
        var settings = secrets.Settings(id);
        var publicKey = settings.Access == RepositoryAccess.SshKey && secrets.HasPrivateKey(id) ? secrets.PublicKey(id) : null;
        var host = secrets.Pinned(id).OrderBy(l => SshKeyText.Preference(l.Type)).FirstOrDefault();
        return new GitCredentials(settings.Access, secrets.Url(id), publicKey, publicKey is null ? null : SshKeyText.Fingerprint(publicKey),
            publicKey is null ? null : settings.KeyCreatedAt, settings.Username, secrets.Basic(id) is not null,
            settings.Access == RepositoryAccess.SshKey ? host?.Fingerprint : null, settings.SkipTlsVerify);
    }

    public async Task<GitCredentials> CreateAsync(Guid id, GitRepoCreate request, CancellationToken ct)
    {
        var remote = ServiceInput.Remote(request.Url, allowFile: extras.AllowFileRemotes);
        ServiceInput.CheckAllowed(remote, options.AllowedHostSet());
        var access = request.Access;
        if (!Enum.IsDefined(access))
        {
            throw GitServiceProblemException.Invalid("The access is SshKey, HttpsPublic or HttpsBasic.");
        }
        var fits = remote.Scheme switch
        {
            RemoteScheme.Ssh => access == RepositoryAccess.SshKey,
            RemoteScheme.Https => access is RepositoryAccess.HttpsPublic or RepositoryAccess.HttpsBasic,
            _ => access == RepositoryAccess.HttpsPublic,
        };
        if (!fits)
        {
            throw GitServiceProblemException.Invalid(remote.Scheme == RemoteScheme.Ssh
                ? "An SSH URL needs the access SshKey." : "An HTTPS URL is public or has a user name and password.");
        }
        BasicCredentials? basic = null;
        if (access == RepositoryAccess.HttpsBasic)
        {
            basic = Basic(request.Username, request.Password);
        }
        using var held = await copies.LockAsync(id, ct);
        var skip = remote.Scheme == RemoteScheme.Https && request.SkipTlsVerify;
        secrets.Create(id, remote.Url, new RepoSettings(access, skip, basic?.Username, null));
        try
        {
            if (basic is not null)
            {
                secrets.WriteBasic(id, basic);
            }
            if (access == RepositoryAccess.SshKey)
            {
                await MakeKeyAsync(id, request.KeyComment, ct);
                var builtIn = BuiltInHostKeys.For(remote.HostSpec);
                if (builtIn.Count > 0)
                {
                    secrets.Pin(id, remote.HostSpec, builtIn.Select(l => l.Key));
                }
            }
        }
        catch
        {
            secrets.Delete(id);
            throw;
        }
        return Credentials(id);
    }

    public async Task<GitCredentials> ReplaceAsync(Guid id, GitCredentialsReplace request, CancellationToken ct)
    {
        EnsureKnown(id);
        using var held = await copies.LockAsync(id, ct);
        var settings = secrets.Settings(id);
        switch (settings.Access)
        {
            case RepositoryAccess.SshKey:
                await MakeKeyAsync(id, request.KeyComment, ct);
                break;
            case RepositoryAccess.HttpsBasic:
                var basic = Basic(request.Username, request.Password);
                secrets.WriteBasic(id, basic);
                secrets.WriteSettings(id, secrets.Settings(id) with { Username = basic.Username });
                break;
            default:
                throw new GitServiceProblemException(StatusCodes.Status409Conflict, GitFailures.Invalid, "A public repository has no credentials.");
        }
        return Credentials(id);
    }

    public async Task<GitCredentials> SettingsAsync(Guid id, GitSettings request, CancellationToken ct)
    {
        EnsureKnown(id);
        using var held = await copies.LockAsync(id, ct);
        var settings = secrets.Settings(id);
        if (settings.Access == RepositoryAccess.SshKey && request.SkipTlsVerify)
        {
            throw GitServiceProblemException.Invalid("Certificate verification is for HTTPS repositories.");
        }
        secrets.WriteSettings(id, settings with { SkipTlsVerify = request.SkipTlsVerify });
        return Credentials(id);
    }

    /// <summary>Pins the key the last check or fetch was offered (§5.4), and only that one.</summary>
    public async Task<GitCredentials> TrustAsync(Guid id, GitHostKeyTrust request, CancellationToken ct)
    {
        EnsureKnown(id);
        using var held = await copies.LockAsync(id, ct);
        var key = SshKeyText.Normalize(request.Key) ?? throw GitServiceProblemException.Invalid("Not an SSH public key.");
        if (secrets.Offered(id) is not { } offered || offered.Key != key)
        {
            throw new GitServiceProblemException(StatusCodes.Status409Conflict, GitFailures.HostKeyNotOffered,
                "That isn't the host key the server offered at the last test: test again.");
        }
        secrets.Pin(id, offered.HostSpec, [offered.Key]);
        secrets.ClearOffered(id);
        return Credentials(id);
    }

    private static BasicCredentials Basic(string? username, string? password)
    {
        var user = (username ?? "").Trim();
        if (user.Length is 0 or > 200 || user.Contains(':') || user.Any(char.IsControl))
        {
            throw GitServiceProblemException.Invalid("A user name of at most 200 characters, without a colon.");
        }
        if (string.IsNullOrEmpty(password) || password.Length > 1000 || password.Any(c => c is '\r' or '\n' or '\0'))
        {
            throw GitServiceProblemException.Invalid("A password (or token) of at most 1000 characters.");
        }
        return new BasicCredentials(user, password);
    }

    /// <summary>A new Ed25519 pair made next to the old one, then moved over it (§5.2): <c>ssh-keygen -t ed25519 -N "" -C comment</c>.</summary>
    private async Task MakeKeyAsync(Guid id, string? comment, CancellationToken ct)
    {
        var made = Path.Combine(secrets.Dir(id), $"id_ed25519.{Guid.NewGuid():N}");
        try
        {
            var result = await runner.RunAsync(new GitCall("ssh-keygen",
                ["-q", "-t", "ed25519", "-N", "", "-C", ServiceInput.KeyComment(comment), "-f", made], TimeSpan.FromSeconds(30)), ct);
            if (!result.Ok || !File.Exists(made) || !File.Exists(made + ".pub"))
            {
                throw new InvalidOperationException($"ssh-keygen failed: {GitErrors.Shorten(result.Error)}");
            }
            secrets.PromoteKey(id, made);
            secrets.WriteSettings(id, secrets.Settings(id) with { KeyCreatedAt = DateTime.UtcNow });
        }
        finally
        {
            File.Delete(made);
            File.Delete(made + ".pub");
        }
    }
}
