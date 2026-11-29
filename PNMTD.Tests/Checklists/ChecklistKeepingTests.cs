using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Checklists;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using static PNMTD.Tests.Checklists.ChecklistFixtures;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// Keeping runs (docs/checklists-plan.md §10.3, §16 question 9) on a fake clock in 2001, so nothing of other classes is that old: for good
/// by default; with <c>Checklists__KeepRunsYears</c> the runs older than that many years go with their items and file uses, and the files
/// nothing else uses are marked deleted for the files' cleanup. Archived checklists' runs too. Everything it writes goes again.
/// </summary>
[TestClass]
public sealed class ChecklistKeepingTests
{
    private static TestApp app = null!;

    [ClassInitialize]
    public static void Start(TestContext _) => app = new TestApp();

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    [TestCleanup]
    public void Thaw() => Clock.Provider = TimeProvider.System;

    private static ChecklistKeeping Keeping(int years) => ActivatorUtilities.CreateInstance<ChecklistKeeping>(app.Services,
        (IConfiguration)new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Checklists:KeepRunsYears"] = $"{years}" }).Build());

    private static FileEntity File(string name) => new()
    {
        Id = Guid.NewGuid(), Kind = FileKind.Image, Name = name, ContentType = "image/png", Size = 10, Sha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
        Path = $"keeping/{Guid.NewGuid():N}.png", CreatedAt = new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    [TestMethod]
    public async Task OlderRunsGoWithTheirFilesAfterTheYearsSetAndForGoodByDefault()
    {
        // 09:00 on 1 June 2001 in the run's zone, on a whole second: with two years, the runs of days before 1 June 1999 go.
        Clock.Provider = new FakeTimeProvider(new DateTimeOffset(Clock.ToUtc(new DateTime(2001, 6, 1, 9, 0, 0)), TimeSpan.Zero));
        var day = new DateOnly(1999, 6, 1);
        Guid checklist, assignment;
        Guid oldWhenNeeded, oldOccurrence, keptOccurrence, keptWhenNeeded;
        FileEntity alone = File("alone.png"), shared = File("shared.png");
        await using (var db = app.NewDb())
        {
            var (c, revisions) = await ChecklistAsync(db, $"Keeping {Guid.NewGuid():N}"[..20], null, Content([Section("s1", "Room")], Check("i1", "s1", "Doors closed")));
            c.ArchivedAt = Clock.UtcNow;
            checklist = c.Id;
            var a = Assignment(c.Id, "Morning");
            assignment = a.Id;
            db.ChecklistAssignments.Add(a);
            var revision = revisions[0].Id;
            var runs = new[]
            {
                Run(c.Id, revision, null, day.AddDays(-400), new TimeOnly(9, 0), ChecklistRunState.Done),
                Run(c.Id, revision, a.Id, day.AddDays(-1), new TimeOnly(8, 0), ChecklistRunState.Missed),
                Run(c.Id, revision, a.Id, day, new TimeOnly(8, 0), ChecklistRunState.Done),
                Run(c.Id, revision, null, day.AddDays(30), new TimeOnly(9, 0), ChecklistRunState.DoneWithProblems),
            };
            (oldWhenNeeded, oldOccurrence, keptOccurrence, keptWhenNeeded) = (runs[0].Id, runs[1].Id, runs[2].Id, runs[3].Id);
            db.ChecklistRuns.AddRange(runs);
            db.ChecklistRunItems.AddRange(runs.Select(r => Answered(r.Id, "i1", ChecklistItemOutcome.Done)));
            db.Files.AddRange(alone, shared);
            await db.SaveChangesAsync();
            db.FileUses.AddRange(
                new FileUseEntity { Id = Guid.NewGuid(), FileId = alone.Id, ChecklistRunId = oldWhenNeeded, FirstUsedAt = Clock.UtcNow },
                new FileUseEntity { Id = Guid.NewGuid(), FileId = shared.Id, ChecklistRunId = oldOccurrence, FirstUsedAt = Clock.UtcNow },
                new FileUseEntity { Id = Guid.NewGuid(), FileId = shared.Id, ChecklistRunId = keptOccurrence, FirstUsedAt = Clock.UtcNow });
            await db.SaveChangesAsync();
        }
        try
        {
            Assert.AreEqual((0, 0), await Keeping(0).RunAsync(CancellationToken.None), "0, the default: for good");
            Assert.IsNull(Keeping(0).KeptFrom());
            Assert.AreEqual(0, ChecklistKeeping.KeepRunsYears(app.Services.GetRequiredService<IConfiguration>()), "the default");

            var (runs, files) = await Keeping(2).RunAsync(CancellationToken.None);
            Assert.AreEqual((2, 1), (runs, files), "the two older runs; the file only they used");
            await using var db = app.NewDb();
            CollectionAssert.AreEquivalent(new[] { keptOccurrence, keptWhenNeeded },
                await db.ChecklistRuns.Where(r => r.ChecklistId == checklist).Select(r => r.Id).ToListAsync(), "the day itself and after stay");
            Assert.AreEqual(2, await db.ChecklistRunItems.CountAsync(i => i.RunId == keptOccurrence || i.RunId == keptWhenNeeded || i.RunId == oldWhenNeeded
                || i.RunId == oldOccurrence), "their items went with them");
            Assert.IsFalse(await db.FileUses.AnyAsync(u => u.ChecklistRunId == oldWhenNeeded || u.ChecklistRunId == oldOccurrence));
            Assert.AreEqual(Clock.UtcNow, (await db.Files.AsNoTracking().SingleAsync(f => f.Id == alone.Id)).DeletedAt, "marked deleted: the cleanup takes it");
            Assert.IsNull((await db.Files.AsNoTracking().SingleAsync(f => f.Id == shared.Id)).DeletedAt, "a kept run still uses it");
            var entry = await db.AuditLog.AsNoTracking().Where(e => e.EventType == AuditEvents.ChecklistRunDeleted && e.CreatedAt == Clock.UtcNow).SingleAsync();
            Assert.AreEqual((AuditActor.System, "Keeping (Checklists__KeepRunsYears=2): 2 runs before 1 Jun 1999 deleted, 1 file released"), (entry.Actor, entry.Detail));
            Assert.IsTrue(await db.ChecklistAssignments.AnyAsync(a => a.Id == assignment), "the assignment stays");
            Assert.AreEqual((0, 0), await Keeping(2).RunAsync(CancellationToken.None), "the next night: nothing more");
        }
        finally
        {
            await using var db = app.NewDb();
            await db.ChecklistRuns.Where(r => r.ChecklistId == checklist).ExecuteDeleteAsync();
            await db.Checklists.Where(c => c.Id == checklist).ExecuteDeleteAsync();
            await db.Files.Where(f => f.Id == alone.Id || f.Id == shared.Id).ExecuteDeleteAsync();
            await db.AuditLog.Where(e => e.EventType == AuditEvents.ChecklistRunDeleted && e.CreatedAt < new DateTime(2002, 1, 1, 0, 0, 0, DateTimeKind.Utc)).ExecuteDeleteAsync();
        }
    }
}
