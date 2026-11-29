using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Models.Db;
using PNMTD.Repositories;

namespace PNMTD.Knowledge;

/// <summary>
/// A linked page's source in its detail (docs/git-repositories-plan.md §7.3): the repository, the file, the commit, the state, the file's
/// newest commit, and the repository's linked files for relative links (§8). Everything but the newest commit comes from the database,
/// so the page reads the same while the git service is down; the git service is asked only where the app has it configured.
/// </summary>
public sealed class KbSourceInfo(PnmtdDbContext db, IConfiguration configuration, IServiceProvider services)
{
    public async Task<KbPageSource?> OfAsync(KbPageEntity page, CancellationToken ct)
    {
        if (page.SourceRepositoryId is not { } repositoryId || page.SourcePath is not { } path)
        {
            return null;
        }
        var repository = await db.Repositories.AsNoTracking().Where(r => r.Id == repositoryId)
            .Select(r => new { r.Name, r.Branch, r.LastSuccessAt }).SingleOrDefaultAsync(ct);
        if (repository is null)
        {
            return null;
        }
        var linked = await db.KbPages.AsNoTracking().Where(p => p.SourceRepositoryId == repositoryId)
            .OrderBy(p => p.SourcePath).Select(p => new RepositoryLinkedFile(p.SourcePath!, p.Number)).ToListAsync(ct);
        var commits = RepositorySetup.Configured(configuration) ? services.GetService<RepositoryCommits>() : null;
        RepositoryCommit? last = null;
        var available = false;
        if (commits is not null)
        {
            if (page.SourceCommit is { } commit)
            {
                (last, available) = await commits.LastAsync(repositoryId, commit, path, ct);
            }
            else
            {
                available = commits.MayAnswer;
            }
        }
        return new KbPageSource(repositoryId, repository.Name, path, repository.Branch, page.SourceCommit, page.SourceState ?? KbSourceState.Ok,
            page.SourceMessage, repository.LastSuccessAt, last, linked, available);
    }
}
