using System.Net;
using Microsoft.EntityFrameworkCore;
using PNMTD.Audit;
using PNMTD.Api.V1.Contracts;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Knowledge;

[TestClass, DoNotParallelize]
public sealed class KbNavigationTests
{
    [TestMethod]
    public async Task Browse_search_and_move_through_the_API()
    {
        using var app = new TestApp();
        using var admin = app.Client(Roles.Admin);
        using var editor = app.Client(Roles.User);
        using var reader = app.Client(Roles.Viewer);
        const string kb = "/api/v1/kb";
        var original = await (await reader.GetAsync(kb + "/navigation")).ReadAsync<KbNavigation>();
        var enabled = new KbNavigationSettings(true, true);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await editor.PutJsonAsync(kb + "/settings", enabled)).StatusCode);
        try
        {
            (await admin.PutJsonAsync(kb + "/settings", enabled)).EnsureSuccessStatusCode();
            var bookId = await (await admin.PostJsonAsync(kb + "/books", new KbBookRequest("Handbook"))).ReadAsync<Guid>();
            var root = new KbFolderRequest("On call", "#0088cc", bookId, null);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await editor.PostJsonAsync(kb + "/folders", root)).StatusCode);
            var folderId = await (await admin.PostJsonAsync(kb + "/folders", root)).ReadAsync<Guid>();
            var child = root with { Name = "Night shift", ParentId = folderId };
            var childId = await (await admin.PostJsonAsync(kb + "/folders", child)).ReadAsync<Guid>();
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PostJsonAsync(kb + "/folders", child with { ParentId = childId })).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutJsonAsync($"{kb}/folders/{folderId}", root with { ParentId = childId })).StatusCode);
            var nav = await (await reader.GetAsync(kb + "/navigation")).ReadAsync<KbNavigation>();
            var bookDefault = nav.Folders.Single(f => f.BookId == bookId && f.IsDefault);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutJsonAsync($"{kb}/folders/{bookDefault.Id}", child)).StatusCode);

            var word = "night" + Guid.NewGuid().ToString("N")[..10];
            var request = KbPageTests.Request("Night shift notes", "Find this body " + word, word);
            request.FolderId = childId;
            var page = (await (await editor.PostJsonAsync(kb + "/pages", request)).ReadAsync<KbSaveResult>()).Page;
            Assert.AreEqual("Handbook / On call / Night shift", page.FolderPath);
            async Task<Paged<KbPageListItem>> List(string query) =>
                await (await reader.GetAsync($"{kb}/pages?{query}")).ReadAsync<Paged<KbPageListItem>>();
            var other = $"bookId={original.DefaultBookId}&folderId={KbFolderEntity.DefaultId}";
            Assert.AreEqual(0, (await List($"{other}&tags={word}")).TotalCount);
            Assert.AreEqual(page.Id, (await List($"{other}&q={word}")).Items.Single().Id);
            Assert.AreEqual(page.Id, (await List($"{other}&q=%23{word}&sort=relevance")).Items.Single().Id);
            Assert.AreEqual(0, (await List($"{other}&q={word}&status=Draft")).TotalCount);
            // A query without words or tags is no search: the scope stays (it used to list every page).
            Assert.AreEqual(0, (await List($"{other}&q=!!!&tags={word}")).TotalCount);
            Assert.AreEqual(page.Id, (await List($"bookId={bookId}&folderId={childId}&q=!!!")).Items.Single().Id);
            var url = $"{kb}/pages/{page.Id}/folder";
            var move = new KbPageMove(folderId, childId);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.PutJsonAsync(url, move)).StatusCode);
            (await editor.PutJsonAsync(url, move)).EnsureSuccessStatusCode();
            (await editor.PutJsonAsync(url, move)).EnsureSuccessStatusCode();
            await using (var db = app.NewDb())
            {
                // The audit names the folders by their paths; a retry to the same folder says so instead of "X → X".
                var moves = await db.AuditLog.Where(l => l.EventType == AuditEvents.KbPageMoved && l.TargetId == page.Id.ToString()
                        && l.Outcome == AuditOutcome.Succeeded)
                    .OrderBy(l => l.CreatedAt).Select(l => l.Detail).ToListAsync();
                CollectionAssert.AreEqual(new[]
                {
                    $"KB-{page.Number} moved from Handbook / On call / Night shift to Handbook / On call",
                    $"KB-{page.Number} is already in Handbook / On call",
                }, moves);
            }
            Assert.AreEqual(HttpStatusCode.Conflict, (await editor.PutJsonAsync(url, move with { FolderId = bookDefault.Id })).StatusCode);
            var competing = await Task.WhenAll(editor.PutJsonAsync(url, new KbPageMove(childId, folderId)),
                editor.PutJsonAsync(url, new KbPageMove(bookDefault.Id, folderId)));
            Assert.AreEqual(1, competing.Count(r => r.IsSuccessStatusCode));
            Assert.AreEqual(1, competing.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            var current = await (await reader.GetAsync($"{kb}/pages/{page.Number}")).ReadAsync<KbPageDetail>();
            (await editor.PutJsonAsync(url, new KbPageMove(childId, current.FolderId))).EnsureSuccessStatusCode();
            (await admin.PutJsonAsync($"{kb}/folders/{folderId}", root with { BookId = original.DefaultBookId })).EnsureSuccessStatusCode();
            await using (var db = app.NewDb())
            {
                // The subfolder that followed its root to the other book is in the same audit entry: two BookId changes.
                var log = (await db.AuditLog.Where(l => l.EventType == AuditEvents.KbNavigationChanged && l.Outcome == AuditOutcome.Succeeded)
                    .OrderByDescending(l => l.CreatedAt).Take(50).ToListAsync()).First(l => l.Changes?.Contains(bookId.ToString()) == true);
                var changes = System.Text.Json.JsonSerializer.Deserialize<List<AuditChange>>(log.Changes!, AuditLog.Json)!;
                Assert.AreEqual(2, changes.Count(c => c.Field == "BookId"), log.Changes);
            }
            var moved = (await List($"bookId={original.DefaultBookId}&tags={word}")).Items.Single();
            Assert.AreEqual(page.Id, moved.Id);
            Assert.AreEqual(childId, moved.FolderId);
            Assert.AreEqual(0, (await List($"bookId={bookId}&tags={word}")).TotalCount);

            foreach (var settings in new[] { new KbNavigationSettings(false, true), new(true, false), new(false, false) })
            {
                (await admin.PutJsonAsync(kb + "/settings", settings)).EnsureSuccessStatusCode();
                var visible = await List($"tags={word}&bookId={bookId}");
                Assert.AreEqual(settings.BooksEnabled ? 0 : 1, visible.TotalCount);
                Assert.AreEqual(childId, (await List($"q={word}")).Items.Single().FolderId);
            }
            Assert.AreEqual(HttpStatusCode.BadRequest, (await editor.PutJsonAsync(url, move)).StatusCode);
            (await admin.PutJsonAsync(kb + "/settings", enabled)).EnsureSuccessStatusCode();
            (await editor.PostAsync($"{kb}/pages/{page.Id}/archive", null)).EnsureSuccessStatusCode();
            Assert.AreEqual(HttpStatusCode.Conflict, (await editor.PutJsonAsync(url, move)).StatusCode);
        }
        finally
        {
            (await admin.PutJsonAsync(kb + "/settings", original.Settings)).EnsureSuccessStatusCode();
        }
    }
}
