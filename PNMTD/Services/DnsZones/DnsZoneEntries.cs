using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Services.DnsZones;

/// <summary>What a reconciliation changed.</summary>
public sealed record DnsZoneReconciled(
    IReadOnlyList<DnsZoneEntryEntity> Added,
    IReadOnlyList<DnsZoneEntryEntity> Removed,
    IReadOnlyList<DnsZoneEntryEntity> Changed)
{
    public bool Any => Added.Count + Removed.Count + Changed.Count > 0;
}

/// <summary>
/// A zone's entries brought in line with its zone file's records (docs/fix-run1-plan.md §10.2, step 3), by DnsCheckTask
/// after the text changed and by the record editor in the same transaction as the text: an entry keeps its id, its
/// <i>Ignore</i> and its failures wherever it can.
/// </summary>
public static class DnsZoneEntries
{
    /// <summary>
    /// Equal records first (their TTL and MX priority follow the file); then, per name and type, a changed value one to
    /// one where a single record and a single entry are left; the other entries go, the other records come.
    /// <paramref name="zone"/>'s entries must be loaded.
    /// </summary>
    public static DnsZoneReconciled Reconcile(PnmtdDbContext db, DnsZoneEntity zone, IReadOnlyList<DnsZoneResourceRecord> records)
    {
        static bool SameName(string a, string b) => a.TrimEnd('.').Equals(b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

        var open = zone.DnsZoneEntries.ToList();
        var left = new List<DnsZoneResourceRecord>();
        var changed = new List<DnsZoneEntryEntity>();
        foreach (var r in records)
        {
            var entry = open.FirstOrDefault(e => SameName(e.Name, r.Name) && e.RecordType == r.RecordType && e.ReferenceValue == r.Value
                && (e.Priority is null || e.Priority == r.Priority));
            if (entry is null)
            {
                left.Add(r);
                continue;
            }
            open.Remove(entry);
            if (entry.TTL != r.Timeout || entry.Priority != r.Priority || entry.Name != r.Name)
            {
                entry.TTL = r.Timeout;
                entry.Priority = r.Priority;
                entry.Name = r.Name;
                changed.Add(entry);
            }
        }
        foreach (var group in left.GroupBy(r => (Name: r.Name.ToLowerInvariant(), r.RecordType)).ToList())
        {
            var candidates = open.Where(e => SameName(e.Name, group.Key.Name) && e.RecordType == group.Key.RecordType).ToList();
            if (group.Count() != 1 || candidates.Count != 1)
            {
                continue;
            }
            var (record, entry) = (group.Single(), candidates[0]);
            entry.Name = record.Name;
            entry.ReferenceValue = record.Value;
            entry.Priority = record.Priority;
            entry.TTL = record.Timeout;
            entry.NumOfFailuresInARow = 0;
            entry.IsMatch = entry.ActualValue is { } actual
                && DnsRecordValues.Same(entry.RecordType, entry.ReferenceValue, entry.Priority, actual, entry.ActualPriority);
            open.Remove(entry);
            left.Remove(record);
            changed.Add(entry);
        }
        var added = left.Select(r => r.ToEntry(zone)).ToList();
        foreach (var gone in open)
        {
            zone.DnsZoneEntries.Remove(gone);
            db.DnsZoneEntries.Remove(gone);
        }
        foreach (var entry in added)
        {
            db.DnsZoneEntries.Add(entry);
        }
        return new DnsZoneReconciled(added, open, changed);
    }

    /// <summary>
    /// The last check's answers on entries an edit touched, until the check that follows (seconds later): matched and
    /// differing ones show it at once. Failure counts stay the check's.
    /// </summary>
    public static void ShowAnswers(IEnumerable<DnsZoneEntryEntity> entries, DnsZoneAnswers? answers)
    {
        if (answers is null)
        {
            return;
        }
        foreach (var set in entries.GroupBy(e => (Name: e.Name.ToLowerInvariant(), e.RecordType)))
        {
            if (answers.Of(set.Key.Name, set.Key.RecordType) is not { Failed: false } answer)
            {
                continue;
            }
            var pairing = DnsPairing.Of(set.ToList(), answer.Answers);
            foreach (var (entry, value) in pairing.Matched.Concat(pairing.Differing).Where(p => !p.Entry.Ignore))
            {
                entry.ActualValue = value.Value;
                entry.ActualPriority = value.Priority;
                entry.IsMatch = pairing.Matched.Any(m => ReferenceEquals(m.Entry, entry));
                entry.NumOfFailuresInARow = 0;
            }
        }
    }
}
