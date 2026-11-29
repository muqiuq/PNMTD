using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using PNMTD.Api;

namespace PNMTD.Repositories;

/// <summary>
/// The app's only way to the git service (docs/git-repositories-plan.md §4.4): a named HttpClient with the key, the calls of
/// <see cref="GitServiceContracts"/>. A git service that doesn't answer is <see cref="GitServiceUnavailableException"/>, an answer other
/// than 2xx a <see cref="GitServiceException"/> with its <see cref="GitProblem"/>. Nothing here trusts what comes back more than a
/// repository: callers limit sizes and sanitise as for any content (§15.5).
/// </summary>
public sealed class GitServiceClient(IHttpClientFactory http, IOptionsMonitor<RepositoryOptions> options)
{
    public const string HttpClientName = "pnmtd-git";

    /// <summary>The API's JSON: web defaults, enums as strings.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>A fetch may take as long as a clone (Repositories__CloneTimeoutSeconds) plus a margin; every other call a minute at most.</summary>
    private TimeSpan FetchTimeout => TimeSpan.FromSeconds(Math.Max(options.CurrentValue.CloneTimeoutSeconds, options.CurrentValue.FetchTimeoutSeconds) + 60);

    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(90);

    /// <summary><c>GET /healthz</c>: the versions, or null while it doesn't answer (5 seconds).</summary>
    public async Task<GitHealth?> HealthAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var client = Client(authenticated: false);
            using var response = await client.GetAsync("healthz", timeout.Token);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<GitHealth>(Json, timeout.Token) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public Task<GitCredentials> CreateAsync(Guid id, GitRepoCreate create, CancellationToken ct) =>
        SendAsync<GitCredentials>(HttpMethod.Post, $"v1/repos/{id}", create, CallTimeout, ct);

    public Task<GitCredentials> CredentialsAsync(Guid id, CancellationToken ct) =>
        SendAsync<GitCredentials>(HttpMethod.Get, $"v1/repos/{id}/credentials", null, CallTimeout, ct);

    public Task<GitCredentials> ReplaceCredentialsAsync(Guid id, GitCredentialsReplace replace, CancellationToken ct) =>
        SendAsync<GitCredentials>(HttpMethod.Put, $"v1/repos/{id}/credentials", replace, CallTimeout, ct);

    public Task<GitCredentials> SettingsAsync(Guid id, GitSettings settings, CancellationToken ct) =>
        SendAsync<GitCredentials>(HttpMethod.Put, $"v1/repos/{id}/settings", settings, CallTimeout, ct);

    public Task<GitCredentials> TrustHostKeyAsync(Guid id, GitHostKeyTrust trust, CancellationToken ct) =>
        SendAsync<GitCredentials>(HttpMethod.Post, $"v1/repos/{id}/host-key", trust, CallTimeout, ct);

    public Task<GitCheckResult> CheckAsync(Guid id, CancellationToken ct) =>
        SendAsync<GitCheckResult>(HttpMethod.Post, $"v1/repos/{id}/check", null, CallTimeout, ct);

    public Task<GitFetchResult> FetchAsync(Guid id, GitFetchRequest fetch, CancellationToken ct) =>
        SendAsync<GitFetchResult>(HttpMethod.Post, $"v1/repos/{id}/fetch", fetch, FetchTimeout, ct);

    public Task<GitTree> TreeAsync(Guid id, string commit, string path, CancellationToken ct) =>
        SendAsync<GitTree>(HttpMethod.Get, $"v1/repos/{id}/tree?commit={Uri.EscapeDataString(commit)}&path={Uri.EscapeDataString(path)}", null, CallTimeout, ct);

    public Task<GitStatResult> StatAsync(Guid id, GitStatRequest stat, CancellationToken ct) =>
        SendAsync<GitStatResult>(HttpMethod.Post, $"v1/repos/{id}/stat", stat, CallTimeout, ct);

    public Task<IReadOnlyList<GitCommit>> LogAsync(Guid id, string commit, string? path, int limit, CancellationToken ct) =>
        SendAsync<IReadOnlyList<GitCommit>>(HttpMethod.Get,
            $"v1/repos/{id}/log?commit={Uri.EscapeDataString(commit)}&limit={limit}" + (path is null ? "" : $"&path={Uri.EscapeDataString(path)}"),
            null, CallTimeout, ct);

