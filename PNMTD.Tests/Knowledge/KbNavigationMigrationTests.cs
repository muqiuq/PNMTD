using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Knowledge;

[TestClass]
public sealed class KbNavigationMigrationTests
{
    private const string Previous = "20261129220109_UdpEventMode";
    private const string Upgrade = "20261201235450_KbNavigation";

    private static void Migrate(PnmtdDbContext db) => DatabaseMigrator.Migrate(db, NullLogger.Instance);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Empty_installations_get_one_usable_default(bool previouslyInstalled)
    {
        await using var db = TestDatabases.Empty(previouslyInstalled ? "pnmtd_test_kb_old_empty" : "pnmtd_test_kb_empty");
        if (previouslyInstalled) await db.GetService<IMigrator>().MigrateAsync(Previous);
        Migrate(db);
        Migrate(db);
        var settings = await db.KbNavigationSettings.SingleAsync();
        Assert.IsFalse(settings.BooksEnabled || settings.FoldersEnabled);
        var book = await db.KbBooks.SingleAsync();
        var folder = await db.KbFolders.SingleAsync();
        Assert.AreEqual((KbFolderEntity.DefaultId, book.Id, true, (Guid?)null), (folder.Id, folder.BookId, folder.IsDefault, folder.ParentId));
        var page = new KbPageEntity { Id = Guid.NewGuid(), Title = "First page" };
        db.KbPages.Add(page);
        await db.SaveChangesAsync();
        Assert.AreEqual(folder.Id, page.FolderId);
    }

    // Compare the full pre-upgrade rows, including generated content search vectors, excluding only the new column.
    private static Task<string[]> Snapshot(PnmtdDbContext db) => db.Database.SqlQueryRaw<string>("""
        SELECT (to_jsonb(p) - 'FolderId')::text AS "Value" FROM kb_pages p
        UNION ALL SELECT to_jsonb(r)::text FROM kb_revisions r
        UNION ALL SELECT to_jsonb(l)::text FROM kb_links l
        UNION ALL SELECT to_jsonb(t)::text FROM kb_tags t
        UNION ALL SELECT to_jsonb(t)::text FROM kb_page_tags t
        UNION ALL SELECT to_jsonb(u)::text FROM file_uses u
        UNION ALL SELECT to_jsonb(f)::text FROM files f
        UNION ALL SELECT to_jsonb(r)::text FROM repositories r
        ORDER BY 1
        """).ToArrayAsync();

