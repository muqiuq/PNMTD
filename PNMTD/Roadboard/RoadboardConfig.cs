using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Boards;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Redmine;
using PNMTD.Services.Domain;
using PNMTD.Zabbix;

namespace PNMTD.Roadboard;

/// <summary>An element type (§7.1): its label, what it shows, and the right a person needs to see it on their phone.</summary>
public sealed record RoadTypeInfo(RoadElementType Type, string Label, string Description, (Area Area, Level Level)? Right);

/// <summary>
/// The configuration's document (docs/roadboard-plan.md §6): the default, reading, validating (every range checked, with the field's path for
/// the editor), and a summary of what changed for the audit.
/// </summary>
public static class RoadboardConfig
{
    public const int SchemaVersion = 1;
    public const int MaxTitle = 40;
    public const int MaxTexts = 5;
    public const int MaxText = 8000;

    public static readonly IReadOnlyList<RoadTypeInfo> Types =
    [
        new(RoadElementType.StatusLine, "Status line", "One line for everyone on the road, set by a person or Cookie; nothing when empty", null),
        new(RoadElementType.Errors, "Errors", "The number of failing sensors", (Area.Monitoring, Level.View)),
        new(RoadElementType.Warnings, "Warnings", "The number of sensors in warning", (Area.Monitoring, Level.View)),
        new(RoadElementType.Zabbix, "Zabbix", "The open problems, per severity", (Area.Zabbix, Level.View)),
        new(RoadElementType.Redmine, "Redmine", "Tickets: open, urgent, unassigned, overdue, received and solved today", (Area.Redmine, Level.View)),
        new(RoadElementType.OnDuty, "On duty today", "Who is responsible today, and the fallback", (Area.Availability, Level.View)),
        new(RoadElementType.Uplink, "Uplink", "Whether the uplink is up", (Area.Monitoring, Level.View)),
        new(RoadElementType.Problems, "Hosts with errors", "The hosts and sensors failing or in warning, as on the dashboard",
            (Area.Monitoring, Level.View)),
        new(RoadElementType.Cookie, "Cookie and Seraph", "How things are, in Cookie's and Seraph's words, as on the dashboard", null),
        new(RoadElementType.Text, "Text", "A text written here, in Markdown, across the whole width; there may be several", null),
    ];

    /// <summary>The types that appear once, each in its place; Text may appear up to five times.</summary>
    private static IEnumerable<RoadTypeInfo> Singles => Types.Where(t => t.Type != RoadElementType.Text);

    public static RoadTypeInfo Of(RoadElementType type) => Types.Single(t => t.Type == type);

    public static readonly IReadOnlyList<BoardRedmineTile> DefaultTiles =
        [BoardRedmineTile.Open, BoardRedmineTile.Urgent, BoardRedmineTile.Unassigned, BoardRedmineTile.Overdue, BoardRedmineTile.ReceivedToday,
            BoardRedmineTile.SolvedToday];

    public static readonly JsonSerializerOptions Json = BoardLayouts.Json;

    /// <summary>
    /// A new install's and the upgrade's (§6): switched off, every element in its place; the proposed two (decision 11) and those added
    /// later (hosts with errors, Cookie and Seraph) off; no text; no board messages.
    /// </summary>
    public static RoadConfig Default() => new(SchemaVersion, false, 60, 60, 90, 30, false, RoadLockMode.Optional, BoardPeople.Names,
        Singles.Select(t => new RoadElement(IdOf(t.Type), t.Type,
            t.Type is not (RoadElementType.OnDuty or RoadElementType.Uplink or RoadElementType.Problems or RoadElementType.Cookie), null,
            SettingsOf(t.Type, null))).ToList(),
        new RoadPlanSettings(true, true, 14, 60, 14), RoadBoardMessages.Off);

    /// <summary>A stable id per type: each type appears once.</summary>
    public static string IdOf(RoadElementType type) => type switch
    {
        RoadElementType.StatusLine => "status",
        RoadElementType.Errors => "errors",
        RoadElementType.Warnings => "warnings",
        RoadElementType.Zabbix => "zabbix",
        RoadElementType.Redmine => "redmine",
        RoadElementType.OnDuty => "onduty",
        RoadElementType.Uplink => "uplink",
        RoadElementType.Problems => "problems",
        RoadElementType.Cookie => "cookie",
        _ => "text-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3)),
    };

