using System.Text.Json.Serialization;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Git repositories (docs/git-repositories-plan.md §13): Admin → Git repositories, the browser, and linking knowledge base pages to
// Markdown files. Every endpoint answers 404 repositories_disabled while the git service isn't configured (Repositories__ServiceKey), but
// unlinking a page, which works in any case.

/// <summary>
/// The git service's volume (§5.8): what the copies use, the volume's free and total space (null while the git service doesn't answer,
/// or the system doesn't say), the alarm's threshold, and whether it is below it.
/// </summary>
public sealed record RepositoryStorage(long UsedBytes, long? FreeBytes, long? TotalBytes, long MinFreeBytes, bool Low);

/// <summary>
/// <c>GET /repositories</c>: the list (§5.8). <see cref="ServiceAvailable"/> false while the git service doesn't answer; the list still
/// shows what the app knows. <see cref="FetchMinuteChoices"/> are the intervals one can pick, <see cref="DefaultFetchMinutes"/> a new
/// repository's.
/// </summary>
public sealed record RepositoryList(
    bool ServiceAvailable,
    RepositoryStorage Storage,
    IReadOnlyList<RepositoryListItem> Items,
    int MaxRepositories,
    IReadOnlyList<int> FetchMinuteChoices,
    int DefaultFetchMinutes);

/// <summary>
/// A repository in the list. <see cref="Fetching"/>: a fetch runs right now (the first one: cloning). <see cref="LinkedPages"/> counts
/// its linked pages, archived ones too.
/// </summary>
public sealed record RepositoryListItem(
    Guid Id,
    string Name,
    string Url,
    string Host,
    RepositoryAccess Access,
    bool SkipTlsVerify,
    string? Branch,
    int FetchMinutes,
    bool AutoFetch,
    RepositoryState State,
    bool Fetching,
    string? HeadCommit,
    long? SizeBytes,
    DateTime? LastFetchAt,
    DateTime? LastSuccessAt,
    int Failures,
    string? LastError,
    int LinkedPages);

/// <summary>
/// One repository (§5.10): the list's fields, the user name for basic auth (never the password), the SSH public key and its fingerprint,
/// the pinned host key's fingerprint, and who added it.
/// </summary>
public sealed record RepositoryDetail(
    Guid Id,
    string Name,
    string Url,
    string Host,
    RepositoryAccess Access,
    bool SkipTlsVerify,
    string? Branch,
    int FetchMinutes,
    bool AutoFetch,
    RepositoryState State,
    bool Fetching,
    string? HeadCommit,
    long? SizeBytes,
    DateTime? LastFetchAt,
    DateTime? LastSuccessAt,
    int Failures,
    string? LastError,
    int LinkedPages,
    string? Username,
    bool PasswordSet,
    string? PublicKey,
    string? KeyFingerprint,
    DateTime? KeyCreatedAt,
    string? HostKeyFingerprint,
    DateTime CreatedAt,
    string? CreatedByName);

/// <summary>
/// <c>POST /repositories</c> (§5.1): the URL (ssh://…, user@host:path or https://…, without credentials), a name, the access, for
/// <see cref="RepositoryAccess.HttpsBasic"/> the user name and password, and for HTTPS whether to skip certificate verification. 400 for
/// the URL (<c>url</c>: a form that isn't allowed, credentials in it), 422 <c>host_not_allowed</c>, 409 <c>duplicate_name</c>, 409
/// <c>too_many_repositories</c>, 503 <c>git_service_unavailable</c>.
/// </summary>
public sealed record RepositoryCreateRequest(string? Name, string? Url, RepositoryAccess Access, string? Username, string? Password, bool SkipTlsVerify);

/// <summary>
/// <c>PUT /repositories/{id}</c> (§5.10): what Manage changes besides credentials and host keys. <see cref="Branch"/> null keeps it; a new
/// one fetches at once. <see cref="FetchMinutes"/> one of the choices; <see cref="SkipTlsVerify"/> HTTPS only.
/// </summary>
public sealed record RepositoryUpdateRequest(string? Name, string? Branch, int FetchMinutes, bool AutoFetch, bool SkipTlsVerify);

/// <summary><c>PUT /repositories/{id}/credentials</c>: SSH: no fields, a new key pair. Basic auth: both, a new user name and password.</summary>
public sealed record RepositoryCredentialsRequest(string? Username, string? Password);

/// <summary><c>POST /repositories/{id}/host-key</c>: trusts the key the last <i>Test</i> was offered (<see cref="RepositoryHostKey.Key"/>).</summary>
public sealed record RepositoryHostKeyRequest(string? Key);

/// <summary>A host key a host offered (§5.4): its key, SHA256 fingerprint, and the one pinned before when it changed.</summary>
public sealed record RepositoryHostKey(string Host, string Key, string Fingerprint, string? PinnedFingerprint);

public sealed record RepositoryBranch(string Name, string Commit);

/// <summary>
/// <c>POST /repositories/{id}/test</c> (§5.1): <see cref="Ok"/> with the default branch and the branches, or <see cref="Error"/> (a code:
/// host_not_allowed, host_key_unknown, host_key_changed, certificate_invalid, auth_refused, not_found, redirected, network, timeout,
/// key_missing, password_missing) and a message saying what to do. The first passing test sets the branch to the default one unless
/// one is set, and the repository to <see cref="RepositoryState.Ready"/>.
/// </summary>
public sealed record RepositoryTestResult(
    bool Ok,
    string? Error,
    string? Message,
    string? DefaultBranch,
    IReadOnlyList<RepositoryBranch> Branches,
    RepositoryHostKey? HostKey,
    string? RedirectedTo,
    RepositoryDetail Repository);

