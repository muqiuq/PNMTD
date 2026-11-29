using System.Text.Json.Serialization;
using PNMTD.Models.Db;

namespace PNMTD.Repositories;

// The git service's API (docs/git-repositories-plan.md §4.4): what the app (GitServiceClient) and pnmtd-git (Service/GitService) send each
// other, as JSON with web defaults and enums as strings. Plain HTTP on the git network, every call but /healthz with
// Authorization: Bearer <PNMTD_GIT_KEY>.
//
// Status codes: a git operation that fails (check, fetch) answers 200 with Ok false and a GitFailures code, so the app tells a refused key
// from a git service that is down. Bad input is 400, an id the git service doesn't know 404 unknown_repository, a path that isn't there
// 404 not_found, a blob over max 413, too many git processes 503 busy; each with a GitProblem body.

/// <summary>The failure codes of check, fetch and the reads (§4.4, §5.1).</summary>
public static class GitFailures
{
    public const string HostNotAllowed = "host_not_allowed";
    public const string HostKeyUnknown = "host_key_unknown";
    public const string HostKeyChanged = "host_key_changed";
    public const string CertificateInvalid = "certificate_invalid";
    public const string AuthRefused = "auth_refused";
    public const string NotFound = "not_found";
    public const string Redirected = "redirected";
    public const string Network = "network";
    public const string Timeout = "timeout";
    public const string TooLarge = "repository_too_large";
    public const string NoSuchBranch = "no_such_branch";
    public const string KeyMissing = "key_missing";
    public const string PasswordMissing = "password_missing";
    public const string NotCloned = "not_cloned";
    public const string Failed = "git_failed";

    // Answers with a status code other than 200.
    public const string Invalid = "invalid";
    public const string UnknownRepository = "unknown_repository";
    public const string Exists = "exists";
    public const string Busy = "busy";
    public const string BlobTooLarge = "blob_too_large";

    /// <summary>409 of <c>POST /v1/repos/{id}/host-key</c>: the key isn't the one the last check or fetch was offered.</summary>
    public const string HostKeyNotOffered = "host_key_not_offered";
}

/// <summary>An answer that isn't 200 (and the 200's of check and fetch when they fail carry the same code in their own record).</summary>
public sealed record GitProblem(string Code, string Message);

/// <summary><c>GET /healthz</c>: 200 with the versions of git and ssh.</summary>
public sealed record GitHealth(string Git, string Ssh);

/// <summary>
/// <c>POST /v1/repos/{id}</c> (§4.4): the URL, the access and its credentials, once. The git service writes <c>remote</c> and
/// <c>settings</c>, makes the SSH key pair (comment <see cref="KeyComment"/>, e.g. <c>pnmt:network-docs</c>) or keeps the password, and
/// pins the built-in host key for github.com, gitlab.com and bitbucket.org. 409 <c>exists</c> if the id has secrets already.
/// </summary>
public sealed record GitRepoCreate(string Url, RepositoryAccess Access, string? Username, string? Password, bool SkipTlsVerify, string? KeyComment);

/// <summary>What the git service keeps about a repository's credentials: never the password or the private key.</summary>
public sealed record GitCredentials(
    RepositoryAccess Access,
    string Url,
    string? PublicKey,
    string? KeyFingerprint,
    DateTime? KeyCreatedAt,
    string? Username,
    bool PasswordSet,
    string? HostKeyFingerprint,
    bool SkipTlsVerify);

/// <summary><c>PUT /v1/repos/{id}/credentials</c>: SSH a new key pair (the old one deleted); basic auth a new user name and password.</summary>
public sealed record GitCredentialsReplace(string? Username, string? Password, string? KeyComment);

/// <summary><c>PUT /v1/repos/{id}/settings</c>: HTTPS only.</summary>
public sealed record GitSettings(bool SkipTlsVerify);

/// <summary><c>POST /v1/repos/{id}/host-key</c>: pins the key (a known_hosts line's key part, <c>ssh-ed25519 AAAA…</c>) the last check was offered.</summary>
public sealed record GitHostKeyTrust(string Key);

/// <summary>A host key a host offered: the key part of its known_hosts line, its SHA256 fingerprint, and the one pinned before (a change).</summary>
public sealed record GitHostKey(string Host, string Key, string Fingerprint, string? PinnedFingerprint);

public sealed record GitBranch(string Name, string Commit);

/// <summary>
/// <c>POST /v1/repos/{id}/check</c>: <c>ls-remote --symref</c>. Ok with the default branch and at most 500 branches, or a
/// <see cref="GitFailures"/> code with a message for people, the offered <see cref="HostKey"/> for host_key_unknown and host_key_changed,
/// and <see cref="RedirectedTo"/> for redirected.
/// </summary>
public sealed record GitCheckResult(
    bool Ok,
    string? Failure,
    string? Message,
    string? DefaultBranch,
    IReadOnlyList<GitBranch> Branches,
    GitHostKey? HostKey,
    string? RedirectedTo);

/// <summary><c>POST /v1/repos/{id}/fetch</c>: the branch to bring the copy to.</summary>
public sealed record GitFetchRequest(string Branch);

/// <summary>
/// A fetch: <see cref="Changed"/> false when <c>ls-remote</c> said the head is the copy's. <see cref="Before"/> and <see cref="After"/> the
/// copy's head of the branch; <see cref="SizeBytes"/> the copy's size after. On failure the copy is as it was.
/// </summary>
public sealed record GitFetchResult(
    bool Ok,
    bool Changed,
    string? Before,
    string? After,
    long SizeBytes,
    string? Failure,
    string? Message,
    GitHostKey? HostKey);

[JsonConverter(typeof(JsonStringEnumConverter<GitEntryKind>))]
public enum GitEntryKind { File, Folder, Symlink, Submodule }

/// <summary>A folder's entry: <see cref="Size"/> for files and symlinks, <see cref="Blob"/> the object (a submodule's commit).</summary>
public sealed record GitTreeEntry(string Name, string Path, GitEntryKind Kind, string Mode, long? Size, string Blob);

/// <summary><c>GET /v1/repos/{id}/tree?commit=&amp;path=</c>: a folder at a commit; 404 not_found if it isn't a folder there.</summary>
public sealed record GitTree(string Commit, string Path, IReadOnlyList<GitTreeEntry> Entries);

/// <summary><c>POST /v1/repos/{id}/stat</c>: each path's blob at a commit.</summary>
public sealed record GitStatRequest(string Commit, IReadOnlyList<string> Paths);

/// <summary>A path's blob and size; <see cref="Blob"/> null when the path isn't a file at that commit (missing, a folder, a submodule).</summary>
public sealed record GitStatItem(string Path, string? Blob, long? Size, GitEntryKind? Kind);

public sealed record GitStatResult(IReadOnlyList<GitStatItem> Items);

/// <summary>A commit: <c>GET /v1/repos/{id}/log?commit=&amp;path=&amp;limit=</c> answers a list of them, newest first.</summary>
public sealed record GitCommit(string Sha, string Subject, string AuthorName, DateTime Date);

/// <summary><c>GET /v1/storage</c>: the volume's free and total space (null where the system doesn't say) and each copy's size.</summary>
public sealed record GitStorage(long? FreeBytes, long? TotalBytes, IReadOnlyList<GitCopySize> Copies);

public sealed record GitCopySize(Guid Id, long SizeBytes);
