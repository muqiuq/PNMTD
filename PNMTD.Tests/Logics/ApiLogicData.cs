using System.Net;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Boards;
using PNMTD.Data;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The API tests' logics and what they name: hosts and sensors through the API, boards, groups, responsibilities and checklists straight in
/// the database, runs with set states and times; each class deletes what it made (<see cref="DeleteAsync"/>), so no logic of these tests is
/// left on for another class's hand-overs.
/// </summary>
internal sealed class ApiLogicData(TestApp app)
{
    public List<Guid> Logics { get; } = [];
    public List<Guid> Hosts { get; } = [];
    public List<Guid> Boards { get; } = [];
    public List<Guid> Groups { get; } = [];
    public List<Guid> Responsibilities { get; } = [];
    public List<Guid> Checklists { get; } = [];
    public List<Guid> Users { get; } = [];

    /// <summary>Every empty id of a template filled by <paramref name="id"/>, asked for the kind of object it stands for.</summary>
    public static LogicDefinition Fill(LogicDefinition d, Func<LogicReferenceKind, Guid> id)
    {
        Guid F(Guid g, LogicReferenceKind kind) => g == Guid.Empty ? id(kind) : g;
        Guid? N(Guid? g, LogicReferenceKind kind) => g is { } v ? F(v, kind) : null;
        LogicWho? Who(LogicWho? w) => w is null ? null : w with
        {
            Id = N(w.Id, w.Kind switch { LogicWhoKind.Person => LogicReferenceKind.User, LogicWhoKind.Group => LogicReferenceKind.Group, _ => LogicReferenceKind.Responsibility }),
            StandInUserId = N(w.StandInUserId, LogicReferenceKind.User),
            StandInGroupId = N(w.StandInGroupId, LogicReferenceKind.Group),
        };
        LogicAction A(LogicAction a) => a with
        {
            BoardIds = [.. a.BoardIds.Select(b => F(b, LogicReferenceKind.Board))],
            SensorId = N(a.SensorId, LogicReferenceKind.Sensor),
            ChecklistId = N(a.ChecklistId, LogicReferenceKind.Checklist),
            Who = Who(a.Who),
        };
        var scope = d.Trigger.Scope;
        return d with
        {
            Trigger = d.Trigger with
            {
                Scope = scope with
                {
                    SensorIds = [.. scope.SensorIds.Select(s => F(s, LogicReferenceKind.Sensor))],
                    HostIds = [.. scope.HostIds.Select(h => F(h, LogicReferenceKind.Host))],
                    ExcludeSensorIds = [.. scope.ExcludeSensorIds.Select(s => F(s, LogicReferenceKind.Sensor))],
                },
            },
            Conditions = [.. d.Conditions.Select(c => c with { SensorId = N(c.SensorId, LogicReferenceKind.Sensor) })],
            Actions = [.. d.Actions.Select(A)],
            EndActions = [.. d.EndActions.Select(A)],
        };
    }

    public async Task<HostDetail> HostAsync(HttpClient admin)
    {
        var host = await V1.CreateHostAsync(admin, V1.Unique("logic-host"));
        Hosts.Add(host.Id);
        return host;
    }

    public static Task<SensorDetail> SensorAsync(HttpClient admin, Guid hostId, SensorType type = SensorType.SIMPLE) =>
        V1.CreateSensorAsync(admin, hostId, type, V1.Unique("logic-sensor"), interval: type == SensorType.SIMPLE ? 0 : 60);

    public async Task<Guid> BoardAsync(bool enabled = true, bool messages = true, string? name = null)
    {
        await using var db = app.NewDb();
        var layout = BoardLayouts.New(1, false, false);
        var board = new BoardEntity
        {
            Id = Guid.NewGuid(), Name = name ?? V1.Unique("Logic wall"), Enabled = enabled, Layout = BoardLayouts.Write(layout with { Look = layout.Look with { Messages = messages } }),
            TokenHash = Guid.NewGuid().ToString("N"), TokenProtected = "x", TokenHint = "x", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
        };
        board.NormalizedName = BoardService.Normalize(board.Name);
        db.Boards.Add(board);
        await db.SaveChangesAsync();
        Boards.Add(board.Id);
        return board.Id;
    }

    public async Task<Guid> GroupAsync()
    {
        await using var db = app.NewDb();
        var name = V1.Unique("Logic group");
        var group = new GroupEntity { Id = Guid.NewGuid(), Name = name, NormalizedName = name.ToUpperInvariant() };
        db.Groups.Add(group);
        await db.SaveChangesAsync();
        Groups.Add(group.Id);
        return group.Id;
    }