    /// <summary>The settings a type reads, defaulted; the rest dropped.</summary>
    private static RoadElementSettings SettingsOf(RoadElementType type, RoadElementSettings? s) => type switch
    {
        RoadElementType.Errors or RoadElementType.Warnings => new RoadElementSettings(Importance: s?.Importance, CountBy: s?.CountBy ?? RoadCountBy.Sensors),
        RoadElementType.Zabbix => new RoadElementSettings(Severity: s?.Severity ?? ZabbixSeverity.Average,
            Groups: s?.Groups?.Select(g => g.Trim()).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [],
            Suppressed: s?.Suppressed ?? false),
        RoadElementType.Redmine => new RoadElementSettings(ProjectId: s?.ProjectId, RedmineTiles: s?.RedmineTiles is { } tiles
            ? tiles.Where(t => t != BoardRedmineTile.Stale).Distinct().ToList() : DefaultTiles),
        RoadElementType.Problems => new RoadElementSettings(Warnings: s?.Warnings ?? true, Messages: s?.Messages ?? false,
            Rows: Math.Clamp(s?.Rows ?? 10, 1, 50)),
        RoadElementType.Text => new RoadElementSettings(Text: (s?.Text ?? "").Replace("\0", "")),
        _ => new RoadElementSettings(),
    };

    public static string Write(RoadConfig config) => JsonSerializer.Serialize(config, Json);

    /// <summary>The stored document; one that doesn't read becomes the default, and types a later version added are appended, switched off.</summary>
    public static RoadConfig Read(string? json)
    {
        RoadConfig? config = null;
        try
        {
            config = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RoadConfig>(json, Json);
        }
        catch (JsonException)
        {
        }
        if (config?.Elements is null || config.Plan is null)
        {
            return Default();
        }
        return Complete(config);
    }

    /// <summary>
    /// Every type once, in the stored order, and the texts where they are (each with an id of its own); a type the document lacks is
    /// appended, switched off. Board messages default to off.
    /// </summary>
    private static RoadConfig Complete(RoadConfig config)
    {
        var elements = new List<RoadElement>();
        var ids = new HashSet<string>();
        foreach (var e in config.Elements.Where(e => e is not null && Enum.IsDefined(e.Type)))
        {
            if (e.Type == RoadElementType.Text)
            {
                if (elements.Count(x => x.Type == RoadElementType.Text) >= MaxTexts)
                {
                    continue;
                }
                var id = e.Id is { Length: > 5 and <= 20 } given && given.StartsWith("text-", StringComparison.Ordinal) && !ids.Contains(given)
                    ? given : IdOf(RoadElementType.Text);
                ids.Add(id);
                elements.Add(e with { Id = id, Settings = SettingsOf(e.Type, e.Settings) });
            }
            else if (elements.All(x => x.Type != e.Type))
            {
                elements.Add(e with { Id = IdOf(e.Type), Settings = SettingsOf(e.Type, e.Settings) });
            }
        }
        elements.AddRange(Singles.Where(t => elements.All(e => e.Type != t.Type))
            .Select(t => new RoadElement(IdOf(t.Type), t.Type, false, null, SettingsOf(t.Type, null))));
        var messages = config.BoardMessages ?? RoadBoardMessages.Off;
        messages = messages with
        {
            BoardIds = [.. (messages.BoardIds ?? []).Distinct()],
            Kinds = [.. (messages.Kinds ?? []).Where(Enum.IsDefined).Distinct()],
        };
        return config with { SchemaVersion = SchemaVersion, Elements = elements, BoardMessages = messages };
    }

