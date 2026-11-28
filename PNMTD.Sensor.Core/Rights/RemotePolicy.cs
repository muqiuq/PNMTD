using System.Text.Json;
using Microsoft.Extensions.Logging;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Core.Resilience;
using PNMTD.Sensor.Core.Service;
using PNMTD.Sensor.Core.State;

namespace PNMTD.Sensor.Core.Rights;

/// <summary>
/// <c>C:\ProgramData\PNMT Sensor\state\remote-policy.json</c> (docs/fix-run1-plan.md §7.2, §8.1): what a Windows server allows PNMT
/// beyond scripts, written only by the window's Remote tab and <c>pnmt-sensor.exe config</c>, both an administrator's. Reboots and
/// updates from PNMT are off until an administrator turns them on. In the shared core, not the Windows project, so the tests (which
/// can't load a WinForms project) read it.
/// </summary>
public sealed record RemotePolicy(RemotePolicy.RebootPolicy Reboot, RemotePolicy.UpdatePolicy Update)
{
    public const string File = "remote-policy.json";

    /// <summary>The window's times when nothing is set: 04:00, as on Linux.</summary>
    public static RemotePolicy Off { get; } = new(new RebootPolicy(false, false, ["04:00"], []), new UpdatePolicy(false));

    /// <summary><c>reboot</c>: allowed, at any time (with a minute's notice) or at these local times (<c>HH:mm</c>), on these days (<c>mon</c> … <c>sun</c>; empty: every day).</summary>
    public sealed record RebootPolicy(bool Allowed = false, bool Anytime = false, IReadOnlyList<string>? At = null, IReadOnlyList<string>? Days = null);

    /// <summary><c>update</c>: PNMT may update this agent to the version it offers.</summary>
    public sealed record UpdatePolicy(bool Allowed = false);

    public static string PathIn(string stateFolder) => System.IO.Path.Combine(stateFolder, File);

    /// <summary>The file's rights: missing, the defaults (everything off); not valid JSON, refused (everything off, and why).</summary>
    public static AgentRights Read(string path)
    {
        string text;
        try
        {
            if (!System.IO.File.Exists(path))
            {
                return Rights(Off, AgentRights.FromDefaults, null, []);
            }
            text = System.IO.File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Rights(Off, AgentRights.Refused, $"it can't be read: {e.Message}", []);
        }
        return Parse(text);
    }

    /// <summary>
    /// The rights a file's text grants (pure, for the tests). A time or a day that can't be read turns reboots off, with a warning, as
    /// on Linux: a list that restricts a right must never silently widen it.
    /// </summary>
    public static AgentRights Parse(string text)
    {
        RemotePolicy? policy;
        try
        {
            policy = AgentJson.Deserialize<RemotePolicy>(text);
        }
        catch (JsonException e)
        {
            return Rights(Off, AgentRights.Refused, $"{File} is not valid JSON: {e.Message}", []);
        }
        if (policy is null)
        {
            return Rights(Off, AgentRights.FromDefaults, null, []);
        }
        return Rights(policy with { Reboot = policy.Reboot ?? Off.Reboot, Update = policy.Update ?? Off.Update }, AgentRights.FromPolicy, null, []);
    }

    private static AgentRights Rights(RemotePolicy policy, string source, string? problem, List<string> warnings)
    {
        var reboot = policy.Reboot;
        var times = new List<TimeOnly>();
        var days = new List<DayOfWeek>();
        var allowed = reboot.Allowed && source != AgentRights.Refused;
        foreach (var at in reboot.At ?? [])
        {
            if (LocalSchedule.TryParseTime(at, out var time))
            {
                times.Add(time);
            }
            else
            {
                warnings.Add($"reboot.at: \"{at}\" is not a time (HH:mm), so reboots are off");
                allowed = false;
            }
        }
        foreach (var name in reboot.Days ?? [])
        {
            if (LocalSchedule.ParseDay(name) is { } day)
            {
                days.Add(day);
            }
            else
            {
                warnings.Add($"reboot.days: \"{name}\" is not a day (mon … sun), so reboots are off");
                allowed = false;
            }
        }
        if (allowed && !reboot.Anytime && times.Count == 0)
        {
            warnings.Add("reboot.at lists no time, so a reboot PNMT asks for is refused until it does");
        }
        var rights = new RebootRights(allowed, reboot.Anytime, times.Distinct().Order().ToList(), days.Distinct().ToList());
        return new AgentRights(source, problem, KeyRights.Off, ScriptRights.Off, CollectRights.Off, warnings, OsUpdateRights.Off, rights,
            new RemoteUpdateRights(policy.Update.Allowed && source != AgentRights.Refused));
    }