/// <summary>A fetch in the log (§6): when, why, who pressed <i>Fetch now</i>, from and to which commit, the pages it touched, its error.</summary>
public sealed record RepositoryFetchItem(
    Guid Id,
    DateTime StartedAt,
    DateTime? FinishedAt,
    RepositoryFetchTrigger Trigger,
    string? ByName,
    string? FromCommit,
    string? ToCommit,
    int PagesChanged,
    int PagesMissing,
    int PagesRefused,
    string? Error);

/// <summary>A page linked to a file of the repository (the tab <i>Linked pages</i>).</summary>
public sealed record RepositoryLinkedPage(
    Guid Id,
    int Number,
    string Title,
    string Path,
    KbSourceState State,
    string? Message,
    string? SourceCommit,
    bool Archived,
    KbPageStatus Status);

[JsonConverter(typeof(JsonStringEnumConverter<RepositoryEntryKind>))]
public enum RepositoryEntryKind { Folder, File, Symlink, Submodule }

/// <summary>
/// A folder's entry (§6): folders first, then by name. <see cref="Markdown"/> for .md and .markdown files, with their linked
/// <see cref="Page"/> if any.
/// </summary>
public sealed record RepositoryEntry(string Name, string Path, RepositoryEntryKind Kind, long? Size, bool Markdown, KbPageRef? Page);

/// <summary>
/// <c>GET /repositories/{id}/tree?path=</c>: a folder at the newest fetched commit, its entries, and its README (README.md, readme.md,
/// README.markdown, README) as a file when it has one. 409 <c>not_fetched</c> before the first fetch.
/// </summary>
public sealed record RepositoryTree(
    Guid RepositoryId,
    string RepositoryName,
    string Path,
    string Commit,
    string? Branch,
    DateTime? FetchedAt,
    IReadOnlyList<RepositoryEntry> Entries,
    RepositoryFile? Readme);

[JsonConverter(typeof(JsonStringEnumConverter<RepositoryFileKind>))]
public enum RepositoryFileKind
{
    /// <summary>.md or .markdown, UTF-8, small enough: <see cref="RepositoryFile.Text"/> is the Markdown.</summary>
    Markdown,

    /// <summary>Text or code, UTF-8, small enough.</summary>
    Text,

    /// <summary>An image by its bytes (and SVG): shown through the raw endpoint.</summary>
    Image,

    /// <summary>Anything else, or text larger than Repositories__MaxBrowseFileBytes: only <i>Download</i>.</summary>
    Binary,

    /// <summary>A symbolic link: <see cref="RepositoryFile.Target"/> is where it points, never followed.</summary>
    Symlink,

    /// <summary>A submodule: <see cref="RepositoryFile.Target"/> is its commit.</summary>
    Submodule,

    /// <summary>A Git LFS pointer: the content isn't in PNMT's copy.</summary>
    LfsPointer,
}

/// <summary>
/// <c>GET /repositories/{id}/file?path=</c>: one file at the newest fetched commit (§6). For Markdown also its title (the first heading,
/// else the file's name, §7.2), the front matter's summary and tags for <i>Create page</i>, its linked page, and the paths of the
/// repository's linked files with their numbers, so relative links can go to pages (§8). <see cref="LastCommit"/> the newest commit that
/// changed it.
/// </summary>
public sealed record RepositoryFile(
    Guid RepositoryId,
    string Path,
    string Name,
    RepositoryFileKind Kind,
    long Size,
    string Commit,
    string? Text,
    string? Target,
    KbPageRef? Page,
    RepositoryCommit? LastCommit,
    string? Title,
    string? FrontMatterSummary,
    IReadOnlyList<string> FrontMatterTags,
    IReadOnlyList<RepositoryLinkedFile> LinkedFiles);

public sealed record RepositoryCommit(string Sha, string Subject, string AuthorName, DateTime Date);

/// <summary>A file of the repository linked to a page: relative links to it open the page (§8).</summary>
public sealed record RepositoryLinkedFile(string Path, int Number);

/// <summary>
/// A linked page's source (§7.3), in <see cref="KbPageDetail.Source"/>: the repository, the file, the commit its title and content were
/// read at, the file's state, the file's newest commit, and the repository's linked files for relative links (§8).
/// <see cref="Available"/> false while the feature is off or the git service doesn't answer: images and browsing can't be reached.
/// </summary>
public sealed record KbPageSource(
    Guid RepositoryId,
    string RepositoryName,
    string Path,
    string? Branch,
    string? Commit,
    KbSourceState State,
    string? Message,
    DateTime? FetchedAt,
    RepositoryCommit? LastCommit,
    IReadOnlyList<RepositoryLinkedFile> LinkedFiles,
    bool Available);

/// <summary>
/// <c>POST /kb/pages/from-repository</c> (§7.2): a page from a Markdown file. Its title is the file's (§7.2); summary, tags and status are
/// entered, prefilled by the client from the front matter. 409 <c>already_linked</c> naming the page.
/// </summary>
public sealed record KbFromRepositoryRequest(Guid RepositoryId, string? Path, string? Summary, IReadOnlyList<string>? Tags, KbPageStatus Status);

/// <summary>
/// <c>PUT /kb/pages/{id}/source</c> (§7.2): links an existing page to a file; its title and content become the file's, as a revision.
/// <see cref="Revision"/> the one the person saw, for 409 <c>edit_conflict</c>.
/// </summary>
public sealed record KbSourceLinkRequest(Guid RepositoryId, string? Path, int? Revision);
