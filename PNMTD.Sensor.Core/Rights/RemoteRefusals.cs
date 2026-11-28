using PNMTD.Lib.Agent;

namespace PNMTD.Sensor.Core.Rights;

/// <summary>
/// Why the machine refuses a reboot or an update PNMT asked for (docs/fix-run1-plan.md §7.2, §8.2), with the line or the window's tab
/// that would allow it, as the agent acks it and the command lines print it. Null: allowed.
/// </summary>
public static class RemoteRefusals
{
    public const string LinuxFile = "/etc/pnmt-agent/config.yaml";

    public const string WindowsTab = "the PNMT Sensor window's Remote tab";

    public static string? Reboot(AgentRights rights, AgentPlatform platform)
    {
        if (Refused(rights, platform) is { } refused)
        {
            return refused;
        }
        var reboot = rights.Reboot;
        if (!reboot.Allowed)
        {
            return platform == AgentPlatform.Linux
                ? $"Not allowed on this server: reboot.allowed is false in {LinuxFile}."
                : $"Not allowed on this server: reboots from PNMT are not allowed in {WindowsTab}.";
        }
        if (!reboot.Anytime && reboot.At.Count == 0)
        {
            return platform == AgentPlatform.Linux
                ? $"Not allowed on this server: reboot.at in {LinuxFile} lists no time (pnmt-agent config reboot at 04:00 sets one)."
                : $"Not allowed on this server: {WindowsTab} lists no time for reboots.";
        }
        return null;
    }

    public static string? Update(AgentRights rights, AgentPlatform platform)
    {
        if (Refused(rights, platform) is { } refused)
        {
            return refused;
        }
        return rights.RemoteUpdate.Allowed ? null
            : platform == AgentPlatform.Linux
                ? $"Not allowed on this server: agent_update.remote is false in {LinuxFile}."
                : $"Not allowed on this server: updates from PNMT are not allowed in {WindowsTab}.";
    }

    private static string? Refused(AgentRights rights, AgentPlatform platform) => rights.Source != AgentRights.Refused ? null
        : platform == AgentPlatform.Linux
            ? $"Not allowed on this server: {LinuxFile} is refused{(rights.Problem is { } p ? $" ({p})" : "")}, so it grants nothing."
            : $"Not allowed on this server: {RemotePolicy.File} can't be read{(rights.Problem is { } q ? $" ({q})" : "")}, so it grants nothing.";
}