    /// <summary>What the file says now, to change one part of it (an unreadable file starts from <see cref="Off"/>).</summary>
    public static RemotePolicy Load(string path)
    {
        try
        {
            return System.IO.File.Exists(path) && AgentJson.Deserialize<RemotePolicy>(System.IO.File.ReadAllText(path)) is { } policy
                ? policy with { Reboot = policy.Reboot ?? Off.Reboot, Update = policy.Update ?? Off.Update }
                : Off;
        }
        catch (JsonException)
        {
            return Off;
        }
    }

    /// <summary>Written atomically into the state folder; <see cref="WindowsRights"/> notices it within seconds and the agent reconnects.</summary>
    public void Save() => AgentFiles.WriteState(File, this);
}

/// <summary>
/// The rights on a Windows server (docs/fix-run1-plan.md §7.2): <see cref="RemotePolicy"/>'s file, read at start, again within a few
/// seconds of a change (a watch on the state folder) and every minute anyway. A change raises <see cref="Version"/>, so the service
/// reconnects and its hello announces them: no restart. Scripts keep their own policy (scripts-policy.json); the rest is off here.
/// </summary>
public sealed class WindowsRights : IAgentRightsSource, IAgentFeature
{
    private readonly ILogger<WindowsRights> logger;
    private readonly ProblemReporter? problems;
    private readonly string path;
    private readonly SemaphoreSlim changed = new(0);
    private AgentRights current;
    private string fingerprint;
    private int version;

    public WindowsRights(ProblemReporter problems, ILogger<WindowsRights> logger)
        : this(RemotePolicy.PathIn(AgentFiles.Paths.StateFolder), logger, problems)
    {
    }

    /// <summary>For the tests: another file.</summary>
    public WindowsRights(string path, ILogger<WindowsRights> logger, ProblemReporter? problems = null)
    {
        this.path = path;
        this.logger = logger;
        this.problems = problems;
        current = RemotePolicy.Read(path);
        fingerprint = Fingerprint(current);
    }

    public AgentRights Current => Volatile.Read(ref current);

    public int Version => Volatile.Read(ref version);

    public string Name => RemotePolicy.File;

    /// <summary>None of its own: <c>reboot.v1</c> and <c>update.remote.v1</c> follow these rights.</summary>
    public IReadOnlyList<string> Capabilities => [];

    public void Configure(AgentConfig config)
    {
    }

    public Task ReportAsync(AgentSession session, CancellationToken ct) => Task.CompletedTask;

    public Task<Ack?> HandleAsync(AgentSession session, SignedContent request, CancellationToken ct) => Task.FromResult<Ack?>(null);

    public async Task RunAsync(CancellationToken ct)
    {
        Announce(current, first: true);
        using var watcher = Watch();
        while (!ct.IsCancellationRequested)
        {
            // The window writes the file at once (a temporary file, then a rename): a second settles it.
            if (await changed.WaitAsync(TimeSpan.FromMinutes(1), ct))
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                while (changed.CurrentCount > 0)
                {
                    await changed.WaitAsync(ct);
                }
            }
            Reload();
        }
    }

    /// <summary>Reads the file again; a change in the effective rights raises <see cref="Version"/>.</summary>
    public void Reload()
    {
        var next = RemotePolicy.Read(path);
        Volatile.Write(ref current, next);
        var nextFingerprint = Fingerprint(next);
        if (nextFingerprint == fingerprint)
        {
            return;
        }
        fingerprint = nextFingerprint;
        Interlocked.Increment(ref version);
        Announce(next, first: false);
    }

    private void Announce(AgentRights rights, bool first)
    {
        foreach (var warning in rights.Warnings)
        {
            logger.LogWarning("{File}: {Warning}", RemotePolicy.File, warning);
        }
        if (rights.Source == AgentRights.Refused)
        {
            problems?.Report(RemotePolicy.File, "reading", $"{path} is refused: {rights.Problem}. Reboots and updates from PNMT are off.");
        }
        var text = rights.DescribeRemote() + (rights.Source == AgentRights.FromDefaults ? " (the defaults: nothing set in the Remote tab)" : "");
        if (first)
        {
            logger.LogInformation("Rights on the server: {Rights}", text);
        }
        else
        {
            logger.LogWarning("Rights changed on the server: {Rights}", text);
        }
    }

    private FileSystemWatcher? Watch()
    {
        var folder = System.IO.Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(folder);
            var watcher = new FileSystemWatcher(folder, RemotePolicy.File)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            FileSystemEventHandler wake = (_, _) => changed.Release();
            watcher.Changed += wake;
            watcher.Created += wake;
            watcher.Deleted += wake;
            watcher.Renamed += (_, _) => changed.Release();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning("{File} is not watched ({Message}): it is read again every minute.", RemotePolicy.File, e.Message);
            return null;
        }
    }

    private static string Fingerprint(AgentRights rights) => AgentJson.Serialize(rights.Summary());
}
