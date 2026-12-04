using System.Data;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Knowledge;

public sealed class KbNavigationService(PnmtdDbContext db)
{
    internal static IQueryable<KbFolder> Folders(PnmtdDbContext db) =>
        from folder in db.KbFolders
        join book in db.KbBooks on folder.BookId equals book.Id
        join parent in db.KbFolders on folder.ParentId equals parent.Id into parents
        from parent in parents.DefaultIfEmpty()
        select new KbFolder
        {
            Id = folder.Id, BookId = folder.BookId, ParentId = folder.ParentId, Name = folder.Name,
            Color = folder.Color, IsDefault = folder.IsDefault,
            Path = book.Name + " / " + (parent == null ? "" : parent.Name + " / ") + folder.Name,
        };

    public async Task<KbNavigation> ReadAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var settings = await db.KbNavigationSettings.AsNoTracking().SingleAsync(ct);
        var books = await db.KbBooks.OrderBy(b => b.Name).ThenBy(b => b.Id).Select(b => new KbBook(b.Id, b.Name)).ToListAsync(ct);
        var folders = await Folders(db).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(new(settings.BooksEnabled, settings.FoldersEnabled), KbBookEntity.DefaultId, books, folders.OrderBy(f => f.Path).ThenBy(f => f.Id).ToList());
    }

    // Tree checks and writes share the singleton row lock, including changes to the two switches.
    private static async Task<KbNavigationSettingsEntity> LockAsync(PnmtdDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM kb_navigation_settings FOR UPDATE", ct);
        return await db.KbNavigationSettings.SingleAsync(ct);
    }

    public async Task SettingsAsync(KbNavigationSettings value, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var settings = await LockAsync(db, ct);
        settings.FoldersEnabled = value.FoldersEnabled;
        settings.BooksEnabled = value.BooksEnabled;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static string Name(string? value) =>
        value?.Trim() is { Length: > 0 and <= 120 } name ? name : throw ApiException.Invalid("name", "Enter a name of 1–120 characters.");

    public async Task<Guid> SaveBookAsync(Guid? id, KbBookRequest request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var settings = await LockAsync(db, ct);
        if (!settings.BooksEnabled) throw ApiException.BadRequest("Enable books first.");
        var name = Name(request.Name);
        var book = id.HasValue ? await db.KbBooks.SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw ApiException.NotFound("Book")
            : db.KbBooks.Add(new KbBookEntity { Id = Guid.NewGuid() }).Entity;
        book.Name = name;
        if (!id.HasValue)
            db.KbFolders.Add(new KbFolderEntity { Id = Guid.NewGuid(), BookId = book.Id, Name = "General", IsDefault = true });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return book.Id;
    }

    public async Task<Guid> SaveFolderAsync(Guid? id, KbFolderRequest request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var settings = await LockAsync(db, ct);
        if (!settings.FoldersEnabled) throw ApiException.BadRequest("Enable folders first.");
        var name = Name(request.Name);
        var color = request.Color;
        if (color is not null && (color.Length != 7 || color[0] != '#' || !color.Skip(1).All(Uri.IsHexDigit)))
            throw ApiException.Invalid("color", "Use a six-digit hex colour.");
        if (!await db.KbBooks.AnyAsync(b => b.Id == request.BookId, ct)) throw ApiException.NotFound("Book");
        var folder = id.HasValue ? await db.KbFolders.SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw ApiException.NotFound("Folder")
            : new KbFolderEntity { Id = Guid.NewGuid() };
        if (!settings.BooksEnabled && request.BookId != (id.HasValue ? folder.BookId : KbBookEntity.DefaultId) && request.ParentId is null)
            throw ApiException.BadRequest("Enable books to change the destination book.");
        if (folder.IsDefault && (request.ParentId.HasValue || request.BookId != folder.BookId))
            throw ApiException.BadRequest("Each book keeps its default root folder.");
        if (request.ParentId is { } parentId)
        {
            var parent = await db.KbFolders.SingleOrDefaultAsync(f => f.Id == parentId, ct) ?? throw ApiException.NotFound("Parent folder");
            if (parent.Id == folder.Id || parent.BookId != request.BookId || parent.ParentId.HasValue ||
                await db.KbFolders.AnyAsync(f => f.ParentId == folder.Id, ct))
                throw ApiException.Invalid("parentId", "Choose a root folder in the destination book. The maximum depth is two folders.");
        }
        // The subfolders follow their root to the other book, loaded so the audit records each of them (bulk writes bypass it).
        if (id.HasValue && folder.BookId != request.BookId)
            foreach (var child in await db.KbFolders.Where(f => f.ParentId == folder.Id).ToListAsync(ct))
                child.BookId = request.BookId;
        if (!id.HasValue) db.KbFolders.Add(folder);
        folder.Name = name;
        folder.Color = color;
        folder.ParentId = request.ParentId;
        folder.BookId = request.BookId;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return folder.Id;
    }

    // Caller owns the transaction. Implicit placement always works, including for repository and MCP creation.
    internal static async Task<Guid> DestinationAsync(PnmtdDbContext db, Guid? id, CancellationToken ct)
    {
        if (id is null) return KbFolderEntity.DefaultId;
        var settings = await LockAsync(db, ct);
        var folder = await db.KbFolders.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw ApiException.NotFound("Folder");
        if (!settings.FoldersEnabled && !(settings.BooksEnabled && folder.IsDefault))
            throw ApiException.BadRequest("This folder is unavailable with the current KB settings.");
        return folder.Id;
    }

    public async Task MoveAsync(Guid id, KbPageMove request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var destination = await DestinationAsync(db, request.FolderId, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM kb_pages WHERE "Id" = {id} FOR UPDATE""", ct);
        var page = await db.KbPages.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Page");
        if (page.ArchivedAt.HasValue) throw ApiException.Conflict(KbErrors.Archived, "Restore the archived page before moving it.");
        if (page.FolderId != destination && page.FolderId != request.ExpectedFolderId)
            throw ApiException.Conflict(ApiErrorCodes.EditConflict, "The page has already moved. Check its current folder.");
        AuditLog.Target(AuditTarget.Of(AuditTargets.KbPage, page.Id, $"KB-{page.Number}"));
        var paths = await Folders(db).Where(f => f.Id == page.FolderId || f.Id == destination).ToDictionaryAsync(f => f.Id, f => f.Path, ct);
        AuditLog.Summary(page.FolderId == destination
            ? $"KB-{page.Number} is already in {paths[destination]}"
            : $"KB-{page.Number} moved from {paths[page.FolderId]} to {paths[destination]}");
        page.FolderId = destination;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