    /// <summary>A document as saved (§6): every range checked; errors under <c>config.…</c>.</summary>
    public static RoadConfig Validate(RoadConfig? config, ApiValidator v)
    {
        if (config?.Elements is null || config.Plan is null)
        {
            v.Add("config", "The configuration is incomplete.");
            return Default();
        }
        v.Check(config.RefreshSeconds is >= 30 and <= 600, "config.refreshSeconds", "30 to 600 seconds.");
        v.Check(config.LinkMinutes is >= 15 and <= 10080, "config.linkMinutes", "15 minutes to 7 days (10,080 minutes).");
        v.Check(config.UnusedDays is >= 7 and <= 365, "config.unusedDays", "7 to 365 days.");
        v.Check(config.OfflineDays is >= 1 and <= 90, "config.offlineDays", "1 to 90 days.");
        v.Check(Enum.IsDefined(config.Lock), "config.lock", "Optional or required.");
        v.Check(config.People is BoardPeople.Names or BoardPeople.Initials, "config.people", "Names or initials.");
        v.Check(config.Plan.DaysBack is >= 0 and <= 31, "config.plan.daysBack", "0 to 31 days.");
        v.Check(config.Plan.DaysAhead is >= 7 and <= 120, "config.plan.daysAhead", "7 to 120 days.");
        v.Check(config.Plan.PastDays is >= 0 and <= 31, "config.plan.pastDays", "0 to 31 days.");
        var seen = new HashSet<RoadElementType>();
        for (var i = 0; i < config.Elements.Count; i++)
        {
            var e = config.Elements[i];
            var path = $"config.elements[{i}]";
            if (e is null || !Enum.IsDefined(e.Type))
            {
                v.Add($"{path}.type", "Not an element of the roadboard.");
                continue;
            }
            v.Check(e.Type == RoadElementType.Text || seen.Add(e.Type), $"{path}.type", "Each element once.");
            if (e.Type == RoadElementType.Text)
            {
                v.Check((e.Settings?.Text ?? "").Length <= MaxText, $"{path}.settings.text", $"At most {MaxText:N0} characters.");
            }
            if (e.Type == RoadElementType.Problems)
            {
                v.Check(e.Settings?.Rows is null or (>= 1 and <= 50), $"{path}.settings.rows", "1 to 50 hosts.");
            }
            v.Check(e.Title is null || e.Title.Trim().Length <= MaxTitle, $"{path}.title", $"At most {MaxTitle} characters.");
            var s = e.Settings;
            if (e.Type == RoadElementType.Zabbix && s?.Severity is { } severity)
            {
                v.Check(Enum.IsDefined(severity), $"{path}.settings.severity", "Not a severity.");
            }
            if (e.Type == RoadElementType.Redmine)
            {
                v.Check(s?.RedmineTiles is null || s.RedmineTiles.All(t => Enum.IsDefined(t) && t != BoardRedmineTile.Stale), $"{path}.settings.redmineTiles",
                    "Open, urgent, unassigned, overdue, received today, solved today.");
            }
            if (e.Type is RoadElementType.Errors or RoadElementType.Warnings)
            {
                v.Check(s?.Importance is null || Enum.IsDefined(s.Importance.Value), $"{path}.settings.importance", "Not an importance.");
                v.Check(s is null || Enum.IsDefined(s.CountBy), $"{path}.settings.countBy", "Sensors or hosts.");
            }
        }
        v.Check(config.Elements.Count(e => e?.Type == RoadElementType.Text) <= MaxTexts, "config.elements", $"At most {MaxTexts} texts.");
        if (config.BoardMessages is { } m)
        {
            v.Check(m.MaxMinutes is >= 1 and <= 1440, "config.boardMessages.maxMinutes", "1 to 1440 minutes.");
            v.Check(m.BoardIds is { Count: <= 50 }, "config.boardMessages.boardIds", "At most 50 boards.");
            v.Check(m.Kinds is { Count: > 0 } && m.Kinds.All(Enum.IsDefined), "config.boardMessages.kinds", "At least one kind.");
            v.Check(!m.Enabled || m.BoardIds is { Count: > 0 }, "config.boardMessages.boardIds", "Choose at least one board.");
        }
        var clean = config with
        {
            Elements = config.Elements.Where(e => e is not null && Enum.IsDefined(e.Type))
                .Select(e => e with { Title = Text.Trimmed(e.Title) }).ToList(),
        };
        return Complete(clean);
    }

