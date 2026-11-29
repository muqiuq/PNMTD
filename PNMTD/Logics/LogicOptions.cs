namespace PNMTD.Logics;

/// <summary>Logic's settings (docs/logic-plan.md §11), section <c>Logic</c>.</summary>
public sealed class LogicOptions
{
    public const string Section = "Logic";

    /// <summary>The task's tick, 2 to 60 seconds.</summary>
    public int IntervalSeconds { get; set; } = 5;

    /// <summary>The notification task wakes the logic task after a hand-over (§6).</summary>
    public bool Nudge { get; set; } = true;

    /// <summary>Hand-overs per run.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Older hand-overs are dropped as <i>too old</i> (§6).</summary>
    public int MaxEventAgeMinutes { get; set; } = 30;

    /// <summary>The rate guard, per logic (§7.4).</summary>
    public int MaxRunsPerHour { get; set; } = 30;

    /// <summary>An open run ends after this, with its end actions (§4.4).</summary>
    public int MaxOpenHours { get; set; } = 24;

    /// <summary>Runs older than this are deleted at night (§7.2).</summary>
    public int KeepRunsDays { get; set; } = 90;

    public int MaxLogics { get; set; } = 200;

    /// <summary>Per logic, end actions included.</summary>
    public int MaxActions { get; set; } = 10;

    /// <summary>The most logics in one chain through <i>pass through</i>, 1 to 5 (§7.4).</summary>
    public int MaxChainDepth { get; set; } = 3;

    /// <summary>Lounge notices an hour, all logics together (§4.7).</summary>
    public int MaxLoungePerHour { get; set; } = 6;

    /// <summary>How long the voices may still take up a notice (§4.7).</summary>
    public int LoungeTakeUpMinutes { get; set; } = 60;

    public int ChainDepth => Math.Clamp(MaxChainDepth, 1, 5);

    public int Interval => Math.Clamp(IntervalSeconds, 2, 60);
}
