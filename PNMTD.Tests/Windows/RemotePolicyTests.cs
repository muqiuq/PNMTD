using Microsoft.Extensions.Logging.Abstractions;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Core.Rights;

namespace PNMTD.Tests.Windows;

/// <summary>
/// The Windows agent's <c>state\remote-policy.json</c> (docs/fix-run1-plan.md §7.2, §8.1, §13 step 6): missing, everything off; the Remote
/// tab's reboots and updates; a time or day that can't be read turns reboots off; broken JSON is refused; <see cref="WindowsRights"/> reads
/// it and raises its version when it changes, so the service reconnects with a new hello. In the shared core, so it runs here.
/// </summary>
[TestClass]
public sealed class RemotePolicyTests
{
    private static string File()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pnmt-remote-policy-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return RemotePolicy.PathIn(folder);
    }

    [TestMethod]
    public void NoFileAllowsNothingAndTheRemoteTabsSettingsAreRead()
    {
        var none = RemotePolicy.Read(File());
        Assert.AreEqual(AgentRights.FromDefaults, none.Source);
        Assert.IsFalse(none.Reboot.Allowed, "§7.1: off by default on Windows.");
        Assert.IsFalse(none.RemoteUpdate.Allowed);
        Assert.IsFalse(none.Scripts.Enabled, "Scripts keep their own policy: off here.");
        Assert.AreEqual("reboots off; updates from PNMT off", none.DescribeRemote());

        var plan = RemotePolicy.Parse("""{ "reboot": { "allowed": true, "anytime": false, "at": ["04:00", "22:30"], "days": ["sat", "sun"] }, "update": { "allowed": true } }""");
        Assert.AreEqual(AgentRights.FromPolicy, plan.Source);
        Assert.IsTrue(plan.Reboot.Allowed);
        Assert.AreEqual("reboots at 04:00 and 22:30 on sat and sun", plan.Reboot.Describe());
        Assert.IsTrue(plan.RemoteUpdate.Allowed);
        Assert.IsNull(RemoteRefusals.Reboot(plan, AgentPlatform.Windows));
        Assert.IsNull(RemoteRefusals.Update(plan, AgentPlatform.Windows));
        var summary = plan.Summary();
        Assert.AreEqual("remote-policy.json", summary.Source);
        CollectionAssert.AreEqual(new[] { "04:00", "22:30" }, summary.Reboot!.At.ToArray());
        Assert.IsTrue(summary.RemoteUpdate!.Allowed);
        Assert.IsFalse(summary.Scripts);

        Assert.IsTrue(RemotePolicy.Parse("""{ "reboot": { "allowed": true, "anytime": true } }""").Reboot is { Allowed: true, Anytime: true });
        Assert.IsFalse(RemotePolicy.Parse("""{ "update": { "allowed": true } }""").Reboot.Allowed, "A part missing is off.");
    }

    [TestMethod]
    public void AWrongTimeOrDayTurnsRebootsOffAndBrokenJsonIsRefused()
    {
        var wrong = RemotePolicy.Parse("""{ "reboot": { "allowed": true, "at": ["4 o'clock"] } }""");
        Assert.IsFalse(wrong.Reboot.Allowed);
        StringAssert.StartsWith(wrong.Warnings.Single(), "reboot.at: \"4 o'clock\" is not a time");
        var day = RemotePolicy.Parse("""{ "reboot": { "allowed": true, "at": ["04:00"], "days": ["caturday"] } }""");
        Assert.IsFalse(day.Reboot.Allowed);
        var noTime = RemotePolicy.Parse("""{ "reboot": { "allowed": true, "at": [] } }""");
        Assert.AreEqual("Not allowed on this server: the PNMT Sensor window's Remote tab lists no time for reboots.", RemoteRefusals.Reboot(noTime, AgentPlatform.Windows));

        var broken = RemotePolicy.Parse("{ \"reboot\": ");
        Assert.AreEqual(AgentRights.Refused, broken.Source);
        Assert.IsFalse(broken.Reboot.Allowed);
        Assert.IsFalse(broken.RemoteUpdate.Allowed);
        StringAssert.StartsWith(RemoteRefusals.Update(broken, AgentPlatform.Windows), "Not allowed on this server: remote-policy.json can't be read");
    }

    [TestMethod]
    public void WindowsRightsNoticesAChangeAndOnlyAChange()
    {
        var path = File();
        var rights = new WindowsRights(path, NullLogger<WindowsRights>.Instance);
        Assert.IsFalse(rights.Current.Reboot.Allowed);
        Assert.AreEqual(0, rights.Version);
        rights.Reload();
        Assert.AreEqual(0, rights.Version, "Nothing changed.");

        var policy = RemotePolicy.Off with { Reboot = new RemotePolicy.RebootPolicy(true, false, ["03:30"], []), Update = new RemotePolicy.UpdatePolicy(true) };
        System.IO.File.WriteAllText(path, AgentJson.Serialize(policy));
        Assert.AreEqual(policy, RemotePolicy.Load(path) with { Reboot = RemotePolicy.Load(path).Reboot with { At = policy.Reboot.At, Days = policy.Reboot.Days } });
        rights.Reload();
        Assert.AreEqual(1, rights.Version, "A change: the service reconnects, so the hello carries it.");
        Assert.IsTrue(rights.Current.Reboot.Allowed);
        CollectionAssert.AreEqual(new[] { new TimeOnly(3, 30) }, rights.Current.Reboot.At.ToArray());
        Assert.IsTrue(rights.Current.RemoteUpdate.Allowed);
        System.IO.File.WriteAllText(path, AgentJson.Serialize(policy) + "\n");
        rights.Reload();
        Assert.AreEqual(1, rights.Version, "The same rights in another text: no change.");
        System.IO.File.Delete(path);
        rights.Reload();
        Assert.AreEqual(2, rights.Version);
        Assert.IsFalse(rights.Current.RemoteUpdate.Allowed, "Gone: the defaults, off.");
    }
}
