namespace PNMTD.Repositories;

/// <summary>
/// The <c>Repositories</c> section of .env (docs/git-repositories-plan.md §14.1), one name each for the app and the git service: compose
/// hands the git service only its own. <see cref="ServiceKey"/> unset is the feature off (<see cref="RepositorySetup.Configured"/>).
/// </summary>
public sealed class RepositoryOptions
{
    public const string Section = "Repositories";

    /// <summary>The fetch intervals one can pick, in minutes (§5.6); a new repository's is <see cref="DefaultFetchMinutes"/>.</summary>
    public static readonly IReadOnlyList<int> FetchMinuteChoices = [5, 15, 30, 60, 180, 360, 720, 1440, 10080];

    public const int DefaultFetchMinutes = 1440;

    /// <summary><c>PNMTD_GIT_KEY</c>: the bearer key between the app and the git service, 64 hex digits. Unset: the feature is off.</summary>
    public string? ServiceKey { get; set; }

    /// <summary>The app: where the git service answers (compose's <c>http://pnmtd-git:8081</c>).</summary>
    public string ServiceUrl { get; set; } = "http://pnmtd-git:8081";

    /// <summary>Both: hosts a repository may name, separated by spaces or commas; empty is any. The git service enforces it (§15.2).</summary>
    public string? AllowedHosts { get; set; }

    /// <summary>The git service: a copy larger than this is stopped and refused (§5.8).</summary>
    public int MaxRepositoryMb { get; set; } = 1024;

    /// <summary>The app: 432 while the git service's volume has less than this free (§5.9).</summary>
    public long MinFreeMb { get; set; } = 2048;

    /// <summary>The app: at most this many repositories.</summary>
    public int MaxRepositories { get; set; } = 50;

    /// <summary>The git service: git is killed after these (§15.3).</summary>
    public int CloneTimeoutSeconds { get; set; } = 900;

    public int FetchTimeoutSeconds { get; set; } = 300;

    public int ReadTimeoutSeconds { get; set; } = 30;

    /// <summary>The git service: git and ssh processes at once; more wait, then 503 <c>busy</c>.</summary>
    public int MaxGitProcesses { get; set; } = 8;

    /// <summary>The app: fetches at once (§5.6).</summary>
    public int MaxParallelFetches { get; set; } = 2;

    /// <summary>The app: text and code are shown up to this; larger files are only <i>Download</i> (§6).</summary>
    public int MaxBrowseFileBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>The app: 431 after this many failed fetches in a row of a repository that has fetched before (§5.9).</summary>
    public int FailuresBeforeAlarm { get; set; } = 3;

    /// <summary>The app: how long the fetch log is kept.</summary>
    public int FetchLogDays { get; set; } = 30;

    /// <summary>The git service: its volume, with <c>repos/</c> and <c>secrets/</c> (§4.3).</summary>
    public string DataPath { get; set; } = "/var/lib/pnmtd/git";

    /// <summary>The git service: its port on the git network.</summary>
    public int Port { get; set; } = 8081;

    /// <summary>The allowlist as a set of lower-case host names; empty is any host.</summary>
    public IReadOnlySet<string> AllowedHostSet() =>
        (AllowedHosts ?? "").Split([' ', ',', ';', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(h => h.TrimEnd('.').ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
}