    public async Task<Guid> ResponsibilityAsync()
    {
        await using var db = app.NewDb();
        var name = V1.Unique("Logic duty");
        var r = new ResponsibilityEntity { Id = Guid.NewGuid(), Name = name, NormalizedName = name.ToUpperInvariant(), CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Responsibilities.Add(r);
        await db.SaveChangesAsync();
        Responsibilities.Add(r.Id);
        return r.Id;
    }

    public async Task<Guid> ChecklistAsync(bool archived = false)
    {
        await using var db = app.NewDb();
        var name = V1.Unique("Logic checklist");
        var c = new ChecklistEntity
        {
            Id = Guid.NewGuid(), Name = name, NormalizedName = name.ToUpperInvariant(), CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            ArchivedAt = archived ? DateTime.UtcNow : null,
        };
        db.Checklists.Add(c);
        await db.SaveChangesAsync();
        Checklists.Add(c.Id);
        return c.Id;
    }

    public async Task<Guid> UserAsync(bool active = true)
    {
        await using var db = app.NewDb();
        var name = V1.Unique("logic-user");
        var user = new UserEntity
        {
            Id = Guid.NewGuid(), Username = name, NormalizedUsername = name, DisplayName = $"Logic {name}", PasswordHash = "x", IsActive = active,
            SecurityStamp = PNMTD.Auth.UserAccounts.NewStamp(), CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        Users.Add(user.Id);
        return user.Id;
    }

    /// <summary>A trigger on these sensors and codes, with a Pushover to the day's responsible unless other actions are given.</summary>
    public static LogicDefinition Definition(IReadOnlyList<Guid> sensors, string? codes = null, params LogicAction[] actions) => new()
    {
        Trigger = new LogicTrigger { Scope = new LogicScope { SensorIds = sensors }, Codes = codes },
        Actions = actions.Length == 0 ? [Push()] : actions,
    };

    public static LogicAction Push(LogicWho? who = null) => new() { Kind = LogicActionKind.Pushover, Who = who ?? new LogicWho() };

    public static LogicAction Writes(Guid sensor, int code, bool passThrough = true) =>
        new() { Kind = LogicActionKind.SensorEvent, SensorId = sensor, Code = code, PassThrough = passThrough };

    public static LogicRequest Request(LogicDefinition d, string? name = null, bool enabled = false, LogicMode mode = LogicMode.WhileItLasts,
        DateTime? updatedAt = null, string? description = null) =>
        new(name ?? V1.Unique("Logic"), description, enabled, mode, d, updatedAt);

    public async Task<LogicDetail> CreateAsync(HttpClient client, LogicRequest request)
    {
        using var response = await client.PostJsonAsync("/api/v1/logic", request);
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        var logic = await response.ReadAsync<LogicDetail>();
        Logics.Add(logic.Id);
        return logic;
    }

    /// <summary>A run with a set state and start, as the task would have made it.</summary>
    public async Task<Guid> RunAsync(Guid logicId, Guid sensorId, Guid hostId, LogicRunState state, DateTime startedAt, bool test = false, int code = 471,
        string? message = "on battery", IReadOnlyList<LogicStepResult>? steps = null)
    {
        await using var db = app.NewDb();
        var name = await db.Logics.Where(l => l.Id == logicId).Select(l => l.Name).SingleAsync();
        var run = new LogicRunEntity
        {
            Id = Guid.NewGuid(), LogicId = logicId, LogicName = name, SensorId = sensorId, HostId = hostId, EventId = Guid.NewGuid(), EventCode = code,
            EventMessage = message, EventCreated = startedAt, State = state, Test = test, StartedAt = startedAt, Chain = [logicId],
            DueAt = state == LogicRunState.Waiting ? startedAt.AddMinutes(5) : null,
            Steps = LogicRunItems.Write(steps ?? []),
        };
        db.LogicRuns.Add(run);
        await db.SaveChangesAsync();
        return run.Id;
    }

    public async Task DeleteAsync()
    {
        await using var db = app.NewDb();
        await db.Logics.Where(l => Logics.Contains(l.Id)).ExecuteDeleteAsync();
        await db.Boards.Where(b => Boards.Contains(b.Id)).ExecuteDeleteAsync();
        await db.Groups.Where(g => Groups.Contains(g.Id)).ExecuteDeleteAsync();
        await db.Responsibilities.Where(r => Responsibilities.Contains(r.Id)).ExecuteDeleteAsync();
        await db.Checklists.Where(c => Checklists.Contains(c.Id)).ExecuteDeleteAsync();
        await db.Users.Where(u => Users.Contains(u.Id)).ExecuteDeleteAsync();
        var admin = app.Client(Roles.Admin);
        foreach (var host in Hosts)
        {
            using var _ = await admin.DeleteAsync($"/api/v1/hosts/{host}");
        }
    }
}
