using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace PNMTD.Models.Db;

// Git repositories (docs/git-repositories-plan.md §12): the repositories PNMT fetches through the git service pnmtd-git, and the log of
// their fetches. No credential is here: SSH keys, passwords, the pinned host key and the URL the credentials are bound to live in the
// git service's volume (§4.3). The pages linked to their files are kb_pages with a source (KnowledgeBaseEntities).

/// <summary>How the git service reaches a repository (§5.1); fixed once added.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RepositoryAccess>))]
public enum RepositoryAccess
{
    /// <summary>SSH with a key pair of the repository's own, made by the git service (§5.2).</summary>
    SshKey = 0,

    /// <summary>HTTPS without credentials (§5.3).</summary>
    HttpsPublic = 1,

    /// <summary>HTTPS with a user name and a password or token, kept by the git service (§5.3).</summary>
    HttpsBasic = 2,
}

/// <summary>
/// Where a repository stands (§5.9): <see cref="NotTested"/> until a <i>Test</i> passes, <see cref="Ready"/> after it until the first
/// fetch ends, then <see cref="Ok"/> or <see cref="Failing"/>. Whether a fetch runs right now is the task's, not stored.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RepositoryState>))]
public enum RepositoryState
{
    NotTested = 0,
    Ready = 1,
    Ok = 2,
    Failing = 3,
}

/// <summary>Why a fetch ran (§12.1).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RepositoryFetchTrigger>))]
public enum RepositoryFetchTrigger
{
    /// <summary>The interval, by the task.</summary>
    Interval = 0,

    /// <summary><i>Fetch now</i>, by a person.</summary>
    Manual = 1,

    /// <summary>The branch changed (§5.5), or the first fetch after <i>Add</i>.</summary>
    Changed = 2,
}

/// <summary>A git repository (§12.1): one URL, one branch, how often it is fetched, and where it stands.</summary>
[Table("repositories")]
[Audited]
public class RepositoryEntity
{
    /// <summary>Also the git service's name for its copy and its secrets.</summary>
    [Key]
    public Guid Id { get; set; }

    /// <summary>1–80 characters, unique regardless of case.</summary>
    [MaxLength(80)]
    public string Name { get; set; } = "";

    [MaxLength(80)]
    [AuditIgnore]
    public string NormalizedName { get; set; } = "";

    /// <summary>As entered and checked (§5.1), never with credentials; fixed once added.</summary>
    [MaxLength(500)]
    public string Url { get; set; } = "";

    /// <summary>The URL's host, for the list and the allowlist.</summary>
    [MaxLength(253)]
    public string Host { get; set; } = "";

    public RepositoryAccess Access { get; set; }

    /// <summary>For <see cref="RepositoryAccess.HttpsBasic"/>; the password is only in the git service.</summary>
    [MaxLength(200)]
    public string? Username { get; set; }

    /// <summary>HTTPS only (§5.3): git doesn't check the server's certificate. The git service keeps its own copy and acts on that.</summary>
    public bool SkipTlsVerify { get; set; }

    /// <summary>For <see cref="RepositoryAccess.SshKey"/>, as the git service answered: OpenSSH's one line, no secret.</summary>
    [AuditPlain("the public half of the repository's SSH key, added on the git host; the private key never leaves the git service")]
    public string? PublicKey { get; set; }

    [MaxLength(64)]
    [AuditPlain("the SHA256 fingerprint of the public key")]
    public string? KeyFingerprint { get; set; }

    [AuditIgnore]
    public DateTime? KeyCreatedAt { get; set; }

    /// <summary>SSH: the SHA256 fingerprint of the host key pinned in the git service (§5.4).</summary>
    [MaxLength(64)]
    [AuditPlain("the SHA256 fingerprint of the host's public key")]
    public string? HostKeyFingerprint { get; set; }

    /// <summary>Null until the first passing <i>Test</i>, which sets the default branch unless one is picked.</summary>
    [MaxLength(255)]
    public string? Branch { get; set; }

    /// <summary>One of <c>RepositoryOptions.FetchMinuteChoices</c>: 5 to 10080, 1440 by default (§5.6).</summary>
    public int FetchMinutes { get; set; } = 1440;

    /// <summary>Off: only <i>Fetch now</i> fetches (§5.6).</summary>
    public bool AutoFetch { get; set; } = true;

    [AuditIgnore]
    public RepositoryState State { get; set; }

    /// <summary>The copy's head of the branch after the last successful fetch: SHA-1 or SHA-256.</summary>
    [MaxLength(64)]
    [AuditIgnore]
    public string? HeadCommit { get; set; }

    /// <summary>The copy's size on the git service's volume after the last fetch (§5.8).</summary>
    [AuditIgnore]
    public long? SizeBytes { get; set; }

    [AuditIgnore]
    public DateTime? LastFetchAt { get; set; }

    [AuditIgnore]
    public DateTime? LastSuccessAt { get; set; }

    /// <summary>Failed fetches in a row; 431 from Repositories__FailuresBeforeAlarm once it has fetched before.</summary>
    [AuditIgnore]
    public int Failures { get; set; }

    /// <summary>The last failure, shortened, without credentials; null after a success.</summary>
    [MaxLength(1000)]
    [AuditIgnore]
    public string? LastError { get; set; }

    [AuditIgnore]
    public DateTime CreatedAt { get; set; }

    [AuditIgnore]
    public Guid? CreatedBy { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? CreatedByName { get; set; }

    [AuditIgnore]
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A fetch (§12.1), kept Repositories__FetchLogDays (30): when, why, from and to which commit, the pages it changed, its error.</summary>
[Table("repository_fetches")]
[NotAudited("a log of its own: the repository's fetch log")]
public class RepositoryFetchEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid RepositoryId { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public RepositoryFetchTrigger Trigger { get; set; }

    /// <summary>Who pressed <i>Fetch now</i>; null for the task.</summary>
    [MaxLength(200)]
    public string? ByName { get; set; }

    [MaxLength(64)]
    public string? FromCommit { get; set; }

    [MaxLength(64)]
    public string? ToCommit { get; set; }

    public int PagesChanged { get; set; }

    public int PagesMissing { get; set; }

    /// <summary>Pages refused: too large or not UTF-8 (§7.6).</summary>
    public int PagesRefused { get; set; }

    [MaxLength(1000)]
    public string? Error { get; set; }
}
