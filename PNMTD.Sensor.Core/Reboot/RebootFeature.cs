using System.Text.Json;
using Microsoft.Extensions.Logging;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Core.Resilience;
using PNMTD.Sensor.Core.Rights;
using PNMTD.Sensor.Core.Service;
using PNMTD.Sensor.Core.State;

namespace PNMTD.Sensor.Core.Reboot;

/// <summary>
/// A platform's reboot (docs/fix-run1-plan.md §7.2): Linux runs <c>shutdown -r +1 "…"</c>, Windows <c>shutdown /r /t 60 /d p:0:0 /c "…"</c>,
/// both with a minute's notice; cancelled with <c>shutdown -c</c> and <c>shutdown /a</c>. The tests inject their own.
/// </summary>
public interface IRebooter
{
    /// <summary>When this machine booted.</summary>
    DateTimeOffset BootTime();

    /// <summary>Starts the reboot in a minute, with the message for logged-in users; null, or why it couldn't.</summary>
    string? Reboot(string message);

    /// <summary>Cancels the reboot <see cref="Reboot"/> started; null, or why it couldn't.</summary>
    string? Cancel();
}

/// <summary><c>state/reboot.json</c> (§7.2): the reboot PNMT asked for, until the boot. Survives an agent restart.</summary>
public sealed class RebootStore(string folder)
{
    public const string File = "reboot.json";

    public string Path { get; } = System.IO.Path.Combine(folder, File);

    public PendingReboot? Read()
    {
        try
        {
            return System.IO.File.Exists(Path) ? AgentJson.Deserialize<PendingReboot>(System.IO.File.ReadAllText(Path)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            AgentFiles.Quarantine(Path);
            return null;
        }
    }

    public void Save(PendingReboot pending) => AgentFiles.WriteAtomic(Path, AgentJson.Serialize(pending));

    public void Delete()
    {
        try
        {
            System.IO.File.Delete(Path);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>What the 30-second check decided (§7.2).</summary>
public enum RebootStep
{
    /// <summary>No reboot is pending.</summary>
    Nothing,

    /// <summary>Its time hasn't come, or shutdown is counting down.</summary>
    Wait,

    /// <summary>Now: shutdown starts, with a minute's notice.</summary>
    Reboot,

    /// <summary>Its time was missed by more than an hour (the server off, the agent stopped): it waits for the next allowed time.</summary>
    Moved,

    /// <summary>The server booted since PNMT asked: nothing is left to do.</summary>
    Done,

    /// <summary>The machine no longer allows it (reboots turned off, or no time left): it goes.</summary>
    Dropped,

    /// <summary>shutdown ran but the server didn't go down within 10 minutes (cancelled on the machine?): it goes, as a problem.</summary>
    Lost,
}

public sealed record RebootDecision(RebootStep Step, PendingReboot? Pending);

/// <summary>
/// Reboots PNMT asks for (docs/fix-run1-plan.md §7.2): <c>reboot.v1</c>. PNMT asks; the machine decides. <c>reboot-request</c> is refused
/// unless the machine allows reboots (config.yaml's <c>reboot</c>, the window's Remote tab); otherwise the agent picks the next allowed
/// time (at any time: now), keeps it in <c>state/reboot.json</c> and acks with it. Every 30 seconds (and at once after a request) it
/// looks: at that time shutdown starts with a minute's notice and the requester's name; a time missed by more than 60 minutes waits for
/// the next one, so a reboot never happens at an hour nobody chose; a boot since the request ends it. <c>reboot-cancel</c> (or
/// <c>reboot cancel</c> on the machine) takes it back. Each heartbeat carries the pending reboot and the next allowed time.
/// </summary>
public sealed class RebootFeature : IAgentFeature
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    /// <summary>A time missed by more than this waits for the next one (§7.2).</summary>
    public static readonly TimeSpan Missed = TimeSpan.FromMinutes(60);

    /// <summary>shutdown gives a minute's notice; a server still up this long after is not going down.</summary>
    public static readonly TimeSpan ShutdownWithin = TimeSpan.FromMinutes(10);

    private readonly ProblemReporter? problems;
    private readonly IAgentRightsSource? rights;
    private readonly AgentPlatform platform;
    private readonly IRebooter rebooter;
    private readonly ILogger logger;
    private readonly RebootStore store;
    private readonly TimeProvider time;
    private readonly TimeZoneInfo zone;
    private readonly Action<string, bool> systemLog;
    private readonly SemaphoreSlim wake = new(0);
    private readonly Lock gate = new();

    public RebootFeature(ProblemReporter problems, IEnumerable<IAgentRightsSource> rightsSources, IAgentPlatform platform, IRebooter rebooter,
        ILogger<RebootFeature> logger)
        : this(rightsSources.FirstOrDefault(), platform.Platform, rebooter, logger, new RebootStore(AgentFiles.Paths.StateFolder), TimeProvider.System,
            TimeZoneInfo.Local, platform.SystemLog, problems)
    {
    }

    /// <summary>For the tests: a fake clock, zone, folder and rebooter.</summary>
    internal RebootFeature(IAgentRightsSource? rights, AgentPlatform platform, IRebooter rebooter, ILogger logger, RebootStore store, TimeProvider time,
        TimeZoneInfo zone, Action<string, bool>? systemLog = null, ProblemReporter? problems = null)
    {
        this.rights = rights;
        this.platform = platform;
        this.rebooter = rebooter;
        this.logger = logger;
        this.store = store;
        this.time = time;
        this.zone = zone;
        this.systemLog = systemLog ?? ((_, _) => { });
        this.problems = problems;
    }

    public string Name => "reboots";

    public IReadOnlyList<string> Capabilities => [AgentCapabilities.Reboot];

    /// <summary>No rights source (a platform without one): nothing is allowed.</summary>
    private AgentRights Rights => rights?.Current ?? AgentRights.RefusedBecause("no rights");

    public void Configure(AgentConfig config)
    {
    }

    public Task ReportAsync(AgentSession session, CancellationToken ct) => Task.CompletedTask;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Step();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                problems?.Report("reboots", "the pending reboot", e);
            }
            await wake.WaitAsync(Every, ct);
        }
    }

