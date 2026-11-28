using System.Text.Json;
using PNMTD.Lib.Agent;

namespace PNMTD.Agents;

/// <summary>
/// What a server's own configuration allows PNMT (docs/linux-sensor-plan.md §4.6), as its hello announces it
/// (<see cref="AgentRightsSummary"/>): bounded, kept on the agent row, and worded for the agent log as the agent words it
/// ("key removal allowed for deploy, www; scripts off"). A refused config.yaml grants nothing, and its heartbeats write 461.
/// </summary>
public static class ServerRights
{
    /// <summary><see cref="AgentRightsSummary.Source"/> of a file that grants nothing: unsafe or broken.</summary>
    public const string Refused = "refused";

    public static AgentRightsSummary? Read(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            return AgentJson.Deserialize<AgentRightsSummary>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsRefused(AgentRightsSummary? rights) => rights is not null && string.Equals(rights.Source, Refused, StringComparison.OrdinalIgnoreCase);

    /// <summary>The hello's summary, its texts and lists capped, as it is stored.</summary>
    public static AgentRightsSummary Bounded(AgentRightsSummary rights)
    {
        static IReadOnlyList<string> List(IReadOnlyList<string>? values, int max = 50) =>
            (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Take(max).Select(v => Cuts.Cut(v.Trim(), 200)).ToList();
        return new AgentRightsSummary(Cuts.Cut(rights.Source ?? "", 20), Cuts.CutOrNull(rights.Problem, 500), rights.KeyRemoval, List(rights.KeyRemovalUsers),
            Math.Max(0, rights.ProtectedKeys), List(rights.WritablePaths), rights.Scripts, List(rights.ScriptRunAs), Math.Max(0, rights.AllowedScriptHashes),
            Math.Clamp(rights.MaxScriptTimeoutMinutes, 0, 24 * 60), rights.SudoCommands, rights.CronCommands,
            rights.Warnings is { Count: > 0 } warnings ? List(warnings, 20) : null, rights.OsUpdates,
            // docs/fix-run1-plan.md §7.2: only times and days PNMT can read.
            rights.Reboot is { } reboot
                ? new RebootRightsSummary(reboot.Allowed, reboot.Anytime, List(reboot.At, 24).Where(t => LocalSchedule.TryParseTime(t, out _)).ToList(),
                    List(reboot.Days, 7).Where(d => LocalSchedule.ParseDay(d) is not null).ToList())
                : null,
            rights.RemoteUpdate);
    }

    /// <summary>
    /// "; reboots at 04:00, every day; updates from PNMT off" (docs/fix-run1-plan.md §7, §8), as the agent words it; nothing from an
    /// older agent.
    /// </summary>
    private static string Remote(AgentRightsSummary rights)
    {
        var reboot = rights.Reboot is not { } r ? null
            : !r.Allowed ? "reboots off"
            : r.Anytime ? "reboots at any time"
            : $"reboots {LocalSchedule.Describe(r.At.Select(t => LocalSchedule.TryParseTime(t, out var time) ? time : default).ToList(), r.Days.Select(d => LocalSchedule.ParseDay(d) ?? default).ToList())}";
        var update = rights.RemoteUpdate is not { } u ? null : u.Allowed ? "updates from PNMT allowed" : "updates from PNMT off";
        return string.Concat(new[] { reboot, update }.Where(p => p is not null).Select(p => "; " + p));
    }

    /// <summary>"; OS updates: update, upgrade and full upgrade allowed" (docs/linux-os-updates-plan.md §3), as the agent words it; nothing from an older agent.</summary>
    private static string OsUpdates(OsUpdatesRightsSummary? os)
    {
        if (os is null)
        {
            return "";
        }
        var allowed = new List<string>();
        if (os.Update)
        {
            allowed.Add("update");
        }
        if (os.Upgrade)
        {
            allowed.Add("upgrade");
        }
        if (os.FullUpgrade)
        {
            allowed.Add("full upgrade");
        }
        var runs = allowed.Count == 0 ? "OS updates off"
            : $"OS updates: {(allowed.Count == 1 ? allowed[0] : string.Join(", ", allowed[..^1]) + " and " + allowed[^1])} allowed";
        return "; " + (os.Changelogs || allowed.Count == 0 ? runs : runs + ", no changelogs");
    }

    /// <summary>
    /// One line, as the agent's own log and <c>pnmt-agent config check</c> say it: "key removal allowed for deploy, www (2 protected
    /// keys); scripts off"; a refused file: "config.yaml refused (not owned by root): everything off".
    /// </summary>
    public static string Describe(AgentRightsSummary rights, AgentPlatform platform = AgentPlatform.Linux)
    {
        if (platform == AgentPlatform.Windows)
        {
            // docs/fix-run1-plan.md §7.2: remote-policy.json, the window's Remote tab; scripts keep their own policy.
            return IsRefused(rights) ? $"remote-policy.json refused{(rights.Problem is { } p ? $" ({p})" : "")}: reboots and updates from PNMT off"
                : Remote(rights).TrimStart(';', ' ') + (string.Equals(rights.Source, "defaults", StringComparison.OrdinalIgnoreCase) ? " (nothing set in the Remote tab: the defaults)" : "");
        }
        if (IsRefused(rights))
        {
            return $"config.yaml refused{(rights.Problem is { } problem ? $" ({problem})" : "")}: everything off";
        }
        var keys = !rights.KeyRemoval ? "key removal off"
            : $"key removal allowed for {(rights.KeyRemovalUsers.Count == 0 ? "every account" : string.Join(", ", rights.KeyRemovalUsers))}"
              + (rights.ProtectedKeys > 0 ? $" ({rights.ProtectedKeys} protected keys)" : "");
        var scripts = !rights.Scripts ? "scripts off"
            : $"scripts as {(rights.ScriptRunAs.Count == 0 ? "no account" : string.Join(", ", rights.ScriptRunAs))}"
              + (rights.AllowedScriptHashes > 0 ? $", only {rights.AllowedScriptHashes} allowed scripts" : ", any script of PNMT's library")
              + $", at most {rights.MaxScriptTimeoutMinutes} min";
        var collect = new List<string>();
        if (rights.SudoCommands)
        {
            collect.Add("sudo's command lines");
        }
        if (rights.CronCommands)
        {
            collect.Add("crontab lines in full");
        }
        var defaults = string.Equals(rights.Source, "defaults", StringComparison.OrdinalIgnoreCase) ? " (no config.yaml: the defaults)" : "";
        return $"{keys}; {scripts}" + (collect.Count > 0 ? $"; collects {string.Join(" and ", collect)}" : "") + OsUpdates(rights.OsUpdates) + Remote(rights) + defaults;
    }
}
