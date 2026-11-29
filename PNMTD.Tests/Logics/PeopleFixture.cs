using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Availability;
using PNMTD.Cookie;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The people and the plan the logic actions' tests reach (docs/logic-plan.md §5, §15), on a fake clock in April 2026, in the past so the
/// plan's fill leaves it alone: Anna Muster the day's responsible and Ben Keller the fallback, both in the plan; the global fallback group
/// (Dora Frei, Emil Graf); a group Team (Cleo Imhof, Dora Frei); the responsibility Area (Anna, deputy Ben, Cleo the global responsible);
/// Finn Roth for a stand-in. Working hours 08:00–12:00 and 13:00–17:00 on weekdays. Everyone has a Pushover key and an e-mail address.
/// A host with a Simple sensor (acknowledgeable) for the events. Everything is the tests' own and removed afterwards; the plan's settings
/// and the global responsible are put back.
/// </summary>
internal sealed class PeopleFixture(TestApp app)
{
    /// <summary>A Tuesday.</summary>
    public static readonly DateOnly Day = new(2026, 4, 14);

    public static readonly DateOnly Saturday = new(2026, 4, 18);

    public Guid Anna, Ben, Cleo, Dora, Emil, Finn;
    public Guid Fallbacks, Team, Area, Host, Sensor;
    public string HostName = "", SensorName = "";

    private readonly List<Guid> users = [];
    private string? availabilityJson;
    private (Guid? Responsible, Guid? Deputy) global;

    public LogicPeople People => app.Services.GetRequiredService<LogicPeople>();

    public ILogicActionRunner Runner => app.Services.GetRequiredService<ILogicActionRunner>();

    private AvailabilityPlan Plan => app.Services.GetRequiredService<AvailabilityPlan>();

    public async Task SetUpAsync()
    {
        await using var db = app.NewDb();
        Anna = await PersonAsync(db, "Anna Muster", "LQA");
        Ben = await PersonAsync(db, "Ben Keller", "LQB");
        Cleo = await PersonAsync(db, "Cleo Imhof", null);
        Dora = await PersonAsync(db, "Dora Frei", null);
        Emil = await PersonAsync(db, "Emil Graf", null);
        Finn = await PersonAsync(db, "Finn Roth", null);
        Fallbacks = await GroupAsync(db, "Logic fallbacks", Dora, Emil);
        Team = await GroupAsync(db, "Logic team", Cleo, Dora);
        Area = Guid.NewGuid();
        db.Responsibilities.Add(new ResponsibilityEntity
        {
            Id = Area, Name = $"Logic area {Area:N}"[..30], NormalizedName = $"logic area {Area:N}"[..30], ResponsibleId = Anna, DeputyId = Ben,
            CreatedAt = Clock.UtcNow, UpdatedAt = Clock.UtcNow,
        });
        var responsibilities = await db.ResponsibilitySettings.SingleAsync();
        global = (responsibilities.GlobalResponsibleId, responsibilities.GlobalDeputyId);
        responsibilities.GlobalResponsibleId = Cleo;
        responsibilities.GlobalDeputyId = null;

        var row = await db.AvailabilitySettings.SingleOrDefaultAsync();
        availabilityJson = row?.Json;
        var settings = AvailabilitySettings.Parse(availabilityJson) with
        {
            Week = [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                .Select(d => new DayHours(d, [new HoursPeriod("08:00", "12:00"), new HoursPeriod("13:00", "17:00")])),
                new DayHours(DayOfWeek.Saturday, []), new DayHours(DayOfWeek.Sunday, [])],
            Holidays = [],
            GlobalFallbackUserId = null,
            GlobalFallbackGroupId = Fallbacks,
        };
        var json = JsonSerializer.Serialize(settings, AvailabilitySettings.Json);
        if (row is null)
        {
            db.AvailabilitySettings.Add(new AvailabilitySettingsEntity { Json = json, ChangedAt = Clock.UtcNow });
        }
        else
        {
            row.Json = json;
        }
        await db.AvailabilityDays.Where(d => d.Date >= Day.AddDays(-7) && d.Date <= Day.AddDays(7)).ExecuteDeleteAsync();
        for (var day = Day.AddDays(-7); day <= Day.AddDays(7); day = day.AddDays(1))
        {
            db.AvailabilityDays.Add(new AvailabilityDayEntity { Date = day, ResponsibleId = Anna, FallbackId = Ben, ChangedAt = Clock.UtcNow, ChangedBy = "test" });
        }
        Host = Guid.NewGuid();
        HostName = $"lq-ups-{Host:N}"[..20];
        db.Hosts.Add(new HostEntity { Id = Host, Name = HostName, Enabled = true, Created = Clock.UtcNow });
        await db.SaveChangesAsync();
        Sensor = await SensorAsync(db, "UPS cellar", SensorType.SIMPLE, acknowledgeable: true);
        SensorName = "UPS cellar";
        Plan.Changed();
    }

