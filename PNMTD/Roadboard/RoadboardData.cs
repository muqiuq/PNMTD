using System.Security.Claims;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Availability;
using PNMTD.Boards;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Services.Domain;
using PNMTD.Zabbix;

namespace PNMTD.Roadboard;

/// <summary>
/// Page 1's data (docs/roadboard-plan.md §7.2): built once for everybody every 10 s from the boards' own sources, then cut per request to
/// the elements the person may see. Numbers only: no sensor, host, problem or ticket is ever named.
/// </summary>
public sealed class RoadboardData(BoardData boards, RoadboardRuntime runtime, RoadboardStatusService status, AvailabilityService availability,
    PNMTD.Services.Domain.DashboardCache dashboards, Cookie.CookieService cookie, Microsoft.Extensions.Options.IOptionsMonitor<Cookie.CookieOptions> cookieOptions,
    BoardMessageService messages)
{
    private sealed record Built(IReadOnlyList<RoadElementData> Elements);

    /// <summary>The view for a device: the configuration's enabled elements, in order, that its person may see.</summary>
    public async Task<RoadView> ViewAsync(RoadboardAccess.Grant grant, string title, RoadLockInfo lockInfo, int revision, CancellationToken ct)
    {
        var config = grant.Config;
        var built = await runtime.DataAsync($"{revision}:{config.People}", () => BuildAsync(config, CancellationToken.None));
        var inPlan = await availability.InPlanAsync(grant.Principal, ct);
        var elements = await PersonalAsync(Cut(built.Elements, config, grant.Rights, inPlan), grant.Principal, ct);
        var mayPlan = grant.Rights.Has(Area.Availability, Level.View) || inPlan;
        return new RoadView(title, grant.User.DisplayName, grant.User.ShortCode ?? grant.User.Username, new RoadDeviceInfo(grant.Device.Id, grant.Device.Name), elements,
            config.Plan.Enabled && mayPlan, config.Plan.Enabled && config.Plan.Edit && inPlan, config.RefreshSeconds, config.OfflineDays,
            config.DevicesConnectDevices, Clock.UtcNow, Clock.TimeZone.Id, ServerInfo.Version, lockInfo, await MessagingAsync(config, grant.Rights, ct));
    }

    /// <summary>
    /// What this person may send to boards from the phone (§8.4): the roadboard allows it, the person holds <i>Boards: Message</i>, and of the
    /// boards chosen, those on and showing messages.
    /// </summary>
    public async Task<RoadMessaging?> MessagingAsync(RoadConfig config, UserRights rights, CancellationToken ct)
    {
        var m = config.BoardMessages;
        if (m is not { Enabled: true } || !rights.Has(Area.Boards, Level.Message) || m.Kinds.Count == 0)
        {
            return null;
        }
        var targets = (await messages.TargetsAsync(ct)).Where(t => m.BoardIds.Contains(t.Id) && t.Enabled && t.ShowsMessages)
            .Select(t => new RoadBoardOption(t.Id, t.Name)).ToList();
        return targets.Count == 0 ? null : new RoadMessaging(targets, m.Kinds, Math.Min(m.MaxMinutes, messages.MaxSeconds / 60));
    }

    /// <summary>
    /// Cookie's and Seraph's words for this person (§7.1): read per request, since Cookie's status says less to whom may not see every case
    /// behind it. Without Cookie, the element goes.
    /// </summary>
    private async Task<List<RoadElementData>> PersonalAsync(List<RoadElementData> elements, ClaimsPrincipal user, CancellationToken ct)
    {
        var at = elements.FindIndex(e => e.Type == RoadElementType.Cookie);
        if (at < 0)
        {
            return elements;
        }
        if (!cookieOptions.CurrentValue.Enabled)
        {
            elements.RemoveAt(at);
            return elements;
        }
        try
        {
            var s = await cookie.StatusAsync(user, ct);
            elements[at] = elements[at] with
            {
                Coffee = new RoadCoffee(s.CookieSays?.Text, s.SeraphSays?.Text, s.Overall.State.ToString(), Text.Trimmed(s.Overall.Reason)),
                AsOf = s.Overall.At,
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            elements[at] = elements[at] with { State = BoardDataState.Unavailable, Message = "Cookie's status can't be read." };
        }
        return elements;
    }

    /// <summary>A draft configuration's view, for the admin's preview (§12.1), as the editor would see it on a phone.</summary>
    public async Task<IReadOnlyList<RoadElementData>> PreviewAsync(RoadConfig config, UserRights rights, ClaimsPrincipal user, CancellationToken ct)
    {
        var built = await BuildAsync(config, ct);
        return await PersonalAsync(Cut(built.Elements, config, RoadboardRights.For(rights), await availability.InPlanAsync(user, ct)), user, ct);
    }

    /// <summary>The enabled elements in order, without those whose right the person lacks; the status line only when set (§7.1).</summary>
    private static List<RoadElementData> Cut(IReadOnlyList<RoadElementData> all, RoadConfig config, UserRights rights, bool inPlan) =>
        config.Elements.Where(e => e.Enabled)
            .Where(e => RoadboardConfig.Of(e.Type).Right is not { } right || rights.Has(right.Area, right.Level)
                || (e.Type == RoadElementType.OnDuty && inPlan))
            .Select(e => all.FirstOrDefault(d => d.Id == e.Id))
            .Where(d => d is not null && d.State != BoardDataState.NotConfigured && (d.Type != RoadElementType.StatusLine || d.Status?.Text is not null)
                && (d.Type != RoadElementType.Text || !string.IsNullOrWhiteSpace(d.Markdown)))
            .Select(d => d!).ToList();

    private async Task<Built> BuildAsync(RoadConfig config, CancellationToken ct)
    {
        var list = new List<RoadElementData>();
        var problems = new Dictionary<Importance, (int Failing, int FailingHosts, int Warning, int WarningHosts, DateTime AsOf)>();
        foreach (var e in config.Elements.Where(e => e.Enabled))
        {
            var title = e.Title ?? RoadboardConfig.Of(e.Type).Label;
            var s = e.Settings;
            switch (e.Type)
            {
                case RoadElementType.StatusLine:
                    list.Add(new RoadElementData(e.Id, e.Type, title, BoardDataState.Ok, Status: await status.CurrentAsync(ct)));
                    break;
                case RoadElementType.Errors:
                case RoadElementType.Warnings:
                    var importance = s.Importance ?? Importance.Low;
                    if (!problems.TryGetValue(importance, out var p))
                    {
                        problems[importance] = p = await boards.ProblemCountsAsync(s.Importance, ct);
                    }
                    var count = e.Type == RoadElementType.Errors ? new RoadCount(p.Failing, p.FailingHosts, s.CountBy)
                        : new RoadCount(p.Warning, p.WarningHosts, s.CountBy);
                    list.Add(new RoadElementData(e.Id, e.Type, title, BoardDataState.Ok, AsOf: p.AsOf, Count: count));
                    break;
                case RoadElementType.Zabbix:
                    var zabbix = (await boards.ElementsAsync([Board(e.Id, BoardElementType.ZabbixCount,
                        new BoardElementSettings(Severity: s.Severity ?? ZabbixSeverity.Average, Groups: s.Groups, Suppressed: s.Suppressed))],
                        config.People, ct))[0];
                    list.Add(new RoadElementData(e.Id, e.Type, title, zabbix.State, zabbix.Message, zabbix.AsOf, Zabbix: zabbix.Zabbix));
                    break;
                case RoadElementType.Redmine:
                    list.Add(await RedmineAsync(e, title, config, ct));
                    break;
                case RoadElementType.OnDuty:
                    var duty = (await boards.ElementsAsync([Board(e.Id, BoardElementType.OnDuty, new BoardElementSettings(Deputies: 1, Role: true))],
                        config.People, ct))[0];
                    list.Add(new RoadElementData(e.Id, e.Type, title, duty.State, duty.Message, duty.AsOf, OnDuty: duty.OnDuty));
                    break;
                case RoadElementType.Problems:
                    list.Add(await ProblemsAsync(e, title));
                    break;
                case RoadElementType.Cookie:
                    // Filled per person (PersonalAsync).
                    list.Add(new RoadElementData(e.Id, e.Type, title, BoardDataState.Ok));
                    break;
                case RoadElementType.Text:
                    list.Add(new RoadElementData(e.Id, e.Type, e.Title ?? "", BoardDataState.Ok, Markdown: s.Text));
                    break;
                case RoadElementType.Uplink:
                    var uplink = (await boards.ElementsAsync([Board(e.Id, BoardElementType.Uplink, new BoardElementSettings())], config.People, ct))[0];
                    list.Add(new RoadElementData(e.Id, e.Type, title, uplink.Uplink is { Configured: false } ? BoardDataState.NotConfigured : uplink.State,
                        uplink.Message, uplink.AsOf, Uplink: uplink.Uplink));
                    break;
            }
        }
        return new Built(list);
    }

    /// <summary>The overview's tiles, in the chosen order, and yesterday's numbers for the two <i>today</i> tiles, from one read of the overview.</summary>
    private async Task<RoadElementData> RedmineAsync(RoadElement e, string title, RoadConfig config, CancellationToken ct)
    {
        var s = e.Settings;
        var tiles = s.RedmineTiles ?? RoadboardConfig.DefaultTiles;
        var data = await boards.ElementsAsync([
            Board(e.Id, BoardElementType.RedmineOverview, new BoardElementSettings(ProjectId: s.ProjectId, RedmineTiles: tiles, RedmineLists: [])),
            Board(e.Id, BoardElementType.RedmineReceived, new BoardElementSettings(ProjectId: s.ProjectId, Yesterday: true)),
            Board(e.Id, BoardElementType.RedmineSolved, new BoardElementSettings(ProjectId: s.ProjectId, Yesterday: true)),
        ], config.People, ct);
        var overview = data[0];
        var result = new RoadElementData(e.Id, e.Type, title, overview.State, overview.Message, overview.AsOf);
        if (overview.Redmine is null)
        {
            return result;
        }
        var labels = new Dictionary<BoardRedmineTile, string>
        {
            [BoardRedmineTile.Unassigned] = "Unassigned", [BoardRedmineTile.ReceivedToday] = "In today", [BoardRedmineTile.SolvedToday] = "Solved today",
        };
        return result with
        {
            Tiles = overview.Redmine.Tiles.Select(t => new RoadTile(t.Tile, labels.GetValueOrDefault(t.Tile) ?? t.Label, t.Value, t.Tone,
                t.Tile == BoardRedmineTile.ReceivedToday ? data[1].Number?.Yesterday : t.Tile == BoardRedmineTile.SolvedToday ? data[2].Number?.Yesterday : null))
                .ToList(),
        };
    }

    private static BoardElement Board(string id, BoardElementType type, BoardElementSettings settings) => new(id, type, null, true, null, settings);

    /// <summary>
    /// The hosts with errors, as the dashboard lists them (§7.1): failing sensors first, then those in warning (unless left out); at most
    /// <c>rows</c> hosts; messages only when the element shows them.
    /// </summary>
    private async Task<RoadElementData> ProblemsAsync(RoadElement e, string title)
    {
        var s = e.Settings;
        var dashboard = await dashboards.GetAsync();
        var hosts = dashboard.Problems
            .Select(h => new RoadProblemHost(h.Name, h.Sensors
                .Where(x => x.State == SensorState.Failing || (s.Warnings && x.State == SensorState.Warning))
                .Select(x => new RoadProblemSensor(x.Name, x.State == SensorState.Failing ? "Failing" : "Warning", x.FailingSince,
                    s.Messages && !string.IsNullOrWhiteSpace(x.Message) ? (x.Message.Length > 300 ? x.Message[..300] + "…" : x.Message) : null))
                .ToList()))
            .Where(h => h.Sensors.Count > 0)
            .Take(s.Rows ?? 10)
            .ToList();
        return new RoadElementData(e.Id, e.Type, title, BoardDataState.Ok, AsOf: dashboard.GeneratedAt, Hosts: hosts);
    }
}
