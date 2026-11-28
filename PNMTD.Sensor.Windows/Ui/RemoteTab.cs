using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Core.Reboot;
using PNMTD.Sensor.Core.Rights;
using PNMTD.Sensor.Core.Update;
using PNMTD.Sensor.Windows.Service;

namespace PNMTD.Sensor.Windows.Ui;

/// <summary>
/// Remote (docs/fix-run1-plan.md §9.3): what this computer allows PNMT beyond scripts, in <c>state\remote-policy.json</c>. Reboots from
/// PNMT: allowed or not, only at these local times and days or at any time with a minute's notice, and the reboot PNMT asked for with
/// Cancel. Updates from PNMT: allowed or not, and how the last one ended. Each card saves its own part; the service notices the file
/// and reconnects, so PNMT learns it at once; it doesn't restart.
/// </summary>
internal sealed class RemoteTab : UserControl
{
    private static readonly string[] DayLabels = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    private readonly ILogger logger;
    private readonly CheckBox allowReboot;
    private readonly RadioButton onlyAt;
    private readonly TextBox times;
    private readonly CheckBox[] days;
    private readonly RadioButton anytime;
    private readonly Label pending;
    private readonly Button cancel;
    private readonly Label rebootNote;
    private readonly CheckBox allowUpdate;
    private readonly Label lastUpdate;
    private readonly Label updateNote;
    private readonly System.Windows.Forms.Timer timer;
    private string pendingShown = "";

    public RemoteTab(ILogger logger)
    {
        this.logger = logger;
        Dock = DockStyle.Fill;
        BackColor = Theme.Page;
        var (page, stack) = Kit.Page();

        // --- reboots ---------------------------------------------------------------------------------------------------------
        var reboots = new Card("Reboots from PNMT");
        allowReboot = reboots.Add(new CheckBox { Text = "Allow PNMT to reboot this computer", AutoSize = true, Font = Theme.Strong, Margin = Theme.P(0, 2, 0, 6) });
        onlyAt = reboots.Add(new RadioButton { Text = "Only at these times (local time, HH:mm, separated by commas):", AutoSize = true, Margin = Theme.P(18, 2, 0, 2) });
        times = Kit.Input("04:00");
        times.Anchor = AnchorStyles.Left;
        times.Width = Theme.S(220);
        times.Margin = Theme.P(36, 2, 0, 4);
        reboots.Add(times);
        days = DayLabels.Select(d => new CheckBox { Text = d, AutoSize = true, Margin = Theme.P(0, 2, 10, 2) }).ToArray();
        var dayRow = Kit.Row([.. days, Kit.Muted("none: every day")]);
        dayRow.Margin = Theme.P(36, 0, 0, 6);
        reboots.Add(dayRow);
        anytime = reboots.Add(new RadioButton { Text = "At any time, with a minute's notice", AutoSize = true, Margin = Theme.P(18, 2, 0, 6) });
        pending = Kit.Label("");
        cancel = Kit.Button("Cancel the reboot", ButtonKind.Secondary, (s, _) => CancelReboot((Control)s!));
        reboots.Add(Kit.Row(pending, cancel));
        rebootNote = Kit.Muted("");
        reboots.Add(Kit.Row(Kit.Button("Save", ButtonKind.Primary, (s, _) => SaveReboots((Control)s!)), rebootNote));
        reboots.Add(Kit.Muted("PNMT asks; this computer decides. A reboot PNMT asks for waits for the next of these times, and one missed by more than an " +
            "hour (the computer was off) waits for the next one. Logged-on users get a minute's notice. pnmt-sensor.exe config reboot sets the same."));
        EventHandler changed = (_, _) => UpdateFields();
        allowReboot.CheckedChanged += changed;
        onlyAt.CheckedChanged += changed;
        Kit.Add(stack, reboots);

        // --- updates ---------------------------------------------------------------------------------------------------------
        var updates = new Card("Updates from PNMT");
        allowUpdate = updates.Add(new CheckBox { Text = "Allow PNMT to update this agent", AutoSize = true, Font = Theme.Strong, Margin = Theme.P(0, 2, 0, 6) });
        updates.Add(Kit.Muted("Signed with PNMT's key from the join, and rolled back if it doesn't run within 30 seconds."));
        lastUpdate = updates.Add(Kit.Label(""));
        updateNote = Kit.Muted("");
        updates.Add(Kit.Row(Kit.Button("Save", ButtonKind.Primary, (s, _) => SaveUpdates((Control)s!)), updateNote));
        Kit.Add(stack, updates);

        Controls.Add(page);
        LoadPolicy();
        ShowState();
        timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += (_, _) => ShowState();
        timer.Start();
    }

    private static string PolicyPath => RemotePolicy.PathIn(AgentInfo.StateFolder);

    private void LoadPolicy()
    {
        var policy = RemotePolicy.Load(PolicyPath);
        allowReboot.Checked = policy.Reboot.Allowed;
        anytime.Checked = policy.Reboot.Anytime;
        onlyAt.Checked = !policy.Reboot.Anytime;
        times.Text = string.Join(", ", policy.Reboot.At ?? ["04:00"]);
        var on = (policy.Reboot.Days ?? []).Select(LocalSchedule.ParseDay).OfType<DayOfWeek>().ToHashSet();
        for (var i = 0; i < days.Length; i++)
        {
            days[i].Checked = on.Contains(LocalSchedule.Week[i]);
        }
        allowUpdate.Checked = policy.Update.Allowed;
        UpdateFields();
    }