    public Task<Ack?> HandleAsync(AgentSession session, SignedContent request, CancellationToken ct) => Task.FromResult(request.Type switch
    {
        AgentMessageTypes.RebootRequest => (Ack?)Request(request.RequestId, AgentJson.Deserialize<RebootRequest>(request.Body)!),
        AgentMessageTypes.RebootCancel => Cancel(request.RequestId, AgentJson.Deserialize<RebootCancelRequest>(request.Body)!),
        _ => null,
    });

    /// <summary><c>reboot-request</c>: refused, or the time chosen, kept and acked. A reboot already counting down stays as it is.</summary>
    internal Ack Request(string requestId, RebootRequest request)
    {
        var granted = Rights;
        if (RemoteRefusals.Reboot(granted, platform) is { } refusal)
        {
            logger.LogWarning("Reboot requested in PNMT by {By}: refused: {Reason}", request.By, refusal);
            return new Ack(requestId, false, refusal);
        }
        var now = time.GetUtcNow();
        PendingReboot pending;
        lock (gate)
        {
            if (store.Read() is { StartedAt: not null } started)
            {
                return new Ack(requestId, true, null, started.At);
            }
            if (granted.Reboot.Next(now, zone) is not { } at)
            {
                return new Ack(requestId, false, "Not allowed on this server: no time in the next week is allowed for a reboot.");
            }
            pending = new PendingReboot(request.RequestId, TimeZoneInfo.ConvertTime(at, zone), Cut(request.By, 200), now, request.Reason is { } r ? Cut(r, 500) : null);
            store.Save(pending);
        }
        var when = granted.Reboot.Anytime ? "within a minute" : $"at {pending.At:yyyy-MM-dd HH:mm} (local time)";
        logger.LogWarning("Reboot requested in PNMT by {By}{Reason}: {When}", pending.By, pending.Reason is { } why ? $" ({why})" : "", when);
        systemLog($"Reboot requested in PNMT by {pending.By}{(pending.Reason is { } w ? $" ({w})" : "")}: {when}.", false);
        if (granted.Reboot.Anytime)
        {
            wake.Release();
        }
        return new Ack(requestId, true, null, pending.At);
    }

    /// <summary><c>reboot-cancel</c>: the pending reboot goes (a countdown is stopped); nothing pending is fine.</summary>
    internal Ack Cancel(string requestId, RebootCancelRequest request)
    {
        lock (gate)
        {
            var pending = store.Read();
            if (pending is null)
            {
                return new Ack(requestId, true);
            }
            if (request.RequestId is { } id && id != pending.RequestId)
            {
                return new Ack(requestId, false, $"Another reboot is pending, asked for by {pending.By} at {pending.RequestedAt:yyyy-MM-dd HH:mm} UTC.");
            }
            if (pending.StartedAt is not null && rebooter.Cancel() is { } problem)
            {
                return new Ack(requestId, false, $"The reboot is counting down and could not be stopped: {problem}");
            }
            store.Delete();
            logger.LogWarning("The reboot for {By} at {At:yyyy-MM-dd HH:mm} was cancelled in PNMT by {Cancelled}", pending.By, pending.At, request.By);
            systemLog($"The reboot PNMT asked for (by {pending.By}) was cancelled in PNMT by {request.By}.", false);
            return new Ack(requestId, true, null, pending.At);
        }
    }