    /// <summary>A test's own changes back as the class set them: the plan's days, the cells, the contact details, the clock.</summary>
    public async Task ResetAsync()
    {
        Clock.Provider = TimeProvider.System;
        await using var db = app.NewDb();
        var ours = users.ToList();
        await db.AvailabilityEntries.Where(e => ours.Contains(e.UserId)).ExecuteDeleteAsync();
        await db.AvailabilityDays.Where(d => d.Date >= Day.AddDays(-7) && d.Date <= Day.AddDays(7))
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.ResponsibleId, Anna).SetProperty(d => d.FallbackId, Ben));
        foreach (var id in ours)
        {
            await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, true)
                .SetProperty(x => x.PushoverKey, Key(id)).SetProperty(x => x.Email, Mail(id)));
        }
        Plan.Changed();
    }

    public async Task TearDownAsync()
    {
        Clock.Provider = TimeProvider.System;
        await using var db = app.NewDb();
        var ours = users.ToList();
        await db.AvailabilityDays.Where(d => d.Date >= Day.AddDays(-7) && d.Date <= Day.AddDays(7)).ExecuteDeleteAsync();
        await db.AvailabilityEntries.Where(e => ours.Contains(e.UserId)).ExecuteDeleteAsync();
        var row = await db.AvailabilitySettings.SingleAsync();
        if (availabilityJson is null)
        {
            db.AvailabilitySettings.Remove(row);
        }
        else
        {
            row.Json = availabilityJson;
        }
        var responsibilities = await db.ResponsibilitySettings.SingleAsync();
        (responsibilities.GlobalResponsibleId, responsibilities.GlobalDeputyId) = global;
        await db.SaveChangesAsync();
        await db.Responsibilities.Where(r => r.Id == Area).ExecuteDeleteAsync();
        await db.Sensors.Where(s => s.ParentId == Host).ExecuteDeleteAsync();
        await db.Hosts.Where(h => h.Id == Host).ExecuteDeleteAsync();
        await db.Groups.Where(g => g.Id == Fallbacks || g.Id == Team).ExecuteDeleteAsync();
        await db.Users.Where(u => ours.Contains(u.Id)).ExecuteDeleteAsync();
        Plan.Changed();
    }

    /// <summary>The person is on vacation that day: off by the plan.</summary>
    public async Task OffAsync(params Guid[] people)
    {
        await using var db = app.NewDb();
        var vacation = await db.AvailabilityTypes.Where(t => t.Code == "VACA").Select(t => t.Id).SingleAsync();
        foreach (var user in people)
        {
            db.AvailabilityEntries.Add(new AvailabilityEntryEntity { UserId = user, Date = Day, TypeId = vacation, SetAt = Clock.UtcNow, SetBy = "test" });
        }
        await db.SaveChangesAsync();
        Plan.Changed();
    }

    public async Task SetAsync(Guid user, string? pushoverKey = "", string? email = "", bool active = true)
    {
        await using var db = app.NewDb();
        await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.PushoverKey, pushoverKey == "" ? Key(user) : pushoverKey)
            .SetProperty(x => x.Email, email == "" ? Mail(user) : email)
            .SetProperty(x => x.IsActive, active));
    }

    public async Task<Guid> SensorAsync(PNMTD.Data.PnmtdDbContext db, string name, SensorType type, bool acknowledgeable = false)
    {
        var id = Guid.NewGuid();
        db.Sensors.Add(new SensorEntity
        {
            Id = id, ParentId = Host, Name = name, Type = type, Enabled = true, Created = Clock.UtcNow, Acknowledgeable = acknowledgeable,
            SecretWriteToken = Guid.NewGuid().ToString("N"), SecretReadToken = Guid.NewGuid().ToString("N"),
        });
        await db.SaveChangesAsync();
        return id;
    }

    public async Task<Guid> SensorAsync(string name, SensorType type, bool acknowledgeable = false)
    {
        await using var db = app.NewDb();
        return await SensorAsync(db, name, type, acknowledgeable);
    }

    /// <summary>An event on a sensor, as a check writes it.</summary>
    public async Task<Guid> EventAsync(Guid sensor, int code, string? message = null)
    {
        await using var db = app.NewDb();
        var id = Guid.NewGuid();
        db.Events.Add(new EventEntity { Id = id, SensorId = sensor, Code = code, Message = message, Created = Clock.UtcNow, Source = "test" });
        await db.SaveChangesAsync();
        return id;
    }

    public static string Key(Guid user) => $"u{user:N}"[..30];

    public static string Mail(Guid user) => $"lq-{user:N}"[..16] + "@logic.test";

    public static DateTime At(DateOnly day, int hour, int minute = 0) => Clock.ToUtc(day.ToDateTime(new TimeOnly(hour, minute)));

    /// <summary>The fake clock at a whole minute, from one read; tests advance it in whole seconds.</summary>
    public static FakeTimeProvider Now(DateTime utc)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeSpan.Zero));
        Clock.Provider = clock;
        return clock;
    }

    /// <summary>What an action runs in: a run of its own, on the fixture's sensor (or another), an event with this code and message.</summary>
    public LogicActionContext Context(string logic, int code = 400, string? message = "On battery", bool test = false, bool namesPeople = false,
        Guid? sensor = null, string? sensorName = null, Importance importance = Importance.Normal, DateTime? opened = null, Guid? logicId = null)
    {
        var now = Clock.UtcNow;
        var id = logicId ?? Guid.NewGuid();
        var e = new LogicEvent(Guid.NewGuid(), sensor ?? Sensor, sensorName ?? SensorName, Host, HostName, code, message, now, 200, importance, namesPeople);
        return new LogicActionContext(id, logic, Guid.NewGuid(), e, opened ?? now, test, [id], null, now);
    }

    private async Task<Guid> PersonAsync(PNMTD.Data.PnmtdDbContext db, string name, string? code)
    {
        var id = Guid.NewGuid();
        var username = $"lq-{name.Split(' ')[0].ToLowerInvariant()}-{id:N}"[..24];
        db.Users.Add(new UserEntity
        {
            Id = id, Username = username, NormalizedUsername = username, DisplayName = name, PasswordHash = "x", SecurityStamp = "x", CreatedAt = Clock.UtcNow,
            IsActive = true, Email = Mail(id), PushoverKey = Key(id), InPlan = code is not null, ShortCode = code,
        });
        await db.SaveChangesAsync();
        users.Add(id);
        return id;
    }

    private static async Task<Guid> GroupAsync(PNMTD.Data.PnmtdDbContext db, string name, params Guid[] members)
    {
        var id = Guid.NewGuid();
        var unique = $"{name} {id:N}"[..(name.Length + 9)];
        db.Groups.Add(new GroupEntity { Id = id, Name = unique, NormalizedName = unique.ToLowerInvariant(), CreatedAt = Clock.UtcNow, UpdatedAt = Clock.UtcNow });
        await db.SaveChangesAsync();
        db.UserGroups.AddRange(members.Select(m => new UserGroupEntity { UserId = m, GroupId = id }));
        await db.SaveChangesAsync();
        return id;
    }
}