    [TestMethod]
    public async Task A_failed_upgrade_rolls_back_then_preserves_the_entire_old_KB_on_retry()
    {
        const string dbName = "pnmtd_test_kb_upgrade";
        await using var setup = TestDatabases.Empty(dbName);
        await setup.GetService<IMigrator>().MigrateAsync(Previous);
        await setup.Database.ExecuteSqlRawAsync("""
            INSERT INTO repositories ("Id","Name","NormalizedName","Url","Host","Access","SkipTlsVerify","FetchMinutes","AutoFetch","State","Failures","CreatedAt","UpdatedAt")
            VALUES (gen_random_uuid(),'Docs','docs','https://example.test/docs.git','example.test',0,false,60,false,0,0,now(),now());
            INSERT INTO kb_pages ("Id","Title","Content","PlainText","TagsText","Status","Sensitive","Revision","CreatedAt","UpdatedAt","Views",
                "ArchivedAt","SourceRepositoryId","SourcePath")
            SELECT gen_random_uuid(), 'Article ' || n, 'Preserved content ' || n, 'Preserved content ' || n, 'operations', n % 3, n = 3, 2, now(), now(), n,
                CASE WHEN n = 4 THEN now() END, CASE WHEN n = 5 THEN (SELECT "Id" FROM repositories) END, CASE WHEN n = 5 THEN 'kb.md' END
            FROM generate_series(1,5) n;
            INSERT INTO kb_revisions ("Id","PageId","Number","At","ByName","Title","Content","Tags","Status","Sensitive","Archived","Added","Removed","Changes","IsEdit")
            SELECT gen_random_uuid(), "Id", n, now(), 'Author', "Title", "Content", ARRAY['operations'], "Status", "Sensitive", "ArchivedAt" IS NOT NULL, 1, 0, '[]', true
            FROM kb_pages CROSS JOIN generate_series(1,2) n;
            INSERT INTO kb_tags ("Id","Name","NormalizedName","CreatedAt") VALUES (gen_random_uuid(),'operations','operations',now());
            INSERT INTO kb_page_tags ("PageId","TagId","Source","AddedAt") SELECT p."Id",t."Id",0,now() FROM kb_pages p CROSS JOIN kb_tags t;
            INSERT INTO kb_links ("Id","PageId","TargetPageId","CreatedAt")
            SELECT gen_random_uuid(),p."Id",q."Id",now() FROM kb_pages p,kb_pages q WHERE p."Number" IN (1,2) AND q."Number" = 3 - p."Number";
            INSERT INTO files ("Id","Name","Kind","ContentType","Size","Sha256","Path","CreatedAt")
            VALUES (gen_random_uuid(),'manual.txt',1,'text/plain',6,repeat('a',64),'manual.txt',now());
            INSERT INTO file_uses ("Id","FileId","PageId","FirstUsedAt") SELECT gen_random_uuid(),f."Id",p."Id",now() FROM files f,kb_pages p WHERE p."Number"=1;
            """);
        var before = await Snapshot(setup);
        // Force a real PostgreSQL error at CREATE INDEX, after seed data and the new column are written.
        await setup.Database.ExecuteSqlRawAsync("""CREATE INDEX "IX_kb_pages_FolderId" ON kb_pages ("Id")""");
        var failure = Assert.ThrowsExactly<PostgresException>(() => Migrate(setup));
        Assert.AreEqual(PostgresErrorCodes.DuplicateTable, failure.SqlState);

        await using var db = PnmtdDbContext.Create(TestDatabases.ConnectionString(dbName));
        Assert.IsFalse((await db.Database.GetAppliedMigrationsAsync()).Contains(Upgrade));
        Assert.IsTrue(await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('kb_books') IS NULL AND to_regclass('kb_folders') IS NULL AND to_regclass('kb_navigation_settings') IS NULL
            AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='kb_pages' AND column_name='FolderId') AS "Value"
            """).SingleAsync());
        CollectionAssert.AreEqual(before, await Snapshot(db));
        await db.Database.ExecuteSqlRawAsync("""DROP INDEX "IX_kb_pages_FolderId" """);
        Migrate(db);
        CollectionAssert.AreEqual(before, await Snapshot(db));
        Assert.AreEqual(5, await db.KbPages.CountAsync(p => p.FolderId == KbFolderEntity.DefaultId));
        var settings = await db.KbNavigationSettings.SingleAsync();
        Assert.IsFalse(settings.BooksEnabled || settings.FoldersEnabled);
        settings.BooksEnabled = settings.FoldersEnabled = true;
        var secondBook = Guid.NewGuid();
        var secondFolder = Guid.NewGuid();
        db.KbBooks.Add(new() { Id = secondBook, Name = "Operations" });
        db.KbFolders.Add(new() { Id = secondFolder, BookId = secondBook, IsDefault = true, Name = "General" });
        var moved = await db.KbPages.SingleAsync(p => p.Number == 1);
        moved.FolderId = secondFolder;
        var newPage = db.KbPages.Add(new() { Id = Guid.NewGuid(), Title = "After upgrade" }).Entity;
        await db.SaveChangesAsync();
        Assert.AreEqual(6, newPage.Number);
        Migrate(db);
        db.ChangeTracker.Clear();
        Assert.AreEqual(secondFolder, await db.KbPages.Where(p => p.Id == moved.Id).Select(p => p.FolderId).SingleAsync());
        Assert.IsTrue(await db.KbNavigationSettings.AllAsync(s => s.BooksEnabled && s.FoldersEnabled));
        Assert.AreEqual(1, (await db.Database.GetAppliedMigrationsAsync()).Count(m => m == Upgrade));
        var badFolder = await Assert.ThrowsExactlyAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
            """UPDATE kb_pages SET "FolderId" = gen_random_uuid() WHERE "Number" = 1"""));
        Assert.AreEqual(PostgresErrorCodes.ForeignKeyViolation, badFolder.SqlState);
        var occupied = await Assert.ThrowsExactlyAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"""DELETE FROM kb_folders WHERE "Id" = {secondFolder}"""));
        Assert.IsTrue(occupied.SqlState is PostgresErrorCodes.RestrictViolation or PostgresErrorCodes.ForeignKeyViolation);
    }
}