    /// <summary>"Zabbix moved above Errors; Redmine: tiles changed; plan page: editing off": what a save changed, for the audit.</summary>
    public static string Diff(RoadConfig before, RoadConfig after)
    {
        var parts = new List<string>();
        void Flag(bool was, bool now, string what)
        {
            if (was != now)
            {
                parts.Add($"{what} {(now ? "on" : "off")}");
            }
        }
        void Value<T>(T was, T now, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(was, now))
            {
                parts.Add($"{what}: {was} → {now}");
            }
        }
        Flag(before.Enabled, after.Enabled, "the roadboard");
        Value(before.RefreshSeconds, after.RefreshSeconds, "refresh (s)");
        Value(before.LinkMinutes, after.LinkMinutes, "links valid (min)");
        Value(before.UnusedDays, after.UnusedDays, "unused devices removed after (days)");
        Value(before.OfflineDays, after.OfflineDays, "offline data kept (days)");
        Flag(before.DevicesConnectDevices, after.DevicesConnectDevices, "devices connect devices");
        Value(before.Lock, after.Lock, "lock");
        Value(before.People, after.People, "people");
        var order = string.Join(", ", before.Elements.Select(e => Of(e.Type).Label));
        var newOrder = string.Join(", ", after.Elements.Select(e => Of(e.Type).Label));
        if (order != newOrder)
        {
            parts.Add($"order: {newOrder}");
        }
        foreach (var e in after.Elements)
        {
            var old = before.Elements.FirstOrDefault(b => b.Id == e.Id);
            var label = Of(e.Type).Label;
            if (old is null || old.Enabled != e.Enabled)
            {
                parts.Add($"{label} {(e.Enabled ? "on" : "off")}");
            }
            if (old is not null && (old.Title != e.Title || JsonSerializer.Serialize(old.Settings, Json) != JsonSerializer.Serialize(e.Settings, Json)))
            {
                parts.Add($"{label}: settings changed");
            }
        }
        Flag(before.Plan.Enabled, after.Plan.Enabled, "plan page");
        Flag(before.Plan.Edit, after.Plan.Edit, "plan page: editing");
        Flag(before.Plan.Team, after.Plan.Team, "plan: everyone's columns");
        Value(before.Plan.DaysBack, after.Plan.DaysBack, "plan: days back");
        Value(before.Plan.DaysAhead, after.Plan.DaysAhead, "plan: days ahead");
        Value(before.Plan.PastDays, after.Plan.PastDays, "plan: own days editable back");
        foreach (var gone in before.Elements.Where(b => after.Elements.All(a => a.Id != b.Id)))
        {
            parts.Add($"{Of(gone.Type).Label} removed");
        }
        var (mb, ma) = (before.BoardMessages ?? RoadBoardMessages.Off, after.BoardMessages ?? RoadBoardMessages.Off);
        Flag(mb.Enabled, ma.Enabled, "board messages from the roadboard");
        if (!mb.BoardIds.Order().SequenceEqual(ma.BoardIds.Order()) || !mb.Kinds.Order().SequenceEqual(ma.Kinds.Order()) || mb.MaxMinutes != ma.MaxMinutes)
        {
            parts.Add("board messages: boards, kinds or length changed");
        }
        return parts.Count == 0 ? "saved, nothing changed" : string.Join("; ", parts);
    }
}

