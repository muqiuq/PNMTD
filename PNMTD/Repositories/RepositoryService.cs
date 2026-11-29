using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Repositories;

/// <summary>The problem codes of Git repositories' API (docs/git-repositories-plan.md §13).</summary>
public static class RepositoryErrors
{
    public const string DuplicateName = "duplicate_name";
    public const string TooMany = "too_many_repositories";
    public const string HostNotAllowed = "host_not_allowed";
    public const string NotTested = "not_tested";
    public const string NotFetched = "not_fetched";
    public const string NoCredentials = "no_credentials";
    public const string NotSsh = "not_ssh";
    public const string HostKeyNotOffered = "host_key_not_offered";
    public const string Fetching = "fetching";
    public const string Unreadable = "repository_unreadable";
}

/// <summary>
/// Admin → Git repositories (docs/git-repositories-plan.md §5, §13): the list with the storage, adding with the git service's credentials,
/// the test, trusting a host key, changes, credentials, removing (which unlinks the pages first), Fetch now, the fetch log and the linked
/// pages. The git service holds the URL a repository's credentials are bound to, the credentials and the host key; this table holds what
/// people see.
/// </summary>
public sealed class RepositoryService(PnmtdDbContext db, GitServiceClient git, IOptionsMonitor<RepositoryOptions> options, RepositoryFetchTask task,
    RepositoryStatus status, SystemSensors sensors, KbSources sources, IHttpContextAccessor accessor)
{
    public async Task<RepositoryList> ListAsync(CancellationToken ct)
    {
        var o = options.CurrentValue;
        var rows = await db.Repositories.AsNoTracking().OrderBy(r => r.NormalizedName).ToListAsync(ct);
        var linked = await LinkedCountsAsync(ct);
        var available = true;
        GitStorage? storage = null;
        try
        {
            storage = await git.StorageAsync(ct);
            status.Read(storage, Clock.UtcNow);
        }
        catch (GitServiceUnavailableException)
        {
            status.Failed(Clock.UtcNow);
            available = false;
        }
        var minFree = o.MinFreeMb * 1024 * 1024;
        var used = storage?.Copies.Sum(c => c.SizeBytes) ?? rows.Sum(r => r.SizeBytes ?? 0);
        var sizes = storage?.Copies.ToDictionary(c => c.Id, c => c.SizeBytes) ?? [];
        var items = rows.Select(r => Item(r, linked.GetValueOrDefault(r.Id), sizes.TryGetValue(r.Id, out var s) ? s : r.SizeBytes)).ToList();
        return new RepositoryList(available, new RepositoryStorage(used, storage?.FreeBytes, storage?.TotalBytes, minFree, storage?.FreeBytes < minFree),
            items, o.MaxRepositories, RepositoryOptions.FetchMinuteChoices, RepositoryOptions.DefaultFetchMinutes);
    }

    public async Task<RepositoryDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var repository = await db.Repositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Repository");
        return Detail(repository, await LinkedCountAsync(id, ct));
    }

    public async Task<RepositoryDetail> CreateAsync(RepositoryCreateRequest request, CancellationToken ct)
    {
        var o = options.CurrentValue;
        var (url, urlError) = RepositoryUrls.Parse(request.Url);
        var v = new ApiValidator();
        if (urlError is not null)
        {
            v.Add("url", urlError);
        }
        var name = (request.Name ?? "").Trim();
        v.Check(name.Length is >= 1 and <= 80, "name", "1–80 characters.");
        v.Check(Enum.IsDefined(request.Access), "access", "SshKey, HttpsPublic or HttpsBasic.");
        if (url is not null && Enum.IsDefined(request.Access) && !RepositoryUrls.Fits(url, request.Access))
        {
            v.Add("access", request.Access == RepositoryAccess.SshKey ? "An SSH key needs an ssh:// or git@host:path address." : "HTTPS needs an https:// address.");
        }
        var username = request.Username?.Trim();
        if (request.Access == RepositoryAccess.HttpsBasic)
        {
            v.Check(username is { Length: >= 1 and <= 200 }, "username", "The user name, 1–200 characters.");
            v.Check(request.Password is { Length: >= 1 and <= 1000 }, "password", "The password or token, 1–1000 characters.");
        }
        v.Check(!request.SkipTlsVerify || request.Access != RepositoryAccess.SshKey, "skipTlsVerify", "Only HTTPS has certificates to verify.");
        v.ThrowIfInvalid();
        var allowed = o.AllowedHostSet();
        if (allowed.Count > 0 && !allowed.Contains(url!.Host))
        {
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, RepositoryErrors.HostNotAllowed,
                $"{url.Host} isn't in Repositories__AllowedHosts ({string.Join(", ", allowed.Order(StringComparer.Ordinal))}).");
        }
        var normalized = name.ToLowerInvariant();
        if (await db.Repositories.AnyAsync(r => r.NormalizedName == normalized, ct))
        {
            throw ApiException.Conflict(RepositoryErrors.DuplicateName, $"A repository named “{name}” exists.");
        }
        if (await db.Repositories.CountAsync(ct) >= o.MaxRepositories)
        {
            throw ApiException.Conflict(RepositoryErrors.TooMany, $"At most {o.MaxRepositories} repositories (Repositories__MaxRepositories).");
        }

        var id = Guid.NewGuid();
        var credentials = await CallAsync(() => git.CreateAsync(id, new GitRepoCreate(url!.Url, request.Access,
            request.Access == RepositoryAccess.HttpsBasic ? username : null, request.Access == RepositoryAccess.HttpsBasic ? request.Password : null,
            request.SkipTlsVerify, RepositoryUrls.KeyComment(name)), ct));
        var actor = KbActor.Of(accessor);
        var now = Clock.UtcNow;
        var repository = new RepositoryEntity
        {
            Id = id, Name = name, NormalizedName = normalized, Url = url!.Url, Host = url.Host, Access = request.Access,
            Username = request.Access == RepositoryAccess.HttpsBasic ? username : null, SkipTlsVerify = request.SkipTlsVerify,
            PublicKey = credentials.PublicKey, KeyFingerprint = credentials.KeyFingerprint, KeyCreatedAt = credentials.KeyCreatedAt,
            HostKeyFingerprint = credentials.HostKeyFingerprint, FetchMinutes = RepositoryOptions.DefaultFetchMinutes, AutoFetch = true,
            State = RepositoryState.NotTested, CreatedAt = now, CreatedBy = actor.Id, CreatedByName = actor.Name, UpdatedAt = now,
        };
        db.Repositories.Add(repository);
        AuditLog.Target(Target(repository));
        AuditLog.Summary(Cut($"{name}: {url.Url}, {AccessText(request.Access)}" +
            (credentials.KeyFingerprint is { } key ? $", key {key}" : "") + (request.SkipTlsVerify ? ", certificate verification off" : ""), 1000));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // The git service keeps nothing of a repository the app doesn't have.
            await TryDeleteAsync(id);
            throw;
        }
        // The sensor comes with the first repository (§5.9).
        await sensors.IdAsync(SystemSensorKeys.Repositories, ct);
        return Detail(repository, 0);
    }

    public async Task<RepositoryTestResult> TestAsync(Guid id, CancellationToken ct)
    {
        var repository = await FindAsync(id, ct);
        var check = await CallAsync(() => git.CheckAsync(id, ct));
        if (check.Ok)
        {
            if (repository.Branch is null && check.DefaultBranch is { } branch)
            {
                repository.Branch = branch;
            }
            if (repository.State == RepositoryState.NotTested && repository.Branch is not null)
            {
                repository.State = RepositoryState.Ready;
            }
            repository.UpdatedAt = Clock.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        var key = check.HostKey is { } k ? new RepositoryHostKey(k.Host, k.Key, k.Fingerprint, k.PinnedFingerprint) : null;
        return new RepositoryTestResult(check.Ok, check.Failure, check.Message ?? (check.Ok && check.DefaultBranch is null ? "The repository is empty: push a branch, then test again." : null),
            check.DefaultBranch, check.Branches.Select(b => new RepositoryBranch(b.Name, b.Commit)).ToList(), key, check.RedirectedTo,
            Detail(repository, await LinkedCountAsync(id, ct)));
    }

    public async Task<RepositoryDetail> TrustHostKeyAsync(Guid id, RepositoryHostKeyRequest request, CancellationToken ct)
    {
        var repository = await FindAsync(id, ct);
        if (repository.Access != RepositoryAccess.SshKey)
        {
            throw ApiException.Conflict(RepositoryErrors.NotSsh, "Only SSH has host keys; HTTPS checks certificates.");
        }
        var key = request.Key?.Trim() ?? "";
        if (key.Length is 0 or > 16000)
        {
            throw ApiException.Invalid("key", "The host key the test was offered.");
        }
        GitCredentials credentials;
        try
        {
            credentials = await CallAsync(() => git.TrustHostKeyAsync(id, new GitHostKeyTrust(key), ct));
        }
        catch (GitServiceException ex) when (ex.Status is 400 or 409)
        {
            throw ApiException.Conflict(RepositoryErrors.HostKeyNotOffered, "That isn't the key the host offered at the last test: test again.");
        }
        var before = repository.HostKeyFingerprint;
        repository.HostKeyFingerprint = credentials.HostKeyFingerprint;
        repository.UpdatedAt = Clock.UtcNow;
        AuditLog.Target(Target(repository));
        AuditLog.Summary(Cut($"{repository.Name}: host key {credentials.HostKeyFingerprint} of {repository.Host} trusted" +
            (before is not null && before != credentials.HostKeyFingerprint ? $", instead of {before}" : ""), 1000));
        await db.SaveChangesAsync(ct);
        return Detail(repository, await LinkedCountAsync(id, ct));
    }

    public async Task<RepositoryDetail> UpdateAsync(Guid id, RepositoryUpdateRequest request, CancellationToken ct)
    {
        var repository = await FindAsync(id, ct);
        var v = new ApiValidator();
        var name = (request.Name ?? "").Trim();
        v.Check(name.Length is >= 1 and <= 80, "name", "1–80 characters.");
        v.Check(RepositoryOptions.FetchMinuteChoices.Contains(request.FetchMinutes), "fetchMinutes",
            $"One of {string.Join(", ", RepositoryOptions.FetchMinuteChoices)} minutes.");
        var branch = request.Branch?.Trim();
        if (branch is not null)
        {
            v.Check(BranchOk(branch), "branch", "A branch name: no spaces, no .., not starting with - or /, at most 255 characters.");
        }
        v.Check(!request.SkipTlsVerify || repository.Access != RepositoryAccess.SshKey, "skipTlsVerify", "Only HTTPS has certificates to verify.");
        v.ThrowIfInvalid();
        var normalized = name.ToLowerInvariant();
        if (normalized != repository.NormalizedName && await db.Repositories.AnyAsync(r => r.NormalizedName == normalized && r.Id != id, ct))
        {
            throw ApiException.Conflict(RepositoryErrors.DuplicateName, $"A repository named “{name}” exists.");
        }
        if (request.SkipTlsVerify != repository.SkipTlsVerify)
        {
            await CallAsync(() => git.SettingsAsync(id, new GitSettings(request.SkipTlsVerify), ct));
            AuditLog.Change("certificate verification", repository.SkipTlsVerify ? "off" : "on", request.SkipTlsVerify ? "off" : "on");
        }
        var branchChanged = branch is not null && branch != repository.Branch;
        repository.Name = name;
        repository.NormalizedName = normalized;
        repository.FetchMinutes = request.FetchMinutes;
        repository.AutoFetch = request.AutoFetch;
        repository.SkipTlsVerify = request.SkipTlsVerify;
        if (branchChanged)
        {
            repository.Branch = branch;
        }
        repository.UpdatedAt = Clock.UtcNow;
        AuditLog.Target(Target(repository));
        await db.SaveChangesAsync(ct);
        // A new branch is fetched at once (§5.5); before the first test there is nothing to fetch.
        if (branchChanged && repository.State != RepositoryState.NotTested)
        {
            task.Request(id, RepositoryFetchTrigger.Changed, KbActor.Of(accessor).Name);
        }
        return Detail(repository, await LinkedCountAsync(id, ct));
    }

    public async Task<RepositoryDetail> ReplaceCredentialsAsync(Guid id, RepositoryCredentialsRequest request, CancellationToken ct)
    {
        var repository = await FindAsync(id, ct);
        AuditLog.Target(Target(repository));
        switch (repository.Access)
        {
            case RepositoryAccess.SshKey:
            {
                var before = repository.KeyFingerprint;
                var credentials = await CallAsync(() => git.ReplaceCredentialsAsync(id, new GitCredentialsReplace(null, null, RepositoryUrls.KeyComment(repository.Name)), ct));
                repository.PublicKey = credentials.PublicKey;
                repository.KeyFingerprint = credentials.KeyFingerprint;
                repository.KeyCreatedAt = credentials.KeyCreatedAt;
                AuditLog.Summary(Cut($"{repository.Name}: a new SSH key {credentials.KeyFingerprint}, replacing {before ?? "none"}", 1000));
                break;
            }
            case RepositoryAccess.HttpsBasic:
            {
                var username = request.Username?.Trim();
                var v = new ApiValidator();
                v.Check(username is { Length: >= 1 and <= 200 }, "username", "The user name, 1–200 characters.");
                v.Check(request.Password is { Length: >= 1 and <= 1000 }, "password", "The password or token, 1–1000 characters.");
                v.ThrowIfInvalid();
                await CallAsync(() => git.ReplaceCredentialsAsync(id, new GitCredentialsReplace(username, request.Password, null), ct));
                AuditLog.Summary(Cut($"{repository.Name}: a new password for {username}" + (username != repository.Username ? $" (was {repository.Username})" : ""), 1000));
                repository.Username = username;
                break;
            }
            default:
                throw ApiException.Conflict(RepositoryErrors.NoCredentials, "A public repository has no credentials.");
        }
        repository.UpdatedAt = Clock.UtcNow;
        await db.SaveChangesAsync(ct);
        return Detail(repository, await LinkedCountAsync(id, ct));
    }

    /// <summary>Unlinks its pages (each keeps its title and text, with a revision), then the git service deletes the copy and the secrets.</summary>
    public async Task RemoveAsync(Guid id, CancellationToken ct)
    {
        var repository = await FindAsync(id, ct);
        if (task.IsFetching(id))
        {
            throw ApiException.Conflict(RepositoryErrors.Fetching, $"{repository.Name} is being fetched; remove it once the fetch is done.");
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var unlinked = await sources.UnlinkAllAsync(repository, ct);
        AuditLog.Target(Target(repository));
        AuditLog.Summary(Cut($"{repository.Name}: {repository.Url}" + (unlinked > 0 ? $", {unlinked} page{(unlinked == 1 ? "" : "s")} unlinked" : ""), 1000));
        db.Repositories.Remove(repository);
        await db.SaveChangesAsync(ct);
        try
        {
            await git.DeleteAsync(id, ct);
        }
        catch (GitServiceException ex) when (ex.Code == GitFailures.UnknownRepository)
        {
            // Nothing of it in the git service (a lost volume): nothing to delete there.
        }
        catch (GitServiceUnavailableException ex)
        {
            throw ex.ToApi();
        }
        await tx.CommitAsync(ct);
    }

    public async Task<RepositoryListItem> FetchNowAsync(Guid id, CancellationToken ct)
    {
        var repository = await db.Repositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Repository");
        if (repository.State == RepositoryState.NotTested || repository.Branch is null)
        {
            throw ApiException.Conflict(RepositoryErrors.NotTested, $"Test {repository.Name} first: its access and branch aren't known yet.");
        }
        task.Request(id, RepositoryFetchTrigger.Manual, KbActor.Of(accessor).Name);
        return Item(repository, await LinkedCountAsync(id, ct), repository.SizeBytes);
    }

    public async Task<IReadOnlyList<RepositoryFetchItem>> FetchesAsync(Guid id, CancellationToken ct)
    {
        await ExistsAsync(id, ct);
        var since = Clock.UtcNow.AddDays(-Math.Max(1, options.CurrentValue.FetchLogDays));
        return await db.RepositoryFetches.AsNoTracking().Where(f => f.RepositoryId == id && f.StartedAt >= since)
            .OrderByDescending(f => f.StartedAt).Take(500)
            .Select(f => new RepositoryFetchItem(f.Id, f.StartedAt, f.FinishedAt, f.Trigger, f.ByName, f.FromCommit, f.ToCommit, f.PagesChanged,
                f.PagesMissing, f.PagesRefused, f.Error))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RepositoryLinkedPage>> LinkedPagesAsync(Guid id, CancellationToken ct)
    {
        await ExistsAsync(id, ct);
        return await db.KbPages.AsNoTracking().Where(p => p.SourceRepositoryId == id).OrderBy(p => p.SourcePath)
            .Select(p => new RepositoryLinkedPage(p.Id, p.Number, p.Title, p.SourcePath!, p.SourceState ?? KbSourceState.Ok, p.SourceMessage,
                p.SourceCommit, p.ArchivedAt != null, p.Status))
            .ToListAsync(ct);
    }

    // --- helpers -------------------------------------------------------------------------------------------------------

    /// <summary>The branch names git accepts and nothing a command line could take for an option (the git service checks again).</summary>
    public static bool BranchOk(string branch) =>
        branch.Length is >= 1 and <= 255 && !branch.StartsWith('-') && !branch.StartsWith('/') && !branch.EndsWith('/') && !branch.EndsWith(".lock")
        && !branch.Contains("..") && !branch.Contains("@{") && !branch.Contains("//") && branch != "@"
        && branch.All(c => c > ' ' && c != 127 && c is not ('~' or '^' or ':' or '?' or '*' or '[' or '\\'));

    private async Task<RepositoryEntity> FindAsync(Guid id, CancellationToken ct) =>
        await db.Repositories.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Repository");

    private async Task ExistsAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Repositories.AnyAsync(r => r.Id == id, ct))
        {
            throw ApiException.NotFound("Repository");
        }
    }

    private async Task<Dictionary<Guid, int>> LinkedCountsAsync(CancellationToken ct) =>
        await db.KbPages.AsNoTracking().Where(p => p.SourceRepositoryId != null).GroupBy(p => p.SourceRepositoryId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    private Task<int> LinkedCountAsync(Guid id, CancellationToken ct) => db.KbPages.CountAsync(p => p.SourceRepositoryId == id, ct);

    /// <summary>A call to the git service; one that doesn't answer is 503 <c>git_service_unavailable</c>, and is noted for the sensor.</summary>
    private async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            var result = await call();
            status.Answered();
            return result;
        }
        catch (GitServiceUnavailableException ex)
        {
            status.Failed(Clock.UtcNow);
            throw ex.ToApi();
        }
        catch (GitServiceException ex) when (ex.Code == GitFailures.UnknownRepository)
        {
            throw ApiException.Conflict(RepositoryErrors.Unreadable,
                "The git service has nothing of this repository (its volume was lost?): remove it and add it again.");
        }
        catch (GitServiceException ex) when (ex.Status == 400)
        {
            throw ApiException.BadRequest(ex.Message);
        }
    }

    private async Task TryDeleteAsync(Guid id)
    {
        try
        {
            await git.DeleteAsync(id, CancellationToken.None);
        }
        catch (Exception ex) when (ex is GitServiceException or GitServiceUnavailableException)
        {
            // Left in the git service's volume; nothing refers to it.
        }
    }

    private RepositoryListItem Item(RepositoryEntity r, int linked, long? size) =>
        new(r.Id, r.Name, r.Url, r.Host, r.Access, r.SkipTlsVerify, r.Branch, r.FetchMinutes, r.AutoFetch, r.State, task.IsFetching(r.Id), r.HeadCommit,
            size, r.LastFetchAt, r.LastSuccessAt, r.Failures, r.LastError, linked);

    private RepositoryDetail Detail(RepositoryEntity r, int linked) =>
        new(r.Id, r.Name, r.Url, r.Host, r.Access, r.SkipTlsVerify, r.Branch, r.FetchMinutes, r.AutoFetch, r.State, task.IsFetching(r.Id), r.HeadCommit,
            r.SizeBytes, r.LastFetchAt, r.LastSuccessAt, r.Failures, r.LastError, linked, r.Username, r.Access == RepositoryAccess.HttpsBasic, r.PublicKey,
            r.KeyFingerprint, r.KeyCreatedAt, r.HostKeyFingerprint, r.CreatedAt, r.CreatedByName);

    public static AuditTarget Target(RepositoryEntity r) => AuditTarget.Of(AuditTargets.Repository, r.Id, r.Name);

    private static string AccessText(RepositoryAccess access) => access switch
    {
        RepositoryAccess.SshKey => "SSH key",
        RepositoryAccess.HttpsBasic => "HTTPS with user name and password",
        _ => "public HTTPS",
    };

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
