using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Checklists;

/// <summary>
/// Told whenever a run's state changes (docs/checklists-plan.md §5.3, §7.2): started, completed (done or with problems), reopened,
/// cancelled, skipped, missed, deleted. The run service, the scheduler and the assignments call every registered observer in a database
/// transaction, after changing the run and before saving it, with the run tracked (its original values as they were, <c>Deleted</c> when
/// it goes); an observer changes what follows the run (the assignment's sensor, the owner's e-mail) and saves nothing itself.
/// </summary>
public interface IChecklistRunObserver
{
    Task RunChangedAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct);
}