/// <summary>
/// The configuration in the database (§6, §12.1): read (cached 30 s), saved with its revision, the element catalog, and the address phones
/// use.
/// </summary>
public sealed class RoadboardConfigService(PnmtdDbContext db, RoadboardRuntime runtime, IOptionsMonitor<RoadboardOptions> options, PublicUrls urls,
    IOptionsMonitor<RedmineOptions> redmine, IOptionsMonitor<ZabbixOptions> zabbix, IHttpContextAccessor accessor, BoardMessageService messages,
    IOptionsMonitor<Cookie.CookieOptions> cookie)
{
    public async Task<(RoadConfig Config, int Revision)> CurrentAsync(CancellationToken ct)
    {
        if (runtime.Config() is { } cached)
        {
            return cached;
        }
        var row = await db.RoadboardConfig.AsNoTracking().SingleOrDefaultAsync(c => c.Id == RoadboardConfigEntity.SingletonId, ct);
        var config = RoadboardConfig.Read(row?.Document);
        runtime.RememberConfig(config, row?.Revision ?? 0);
        return (config, row?.Revision ?? 0);
    }

    /// <summary>The address of the roadboard (§5.2): Roadboard__BaseUrl, else PublicBaseUrl, else the admin UI's own.</summary>
    public string BaseUrl => (Text.Trimmed(options.CurrentValue.BaseUrl)?.TrimEnd('/') ?? urls.Base) + RoadboardPaths.Path + "/";

    public async Task<RoadConfigDetail> DetailAsync(CancellationToken ct)
    {
        var row = await db.RoadboardConfig.AsNoTracking().SingleOrDefaultAsync(c => c.Id == RoadboardConfigEntity.SingletonId, ct);
        var boards = (await messages.TargetsAsync(ct)).Select(b => new RoadBoardTarget(b.Id, b.Name, b.Enabled && b.ShowsMessages)).ToList();
        return new RoadConfigDetail(RoadboardConfig.Read(row?.Document), row?.Revision ?? 0, row?.UpdatedAt, row?.UpdatedByName,
            options.CurrentValue.Enabled, options.CurrentValue.Devices, BaseUrl, Catalog(), boards, messages.MaxSeconds / 60);
    }

    public IReadOnlyList<RoadCatalogEntry> Catalog() => RoadboardConfig.Types.Select(t => t.Type switch
    {
        RoadElementType.Redmine when !redmine.CurrentValue.Enabled => new RoadCatalogEntry(t.Type, t.Label, t.Description, false, "Redmine isn't set up in PNMT."),
        RoadElementType.Zabbix when !zabbix.CurrentValue.Enabled => new RoadCatalogEntry(t.Type, t.Label, t.Description, false, "Zabbix isn't set up in PNMT."),
        RoadElementType.Cookie when !cookie.CurrentValue.Enabled => new RoadCatalogEntry(t.Type, t.Label, t.Description, false, "Cookie isn't on (Cookie__Enabled)."),
        _ => new RoadCatalogEntry(t.Type, t.Label, t.Description, true, null),
    }).ToList();

    /// <summary>Saves the whole configuration from the revision it was loaded at: 409 edit_conflict from an older one.</summary>
    public async Task<RoadConfigDetail> SaveAsync(RoadConfigRequest request, CancellationToken ct)
    {
        var v = new ApiValidator();
        var config = RoadboardConfig.Validate(request.Config, v);
        v.ThrowIfInvalid();
        var row = await db.RoadboardConfig.SingleOrDefaultAsync(c => c.Id == RoadboardConfigEntity.SingletonId, ct);
        if (row is null)
        {
            db.RoadboardConfig.Add(row = new RoadboardConfigEntity { Document = RoadboardConfig.Write(RoadboardConfig.Default()) });
        }
        if (row.Revision != request.Revision)
        {
            throw ApiException.EditConflict(row.Revision, row.UpdatedByName, row.UpdatedAt,
                $"{row.UpdatedByName ?? "Someone"} saved the roadboard's configuration since you opened it.");
        }
        var before = RoadboardConfig.Read(row.Document);
        var user = accessor.HttpContext?.User;
        row.Document = RoadboardConfig.Write(config);
        row.Revision++;
        row.UpdatedAt = Clock.UtcNow;
        row.UpdatedBy = user?.UserId();
        row.UpdatedByName = user?.Identity?.Name;
        AuditLog.Target(AuditTarget.Of(AuditTargets.Roadboard, "config", "Roadboard"));
        AuditLog.Summary(RoadboardConfig.Diff(before, config));
        await db.SaveChangesAsync(ct);
        runtime.ForgetConfig();
        return await DetailAsync(ct);
    }
}