    /// <summary>
    /// The check (§7.2), pure: what to do with the pending reboot now. A boot since the request ends it; a countdown waits, and is lost
    /// after 10 minutes; a reboot the machine no longer allows goes; at its time it starts, unless the time was missed by more than an
    /// hour: then the next allowed time.
    /// </summary>
    public static RebootDecision Decide(PendingReboot? pending, RebootRights rights, DateTimeOffset now, DateTimeOffset boot, TimeZoneInfo zone)
    {
        if (pending is null)
        {
            return new RebootDecision(RebootStep.Nothing, null);
        }
        if (boot > pending.RequestedAt)
        {
            return new RebootDecision(RebootStep.Done, pending);
        }
        if (pending.StartedAt is { } started)
        {
            return new RebootDecision(now - started > ShutdownWithin ? RebootStep.Lost : RebootStep.Wait, pending);
        }
        if (!rights.Allowed)
        {
            return new RebootDecision(RebootStep.Dropped, pending);
        }
        if (now < pending.At)
        {
            return new RebootDecision(RebootStep.Wait, pending);
        }
        if (now - pending.At <= Missed)
        {
            return new RebootDecision(RebootStep.Reboot, pending);
        }
        return rights.Next(now, zone) is { } next
            ? new RebootDecision(RebootStep.Moved, pending with { At = TimeZoneInfo.ConvertTime(next, zone) })
            : new RebootDecision(RebootStep.Dropped, pending);
    }

    /// <summary>One look at the pending reboot: decides, and acts on it.</summary>
    public RebootDecision Step()
    {
        lock (gate)
        {
            var decision = Decide(store.Read(), Rights.Reboot, time.GetUtcNow(), rebooter.BootTime(), zone);
            var pending = decision.Pending;
            switch (decision.Step)
            {
                case RebootStep.Reboot:
                    var message = $"PNMT: reboot requested by {pending!.By}" + (pending.Reason is { } reason ? $": {reason}" : "");
                    if (rebooter.Reboot(Cut(message.ReplaceLineEndings(" "), 400)) is { } failed)
                    {
                        problems?.Report("reboots", "rebooting", $"The reboot PNMT asked for (by {pending.By}) didn't start: {failed}");
                        logger.LogWarning("The reboot for {By} didn't start: {Problem}", pending.By, failed);
                        return decision;
                    }
                    store.Save(pending with { StartedAt = time.GetUtcNow() });
                    logger.LogWarning("Rebooting in a minute, as PNMT asked (by {By})", pending.By);
                    systemLog($"Rebooting in a minute, as PNMT asked (by {pending.By}).", true);
                    break;
                case RebootStep.Moved:
                    store.Save(pending!);
                    logger.LogWarning("The reboot for {By} was missed by more than an hour (the server was off, or the agent stopped): it waits for {At:yyyy-MM-dd HH:mm}",
                        pending.By, pending.At);
                    break;
                case RebootStep.Done:
                    store.Delete();
                    logger.LogInformation(pending!.StartedAt is null
                        ? "The server restarted since PNMT asked for a reboot (by {By}): nothing left to do"
                        : "Rebooted as PNMT asked (by {By})", pending.By);
                    break;
                case RebootStep.Dropped:
                    store.Delete();
                    logger.LogWarning("The reboot for {By} goes: this server no longer allows it", pending!.By);
                    break;
                case RebootStep.Lost:
                    store.Delete();
                    problems?.Report("reboots", "rebooting", $"The reboot PNMT asked for (by {pending!.By}) didn't happen within 10 minutes of shutdown: was it cancelled on the server?");
                    break;
            }
            return decision;
        }
    }

    /// <summary>
    /// The heartbeat's part (§7.2): the reboot that waits (not one a boot already ended), and the next time the machine allows a
    /// reboot (none when it is off, or allowed at any time).
    /// </summary>
    public Heartbeat OnHeartbeat(Heartbeat heartbeat)
    {
        var now = time.GetUtcNow();
        var reboot = Rights.Reboot;
        var pending = store.Read() is { } p && rebooter.BootTime() <= p.RequestedAt ? p : null;
        var next = reboot.Allowed && !reboot.Anytime && reboot.Next(now, zone) is { } at ? TimeZoneInfo.ConvertTime(at, zone) : (DateTimeOffset?)null;
        return heartbeat with { PendingReboot = pending, NextRebootAt = next };
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>
/// The command lines' <c>config reboot at 04:00[,22:30] [--days sat,sun]</c> (docs/fix-run1-plan.md §9): local times as <c>HH:mm</c>
/// separated by commas, and days (<c>mon</c> … <c>sun</c>) the same way; no days, every day.
/// </summary>
public static class RebootArguments
{
    /// <summary>Null, or what is wrong with the arguments.</summary>
    public static string? Parse(string times, string? days, out List<TimeOnly> at, out List<DayOfWeek> on)
    {
        var parsed = times.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => LocalSchedule.TryParseTime(t, out var time) ? (TimeOnly?)time : null).ToList();
        var named = (days ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(LocalSchedule.ParseDay).ToList();
        at = parsed.OfType<TimeOnly>().Distinct().Order().ToList();
        on = LocalSchedule.Week.Where(d => named.Contains(d)).ToList();
        if (parsed.Count == 0 || parsed.Any(t => t is null))
        {
            return $"\"{times}\": local times as HH:mm, separated by commas, e.g. 04:00,22:30";
        }
        return days is not null && (named.Count == 0 || named.Any(d => d is null)) ? $"--days {days}: days separated by commas: mon, tue, wed, thu, fri, sat, sun" : null;
    }
}
