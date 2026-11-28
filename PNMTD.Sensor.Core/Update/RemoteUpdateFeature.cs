using System.Text.Json;
using Microsoft.Extensions.Logging;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Core.Resilience;
using PNMTD.Sensor.Core.Rights;
using PNMTD.Sensor.Core.Service;
using PNMTD.Sensor.Core.State;

namespace PNMTD.Sensor.Core.Update;

/// <summary>The update the service started for PNMT (<c>state/update-request.json</c>, docs/fix-run1-plan.md §8.2), until its outcome is known.</summary>
public sealed record RemoteUpdateRequestFile(Guid RequestId, string From, string To, string By, DateTimeOffset RequestedAt);

/// <summary>The updater's last step (<c>state/update-progress.json</c>), which the service relays as <c>agent-update-progress</c>.</summary>
public sealed record RemoteUpdateProgressFile(Guid RequestId, string Step, DateTimeOffset At);

/// <summary>
/// The state of an update PNMT asked for (§8.2), in the state folder: the request (written by the service), the updater's last step,
/// and the outcome (<c>last-update.json</c>), which every hello carries from then on. The new version records its own success when it
/// starts (<see cref="Settle"/>), so its first hello says so; the updater records a rollback or a failure when it ends.
/// </summary>
public sealed class RemoteUpdateFiles(string folder)
{
    public const string RequestFile = "update-request.json";
    public const string ProgressFile = "update-progress.json";
    public const string LastFile = "last-update.json";

    public string Folder { get; } = folder;

    public RemoteUpdateRequestFile? ReadRequest() => Read<RemoteUpdateRequestFile>(RequestFile);

    public void WriteRequest(RemoteUpdateRequestFile request) => Write(RequestFile, request);

    public RemoteUpdateProgressFile? ReadProgress() => Read<RemoteUpdateProgressFile>(ProgressFile);

    public void WriteProgress(RemoteUpdateProgressFile progress) => Write(ProgressFile, progress);

    public AgentLastUpdate? ReadLast() => Read<AgentLastUpdate>(LastFile);

    /// <summary>
    /// The version that runs now is the one PNMT asked for: that request is updated. Called by the service at start and before each
    /// hello; answers the outcome it wrote, or null.
    /// </summary>
    public AgentLastUpdate? Settle(string runningVersion, DateTimeOffset now)
    {
        if (ReadRequest() is not { } request || request.To != runningVersion)
        {
            return null;
        }
        return Finish(request, AgentUpdateOutcome.Updated, null, now);
    }

    /// <summary>
    /// The outcome of a request, recorded once: the new version's own "updated" stays when the updater reports the same; the request
    /// and its last step go.
    /// </summary>
    public AgentLastUpdate Finish(RemoteUpdateRequestFile request, AgentUpdateOutcome outcome, string? reason, DateTimeOffset now)
    {
        var last = ReadLast();
        if (last is null || last.RequestId != request.RequestId)
        {
            last = new AgentLastUpdate(request.RequestId, request.From, request.To, outcome, reason is null ? null : Cut(reason, 1000), now);
            Write(LastFile, last);
        }
        Delete(RequestFile);
        Delete(ProgressFile);
        return last;
    }

    public void DeleteRequest() => Delete(RequestFile);

    private T? Read<T>(string name) where T : class
    {
        var path = Path.Combine(Folder, name);
        try
        {
            return File.Exists(path) ? AgentJson.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            AgentFiles.Quarantine(path);
            return null;
        }
    }

    private void Write<T>(string name, T value) => AgentFiles.WriteAtomic(Path.Combine(Folder, name), AgentJson.Serialize(value));