    public Task<GitStorage> StorageAsync(CancellationToken ct) =>
        SendAsync<GitStorage>(HttpMethod.Get, "v1/storage", null, TimeSpan.FromSeconds(30), ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        using var response = await RawAsync(HttpMethod.Delete, $"v1/repos/{id}", null, CallTimeout, ct);
        await EnsureAsync(response, ct);
    }

    /// <summary>
    /// <c>GET /v1/repos/{id}/blob</c>, read into memory up to <paramref name="max"/> bytes: 413 <c>blob_too_large</c> above it (a
    /// <see cref="GitServiceException"/>). For pages and small files; <see cref="OpenBlobAsync"/> streams downloads.
    /// </summary>
    public async Task<byte[]> BlobAsync(Guid id, string commit, string path, long max, CancellationToken ct)
    {
        using var response = await RawAsync(HttpMethod.Get, BlobPath(id, commit, path, max), null, CallTimeout, ct);
        await EnsureAsync(response, ct);
        if (response.Content.Headers.ContentLength is { } length && length > max)
        {
            throw new GitServiceException(413, GitFailures.BlobTooLarge, $"Larger than {max} bytes.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max)
            {
                throw new GitServiceException(413, GitFailures.BlobTooLarge, $"Larger than {max} bytes.");
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>A blob as a stream, for downloads: the caller disposes the answer. Its <c>Content-Length</c> is the blob's size.</summary>
    public async Task<HttpResponseMessage> OpenBlobAsync(Guid id, string commit, string path, long max, CancellationToken ct)
    {
        var response = await RawAsync(HttpMethod.Get, BlobPath(id, commit, path, max), null, TimeSpan.FromMinutes(10), ct,
            HttpCompletionOption.ResponseHeadersRead);
        try
        {
            await EnsureAsync(response, ct);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static string BlobPath(Guid id, string commit, string path, long max) =>
        $"v1/repos/{id}/blob?commit={Uri.EscapeDataString(commit)}&path={Uri.EscapeDataString(path)}&max={max}";

    private HttpClient Client(bool authenticated = true)
    {
        var o = options.CurrentValue;
        var client = http.CreateClient(HttpClientName);
        client.BaseAddress = new Uri(o.ServiceUrl.TrimEnd('/') + "/");
        // The calls set their own timeouts; the client's own would cut a long clone.
        client.Timeout = Timeout.InfiniteTimeSpan;
        if (authenticated)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", o.ServiceKey ?? "");
        }
        return client;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, TimeSpan timeout, CancellationToken ct)
    {
        using var response = await RawAsync(method, path, body, timeout, ct);
        await EnsureAsync(response, ct);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                ?? throw new GitServiceUnavailableException("The git service answered with nothing.");
        }
        catch (JsonException ex)
        {
            throw new GitServiceUnavailableException($"The git service's answer wasn't readable: {ex.Message}");
        }
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string path, object? body, TimeSpan timeout, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        var client = Client();
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType(), options: Json);
            }
            return await client.SendAsync(request, completion, timer.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new GitServiceUnavailableException($"The git service doesn't answer: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GitServiceUnavailableException($"The git service didn't answer within {timeout.TotalSeconds:N0} seconds.");
        }
        finally
        {
            client.Dispose();
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        GitProblem? problem = null;
        try
        {
            problem = await response.Content.ReadFromJsonAsync<GitProblem>(Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Not the git service's body: a proxy, or a crash.
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new GitServiceUnavailableException("The git service refuses PNMT's key: PNMTD_GIT_KEY differs between the app and pnmtd-git.");
        }
        if (problem?.Code is null)
        {
            throw new GitServiceUnavailableException($"The git service answered {(int)response.StatusCode}.");
        }
        throw new GitServiceException((int)response.StatusCode, problem.Code, problem.Message);
    }
}

/// <summary>The git service answered with a <see cref="GitProblem"/>: <see cref="Code"/> one of <see cref="GitFailures"/>.</summary>
public sealed class GitServiceException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;

    public string Code { get; } = code;
}

/// <summary>
/// The git service doesn't answer, refuses the key, or answered something unreadable: 503 <c>git_service_unavailable</c> where it
/// reaches the API (<see cref="ToApi"/>).
/// </summary>
public sealed class GitServiceUnavailableException(string message) : Exception(message)
{
    public const string Code = "git_service_unavailable";

    public ApiException ToApi() => new(StatusCodes.Status503ServiceUnavailable, Code, $"The git service isn't available: {Message}");
}