    private void UpdateFields()
    {
        onlyAt.Enabled = anytime.Enabled = allowReboot.Checked;
        times.Enabled = allowReboot.Checked && onlyAt.Checked;
        foreach (var day in days)
        {
            day.Enabled = times.Enabled;
        }
    }

    /// <summary>The reboot PNMT asked for and the last update, from the state folder: only labels change, never what is being typed.</summary>
    private void ShowState()
    {
        var waiting = new RebootStore(AgentInfo.StateFolder).Read();
        var shown = waiting is null ? "" : $"{waiting.RequestId}{waiting.At}{waiting.StartedAt}";
        if (shown != pendingShown)
        {
            pendingShown = shown;
            Kit.SetText(pending, waiting is null ? "No reboot is pending."
                : $"Pending: {waiting.At.LocalDateTime:g}, asked for in PNMT by {waiting.By}{(waiting.Reason is { } reason ? $" ({reason})" : "")}"
                  + (waiting.StartedAt is not null ? "; shutdown is counting down." : "."));
            pending.ForeColor = waiting is null ? Theme.Muted : Theme.Warn;
            cancel.Visible = waiting is not null;
        }
        var last = new RemoteUpdateFiles(AgentInfo.StateFolder).ReadLast();
        Kit.SetText(lastUpdate, last is null ? "PNMT hasn't updated this agent yet."
            : $"The last update PNMT asked for: {last.From} → {last.To}, {last.Outcome switch { AgentUpdateOutcome.Updated => "updated", AgentUpdateOutcome.RolledBack => "rolled back", _ => "failed" }}"
              + $" on {last.At.LocalDateTime:g}{(last.Reason is { } why ? $": {why}" : ".")}");
        lastUpdate.ForeColor = last?.Outcome is null or AgentUpdateOutcome.Updated ? Theme.Muted : Theme.Warn;
    }

    private void SaveReboots(Control button)
    {
        var chosen = LocalSchedule.Week.Where((_, i) => days[i].Checked).Select(LocalSchedule.DayName).ToList();
        if (RebootArguments.Parse(times.Text, null, out var at, out _) is { } wrong && allowReboot.Checked && onlyAt.Checked)
        {
            Kit.SetText(rebootNote, $"Not saved: {wrong}.");
            rebootNote.ForeColor = Theme.Fail;
            return;
        }
        var policy = RemotePolicy.Load(PolicyPath);
        var reboot = new RemotePolicy.RebootPolicy(allowReboot.Checked, anytime.Checked,
            at.Count > 0 ? at.Select(LocalSchedule.Text).ToList() : policy.Reboot.At ?? ["04:00"], chosen);
        Save(policy with { Reboot = reboot }, rebootNote, button, $"Reboots from PNMT: {RemotePolicy.Parse(AgentJson.Serialize(policy with { Reboot = reboot })).Reboot.Describe()}");
    }

    private void SaveUpdates(Control button)
    {
        var policy = RemotePolicy.Load(PolicyPath);
        Save(policy with { Update = new RemotePolicy.UpdatePolicy(allowUpdate.Checked) }, updateNote, button,
            $"Updates from PNMT: {(allowUpdate.Checked ? "allowed" : "off")}");
    }

    private void Save(RemotePolicy policy, Label note, Control button, string what)
    {
        button.Enabled = false;
        try
        {
            policy.Save();
            logger.LogInformation("{What} (the window's Remote tab)", what);
            Program.WriteEventLog($"{RemotePolicy.File} changed in the window: {what}.", EventLogEntryType.Warning);
            Kit.SetText(note, $"{DateTime.Now:T}: saved; the agent tells PNMT.");
            note.ForeColor = Theme.Muted;
        }
        catch (Exception e)
        {
            Dialogs.Error(this, logger, "Saving", e);
        }
        finally
        {
            button.Enabled = true;
        }
    }

    private void CancelReboot(Control button)
    {
        var store = new RebootStore(AgentInfo.StateFolder);
        if (store.Read() is not { } waiting)
        {
            ShowState();
            return;
        }
        if (!Dialogs.Confirm(this, "Cancel the reboot?", $"PNMT asked for it (by {waiting.By}) for {waiting.At.LocalDateTime:g}. PNMT sees the cancellation with the next heartbeat.",
                "Cancel the reboot", warning: false))
        {
            return;
        }
        button.Enabled = false;
        try
        {
            if (waiting.StartedAt is not null && new WindowsRebooter().Cancel() is { } problem)
            {
                throw new InvalidOperationException($"The countdown could not be stopped: {problem}");
            }
            store.Delete();
            logger.LogWarning("The reboot PNMT asked for (by {By}) was cancelled in the window", waiting.By);
            Program.WriteEventLog($"The reboot PNMT asked for (by {waiting.By}) was cancelled on the server.", EventLogEntryType.Warning);
        }
        catch (Exception e)
        {
            Dialogs.Error(this, logger, "Cancelling the reboot", e);
        }
        finally
        {
            button.Enabled = true;
            ShowState();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
        }
        base.Dispose(disposing);
    }
}