    private void Delete(string name)
    {
        try
        {
            File.Delete(Path.Combine(Folder, name));
        }
        catch (IOException)
        {
        }
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>
/// Starts the command line's updater outside the service (docs/fix-run1-plan.md §8.2), since the updater stops the service: Linux in a
/// transient unit (<c>systemd-run</c>, as apt runs), Windows as a one-time scheduled task as SYSTEM.
/// </summary>
public interface IUpdateLauncher
{
    /// <summary>Starts <c>update --request &lt;id&gt;</c> and returns at once; null, or why it couldn't.</summary>
    string? Start(Guid requestId);

    /// <summary>Whether that updater still runs; null when that can't be told.</summary>
    bool? Running(Guid requestId);

    /// <summary>Removes what finished updaters left (Windows' tasks); systemd collects its units itself.</summary>
    void CleanUp()
    {
    }
}

/// <summary>
/// The updater's side of an update PNMT asked for (<c>update --request &lt;id&gt;</c>, started by <see cref="IUpdateLauncher"/>): the request
/// the service wrote, the update as the command line runs it (the signed manifest, the SHA-256, <c>.previous</c>, the rollback), its steps
/// for PNMT, and its outcome.
/// </summary>
public static class RemoteUpdateRun
{
    /// <summary>
    /// Runs <paramref name="update"/> (given the version PNMT asked for and a callback for the steps; answers the version installed) and
    /// records how it ended. Answers the exit code and a line for the unit's or task's log.
    /// </summary>
    public static async Task<(int ExitCode, string Line)> RunAsync(RemoteUpdateFiles files, Guid requestId, Func<string, Action<string>, Task<string>> update,
        TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var request = files.ReadRequest();
        if (request is null || request.RequestId != requestId)
        {
            return (2, $"No update {requestId} is waiting: the service writes {RemoteUpdateFiles.RequestFile} before it starts this.");
        }
        // What the end needs is loaded now: once the new version replaced this program, nothing new may be loaded from its file.
        _ = AgentJson.Serialize(new AgentLastUpdate(requestId, request.From, request.To, AgentUpdateOutcome.Failed, null, time.GetUtcNow()));
        try
        {
            var version = await update(request.To, step => files.WriteProgress(new RemoteUpdateProgressFile(requestId, step, time.GetUtcNow())));
            files.Finish(request, AgentUpdateOutcome.Updated, null, time.GetUtcNow());
            return (0, $"Updated from {request.From} to {version}, as PNMT asked (for {request.By}).");
        }
        catch (RolledBackException e)
        {
            files.Finish(request, AgentUpdateOutcome.RolledBack, e.Message, time.GetUtcNow());
            return (AgentUpdate.RolledBackExitCode, $"Rolled back: {e.Message}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            files.Finish(request, AgentUpdateOutcome.Failed, e.Message, time.GetUtcNow());
            return (1, $"Failed: {e.Message}");
        }
    }
}

/// <summary>
/// Updates PNMT asks for (docs/fix-run1-plan.md §8.2): <c>update.remote.v1</c>. Off unless the machine allows it (config.yaml's
/// <c>agent_update.remote</c>, the window's Remote tab). <c>agent-update</c> is refused when it isn't allowed, when PNMT's offer is no
/// longer the version asked for, or while another update runs; otherwise the request is kept, the updater starts outside the service
/// (<see cref="IUpdateLauncher"/>) and the ack goes. The updater's steps go to PNMT as <c>agent-update-progress</c> while this service
/// still runs; the outcome is in <c>last-update.json</c> and the next hello (a new outcome reconnects). <b>This is the only part of the
/// service that starts the updater</b> (docs/agent-update-plan.md §7, R4, with §8.1's exception), and only while the machine allows it.
/// </summary>
public sealed class RemoteUpdateFeature : IAgentFeature
{
    /// <summary>An update with no outcome after this is recorded as failed (the download alone may take 15 minutes).</summary>
    public static readonly TimeSpan Lost = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    private readonly IAgentRightsSource? rights;
    private readonly AgentPlatform platform;
    private readonly string version;
    private readonly IUpdateLauncher launcher;
    private readonly Func<CancellationToken, Task<UpdateOffer>> offer;
    private readonly RemoteUpdateFiles files;
    private readonly TimeProvider time;
    private readonly ILogger logger;
    private readonly ProblemReporter? problems;
    private readonly Action<string, bool> systemLog;
    private readonly HashSet<(Guid, string)> sent = [];
    private string seen;
    private int helloVersion;
    private DateTimeOffset nextCleanUp = DateTimeOffset.MinValue;

    public RemoteUpdateFeature(ProblemReporter problems, IEnumerable<IAgentRightsSource> rightsSources, IAgentPlatform platform, IUpdateLauncher launcher,
        ILogger<RemoteUpdateFeature> logger)
        : this(rightsSources.FirstOrDefault(), platform.Platform, platform.Version, launcher,
            ct => AgentUpdate.OfferAsync(AgentFiles.ReadConfig() ?? throw new InvalidOperationException("Not joined."), platform.Platform, platform.Architecture,
                platform.Version, new Progress<string>(), ct),
            new RemoteUpdateFiles(AgentFiles.Paths.StateFolder), TimeProvider.System, logger, platform.SystemLog, problems)
    {
    }

    /// <summary>For the tests: a fake offer, folder, clock and launcher.</summary>
    internal RemoteUpdateFeature(IAgentRightsSource? rights, AgentPlatform platform, string version, IUpdateLauncher launcher,
        Func<CancellationToken, Task<UpdateOffer>> offer, RemoteUpdateFiles files, TimeProvider time, ILogger logger,
        Action<string, bool>? systemLog = null, ProblemReporter? problems = null)
    {
        this.rights = rights;
        this.platform = platform;
        this.version = version;
        this.launcher = launcher;
        this.offer = offer;
        this.files = files;
        this.time = time;
        this.logger = logger;
        this.systemLog = systemLog ?? ((_, _) => { });
        this.problems = problems;
        Settle();
        seen = Key(files.ReadLast());
    }

    public string Name => "remote update";

    public IReadOnlyList<string> Capabilities => [AgentCapabilities.RemoteUpdate];

    private AgentRights Rights => rights?.Current ?? AgentRights.RefusedBecause("no rights");

    /// <summary>The hello's last update: this version's own success first, when it is the one PNMT asked for.</summary>
    public AgentLastUpdate? LastUpdate
    {
        get
        {
            Settle();
            return files.ReadLast();
        }
    }

    public int HelloVersion => Volatile.Read(ref helloVersion);

    public void Configure(AgentConfig config)
    {
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Look();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                problems?.Report("remote update", "following the update", e);
            }
            await Task.Delay(Tick, time, ct);
        }
    }

    /// <summary>One look: this version's success, a new outcome (the hello changes), an update that never ended, and old tasks.</summary>
    internal void Look()
    {
        Settle();
        var now = time.GetUtcNow();
        if (files.ReadRequest() is { } request && now - request.RequestedAt > Lost && launcher.Running(request.RequestId) != true)
        {
            var last = files.Finish(request, AgentUpdateOutcome.Failed, $"The update to {request.To} reported no outcome within {Lost.TotalMinutes:0} minutes.", now);
            logger.LogWarning("The update to {To} PNMT asked for (by {By}) reported no outcome: {Reason}", request.To, request.By, last.Reason);
        }
        var key = Key(files.ReadLast());
        if (key != seen)
        {
            seen = key;
            if (files.ReadLast() is { } last)
            {
                logger.LogInformation("The update PNMT asked for: {From} → {To}, {Outcome}{Reason}", last.From, last.To,
                    last.Outcome switch { AgentUpdateOutcome.Updated => "updated", AgentUpdateOutcome.RolledBack => "rolled back", _ => "failed" },
                    last.Reason is { } r ? $": {r}" : "");
            }
            Interlocked.Increment(ref helloVersion);
        }
        if (now >= nextCleanUp)
        {
            nextCleanUp = now + TimeSpan.FromMinutes(10);
            launcher.CleanUp();
        }
    }

    private void Settle()
    {
        if (files.Settle(version, time.GetUtcNow()) is { } updated)
        {
            logger.LogInformation("Updated from {From} to {To}, as PNMT asked", updated.From, updated.To);
        }
    }

    /// <summary>The updater's new steps, while this service still runs (it stops at installing).</summary>
    public async Task ReportAsync(AgentSession session, CancellationToken ct)
    {
        if (files.ReadProgress() is not { } progress || files.ReadRequest()?.RequestId != progress.RequestId || !sent.Add((progress.RequestId, progress.Step)))
        {
            return;
        }
        await session.SendAsync(AgentMessageTypes.AgentUpdateProgress, new AgentUpdateProgress(progress.RequestId, progress.Step), ct);
    }

    public async Task<Ack?> HandleAsync(AgentSession session, SignedContent request, CancellationToken ct) =>
        request.Type == AgentMessageTypes.AgentUpdate
            ? await RequestAsync(request.RequestId, AgentJson.Deserialize<AgentUpdateRequest>(request.Body)!, ct)
            : null;

    /// <summary><c>agent-update</c>: refused with the reason, or kept and the updater started.</summary>
    internal async Task<Ack> RequestAsync(string requestId, AgentUpdateRequest request, CancellationToken ct)
    {
        Ack Refuse(string reason)
        {
            logger.LogWarning("Update to {Version} requested in PNMT by {By}: refused: {Reason}", request.Version, request.By, reason);
            return new Ack(requestId, false, reason);
        }
        if (RemoteRefusals.Update(Rights, platform) is { } refusal)
        {
            return Refuse(refusal);
        }
        var now = time.GetUtcNow();
        if (files.ReadRequest() is { } running && now - running.RequestedAt < Lost)
        {
            return running.RequestId == request.RequestId ? new Ack(requestId, true)
                : Refuse($"An update to {running.To} is running already, asked for by {running.By} at {running.RequestedAt:yyyy-MM-dd HH:mm} UTC.");
        }
        if (request.Version == version)
        {
            return Refuse($"This agent runs {version} already.");
        }
        UpdateOffer offered;
        try
        {
            offered = await offer(ct);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            return Refuse($"PNMT's offer can't be read: {e.Message}");
        }
        if (offered.Version != request.Version)
        {
            return Refuse($"PNMT offers {offered.Version} to {platform} agents now, not {request.Version}: the request is out of date.");
        }
        if (offered.Asset is null)
        {
            return Refuse($"PNMT {offered.Version} has no {offered.AssetName} (yet): its Versions tab says why.");
        }
        var kept = new RemoteUpdateRequestFile(request.RequestId, version, request.Version, Cut(request.By, 200), now);
        files.WriteRequest(kept);
        if (launcher.Start(request.RequestId) is { } failed)
        {
            files.DeleteRequest();
            return Refuse($"The update could not start: {failed}");
        }
        logger.LogWarning("Updating to {Version}, as PNMT asked (by {By}): the updater runs outside the service and restarts it", request.Version, kept.By);
        systemLog($"Updating from {version} to {request.Version}, as PNMT asked (by {kept.By}).", false);
        return new Ack(requestId, true);
    }

    private static string Key(AgentLastUpdate? last) => last is null ? "" : $"{last.RequestId}:{last.Outcome}";

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
