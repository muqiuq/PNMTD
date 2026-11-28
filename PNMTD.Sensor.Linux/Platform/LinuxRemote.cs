using PNMTD.Sensor.Core.Collectors;
using PNMTD.Sensor.Core.Reboot;
using PNMTD.Sensor.Core.Update;

namespace PNMTD.Sensor.Linux.Platform;

/// <summary>
/// Linux's reboot (docs/fix-run1-plan.md §7.2): <c>shutdown -r +1 "PNMT: reboot requested by …"</c>, which logind schedules and announces
/// to logged-in users; <c>shutdown -c</c> cancels it. From the service as from a root shell: the unit's <c>NoNewPrivileges</c> and
/// <c>ProtectSystem=full</c> don't stop it (shutdown asks systemd over D-Bus). The boot time is /proc/stat's.
/// </summary>
internal sealed class LinuxRebooter : IRebooter
{
    public DateTimeOffset BootTime() => LinuxFacts.BootTime();

    public string? Reboot(string message) => Run(["-r", "+1", message]);

    public string? Cancel() => Run(["-c"]);

    private static string? Run(IReadOnlyList<string> arguments)
    {
        try
        {
            var result = Tool.Run("shutdown", arguments, TimeSpan.FromSeconds(30));
            return result.Ok ? null : $"shutdown {arguments[0]} failed: {result.Reason}";
        }
        catch (Exception e) when (e is NotAvailableException or TimeoutException)
        {
            return $"shutdown can't run: {e.Message}";
        }
    }
}

/// <summary>
/// Linux's updater outside the service (docs/fix-run1-plan.md §8.2): a transient unit, <c>systemd-run --unit pnmt-agent-update-&lt;id&gt;
/// --collect pnmt-agent update --request &lt;id&gt;</c>, started by PID 1 as apt's runs are (docs/linux-os-updates-plan.md §4.3): outside the
/// agent's sandbox, so it can replace <c>/usr/local/sbin/pnmt-agent</c>, and independent of the service it stops. Its output is in the
/// journal (<c>journalctl -u pnmt-agent-update-&lt;id&gt;</c>).
/// </summary>
internal sealed class SystemdUpdateLauncher : IUpdateLauncher
{
    public static string Unit(Guid requestId) => $"pnmt-agent-update-{requestId:N}";

    public string? Start(Guid requestId)
    {
        if (!Tool.Exists("systemd-run"))
        {
            return "systemd-run is not installed: the update runs in a transient systemd unit.";
        }
        try
        {
            var result = Tool.Run("systemd-run", [$"--unit={Unit(requestId)}", "--description=PNMT: agent update PNMT asked for", "--collect", "--quiet",
                "-p", "Nice=10", AgentInfo.Program, "update", "--request", requestId.ToString()], TimeSpan.FromSeconds(30));
            return result.Ok ? null
                : result.Reason.Contains("Failed to connect to bus", StringComparison.Ordinal) ? "systemd-run talks to systemd over D-Bus: apt install dbus."
                : $"systemd-run failed: {result.Reason}";
        }
        catch (Exception e) when (e is NotAvailableException or TimeoutException)
        {
            return $"systemd-run can't run: {e.Message}";
        }
    }

    public bool? Running(Guid requestId)
    {
        try
        {
            return Tool.Run("systemctl", ["is-active", "--quiet", Unit(requestId)], TimeSpan.FromSeconds(15)).Ok;
        }
        catch (Exception e) when (e is NotAvailableException or TimeoutException)
        {
            return null;
        }
    }
}
