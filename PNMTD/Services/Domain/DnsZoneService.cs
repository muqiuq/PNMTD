using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.DnsZones;
using PNMTD.Tasks;

namespace PNMTD.Services.Domain;

/// <summary>
/// DNS zones. DnsCheckTask parses the zone file into records and checks them. The API edits the zone, and its records
/// where they show (docs/fix-run1-plan.md §10): a change, an accepted answer or a new record changes the zone file through
/// <see cref="DnsZoneEditor"/>, and its entries in the same transaction, so they keep their ids and <i>Ignore</i>.
/// </summary>
public sealed class DnsZoneService(PnmtdDbContext db, IHttpContextAccessor accessor, IConfiguration configuration, IDnsLookups lookups)
{
    private static readonly string[] SortFields = ["name", "lastchecked"];

    /// <summary>Sort: name (default), lastChecked.</summary>
    public async Task<Paged<DnsZoneItem>> ListAsync(PageQuery query, CancellationToken ct)
    {
        var (field, descending) = Paging.Sort(query.Sort, "name", SortFields);
        var zones = db.DnsZones.AsNoTracking();
        if (Text.Pattern(query.Search) is { } pattern)
        {
            zones = zones.Where(z => EF.Functions.ILike(z.ZoneName, pattern, @"\"));
        }
        zones = (field, descending) switch
        {
            ("lastchecked", false) => zones.OrderBy(z => z.LastChecked).ThenBy(z => z.ZoneName),
            ("lastchecked", true) => zones.OrderByDescending(z => z.LastChecked).ThenBy(z => z.ZoneName),
            (_, true) => zones.OrderByDescending(z => z.ZoneName),
            _ => zones.OrderBy(z => z.ZoneName),
        };
        var page = await Paging.PageAsync(zones.Select(z => new
        {
            z.Id, z.ZoneName, z.HostId, HostName = z.Host != null ? z.Host.Name : null, z.Enabled, z.RecordsMatch,
            z.RequiresProcessing, z.ForceUpdate, z.Interval, z.LastChecked, z.NextCheck,
            Records = z.DnsZoneEntries.Count,
            Mismatches = z.DnsZoneEntries.Count(e => !e.Ignore && !e.IsMatch),
            Ignored = z.DnsZoneEntries.Count(e => e.Ignore),
        }), query, ct);
        return new Paged<DnsZoneItem>(page.Items.Select(z => new DnsZoneItem(z.Id, z.ZoneName,
            z.HostId is { } hostId ? new Ref(hostId, z.HostName!) : null, z.Enabled, z.RecordsMatch, z.RequiresProcessing, z.ForceUpdate,
            z.Interval, Instants.OrNull(z.LastChecked), Instants.OrNull(z.NextCheck), z.Records, z.Mismatches, z.Ignored)).ToList(),
            page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<DnsZoneDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var zone = await db.DnsZones.AsNoTracking()
            .Include(z => z.Host)
            .Include(z => z.DnsZoneEntries)
            .AsSplitQuery()
            .SingleOrDefaultAsync(z => z.Id == id, ct)
            ?? throw ApiException.NotFound("DNS zone");
        var answers = DnsZoneAnswers.Read(zone.LastAnswers);
        return new DnsZoneDetail(zone.Id, zone.ZoneName, zone.Host is { } host ? new Ref(host.Id, host.Name) : null, zone.Enabled,
            zone.RecordsMatch, zone.RequiresProcessing, zone.ForceUpdate, zone.Interval, Instants.OrNull(zone.LastChecked),
            Instants.OrNull(zone.NextCheck), zone.ZoneFileContent,
            zone.DnsZoneEntries
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.RecordType).ThenBy(e => e.ReferenceValue, StringComparer.Ordinal)
                .Select(ToRecord)
                .ToList(),
            VersionOf(zone.ZoneFileContent), DefaultTtl(zone.ZoneFileContent), answers is null ? null : Instants.OrNull(answers.Checked),
            (answers?.Sets ?? [])
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Type)
                .Select(a => new DnsAnswerSetItem(a.Name, a.Type, a.Failed, Items(zone.DnsZoneEntries, a.Name, a.Type, a.Answers)))
                .ToList());
    }

    private static DnsRecord ToRecord(DnsZoneEntryEntity e) => new(e.Id, e.Name, e.RecordType, e.TTL, e.ReferenceValue, e.ActualValue,
        e.IsMatch, e.Ignore, e.NumOfFailuresInARow, Instants.OrNull(e.Updated), e.Priority, e.ActualPriority);

    /// <summary>An answer's records, those the zone file lacks marked (docs/fix-run1-plan.md §10.5).</summary>
    private static List<DnsAnswerItem> Items(IEnumerable<DnsZoneEntryEntity> entries, string name, DnsZoneResourceType type, IReadOnlyList<DnsAnswer> answers)
    {
        var set = entries.Where(e => e.RecordType == type && SameName(e.Name, name)).ToList();
        var pairing = DnsPairing.Of(set, answers);
        var extra = pairing.Extra.ToList();
        var equal = pairing.Matched.Select(m => m.Answer).ToList();
        return answers.Select(a => new DnsAnswerItem(a.Value, a.Priority, equal.Remove(a), extra.Remove(a))).ToList();
    }

    private static bool SameName(string a, string b) => a.TrimEnd('.').Equals(b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The zone file's version, sent back by the record edits (docs/fix-run1-plan.md §10.3): its text's SHA-256, short.</summary>
    public static string VersionOf(string? text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? "")))[..16];

    /// <summary>The <c>$TTL</c>, else the TTL last written, else an hour.</summary>
    private static int DefaultTtl(string text) => new DnsZoneFile(text).DefaultTtl is > 0 and var ttl ? ttl : 3600;

    /// <summary>The zone name comes from the file's SOA record; DnsCheckTask reads the records within seconds.</summary>
    public async Task<DnsZoneDetail> CreateAsync(DnsZoneRequest request, CancellationToken ct)
    {
        var zoneName = await ValidateAsync(request, ct);
        var zone = new DnsZoneEntity
        {
            Id = Guid.NewGuid(),
            ZoneName = zoneName,
            LastChecked = Clock.Never,
            NextCheck = Clock.Never,
        };
        Apply(zone, request);
        zone.RequiresProcessing = true;
        db.DnsZones.Add(zone);
        await db.SaveChangesAsync(ct);
        return await GetAsync(zone.Id, ct);
    }

    public async Task<DnsZoneDetail> UpdateAsync(Guid id, DnsZoneRequest request, CancellationToken ct)
    {
        var zone = await db.DnsZones.SingleOrDefaultAsync(z => z.Id == id, ct) ?? throw ApiException.NotFound("DNS zone");
        await ValidateAsync(request, ct);
        var contentChanged = zone.ZoneFileContent != request.ZoneFileContent;
        Apply(zone, request);
        if (contentChanged)
        {
            zone.RequiresProcessing = true;
        }
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// The zone, its records, its log and the DNS sensor it reported to. A DnsCheckTask run on this
    /// zone at the same moment fails to save and logs it; the next run no longer finds the zone.
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var zone = await db.DnsZones.AsNoTracking().Where(z => z.Id == id).Select(z => new { z.ZoneName, z.HostId }).SingleOrDefaultAsync(ct)
            ?? throw ApiException.NotFound("DNS zone");
        // Deleted by ExecuteDelete below: the audit learns the zone here (docs/audit-redmine-zabbix-plan.md §3.3).
        AuditLog.Target(AuditTarget.Of(AuditTargets.DnsZone, id, zone.ZoneName, zone.HostId));
        AuditLog.Summary($"{zone.ZoneName} deleted, with its DNS sensors and log");
        var textId = id.ToString();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.DnsZoneLogEntries.Where(l => l.DnsZoneId == id).ExecuteDeleteAsync(ct);
        await db.Sensors.Where(s => s.Type == SensorType.DNS && s.TextId == textId).ExecuteDeleteAsync(ct);
        await db.DnsZones.Where(z => z.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Checked on DnsCheckTask's next run (every 15 seconds), whatever its interval.</summary>
    public async Task ForceUpdateAsync(Guid id, CancellationToken ct)
    {
        var zone = await db.DnsZones.AsNoTracking().Where(z => z.Id == id).Select(z => new { z.ZoneName, z.HostId }).SingleOrDefaultAsync(ct)
            ?? throw ApiException.NotFound("DNS zone");
        AuditLog.Target(AuditTarget.Of(AuditTargets.DnsZone, id, zone.ZoneName, zone.HostId));
        AuditLog.Summary($"{zone.ZoneName}: checked on the next run");
        await db.DnsZones.Where(z => z.Id == id).ExecuteUpdateAsync(u => u.SetProperty(z => z.ForceUpdate, true), ct);
    }

    /// <summary>
    /// <i>Ignore</i>; with a TTL or a value, the record in the zone file too (docs/fix-run1-plan.md §10.3): its line keeps
    /// its place, its entry its id.
    /// </summary>
    public async Task<DnsRecord> UpdateRecordAsync(Guid id, Guid recordId, DnsRecordRequest request, CancellationToken ct)
    {
        if (request.Ttl is null && request.Value is null)
        {
            var record = await db.DnsZoneEntries.SingleOrDefaultAsync(e => e.Id == recordId && e.DnsZoneId == id, ct)
                ?? throw ApiException.NotFound("DNS record");
            if (request.Ignore is { } ignore)
            {
                record.Ignore = ignore;
            }
            await db.SaveChangesAsync(ct);
            return ToRecord(record);
        }
        Audit.AuditScope.Current?.UseEvent(AuditEvents.DnsRecordChanged);
        var v = new ApiValidator();
        v.Check(request.Ttl is null or >= 0, "ttl", "0 seconds or more.");
        v.ThrowIfInvalid();
        DnsZoneEntryEntity? edited = null;
        var zone = await EditAsync(id, request.ZoneVersion, (zone, file) =>
        {
            edited = zone.DnsZoneEntries.SingleOrDefault(e => e.Id == recordId) ?? throw ApiException.NotFound("DNS record");
            if (request.Ignore is { } ignore)
            {
                edited.Ignore = ignore;
            }
            if (edited.RecordType == DnsZoneResourceType.SOA)
            {
                throw ApiException.Invalid("value", "The SOA record changes in the zone file itself.");
            }
            var record = Find(file, edited);
            var ttl = request.Ttl ?? record.Timeout;
            var data = request.Value is null ? new DnsRecordData(record.Value, record.Priority) : Parse(edited.RecordType, request.Value, zone.ZoneName);
            if (ttl == record.Timeout && DnsRecordValues.Same(record.RecordType, record.Value, record.Priority, data.Value, data.Priority)
                && record.Priority == data.Priority)
            {
                return null;
            }
            var was = DnsRecordValues.Display(record.RecordType, record.Value, record.Priority);
            var now = DnsRecordValues.Display(record.RecordType, data.Value, data.Priority);
            var summary = $"{zone.ZoneName}: {edited.Name} {edited.RecordType} {(was == now ? now : $"{was} → {now}")}"
                + (ttl == record.Timeout ? "" : $", TTL {record.Timeout} → {ttl}");
            return new TextEdit(DnsZoneEditor.Replace(file, record, ttl, data, Clock.Today), summary);
        }, ct);
        return ToRecord(zone.DnsZoneEntries.Contains(edited!) ? edited! : throw ApiException.NotFound("DNS record"));
    }

    /// <summary>The record's line out of the zone file (docs/fix-run1-plan.md §10.3).</summary>
    public async Task DeleteRecordAsync(Guid id, Guid recordId, string? zoneVersion, CancellationToken ct)
    {
        await EditAsync(id, zoneVersion, (zone, file) =>
        {
            var entry = zone.DnsZoneEntries.SingleOrDefault(e => e.Id == recordId) ?? throw ApiException.NotFound("DNS record");
            if (entry.RecordType == DnsZoneResourceType.SOA)
            {
                throw ApiException.Invalid("recordId", "The SOA record stays: without it, the zone file isn't one.");
            }
            var record = Find(file, entry);
            var what = $"{entry.Name} {entry.RecordType} {DnsRecordValues.Display(record.RecordType, record.Value, record.Priority)}";
            return new TextEdit(DnsZoneEditor.Delete(file, record, Clock.Today), $"{zone.ZoneName}: {what} deleted",
                DnsZoneLogEntryType.REMOVED_ENTRY, $"{what} deleted from the zone file by {Who()}");
        }, ct);
    }

    /// <summary>A new record in the zone file (docs/fix-run1-plan.md §10.5), after the others of its name.</summary>
    public async Task<DnsRecord> AddRecordAsync(Guid id, DnsRecordAddRequest request, CancellationToken ct)
    {
        var zoneName = await db.DnsZones.AsNoTracking().Where(z => z.Id == id).Select(z => z.ZoneName).SingleOrDefaultAsync(ct)
            ?? throw ApiException.NotFound("DNS zone");
        var v = new ApiValidator();
        var (name, nameError) = DnsRecordInput.Owner(request.Name, zoneName);
        v.Check(nameError is null, "name", nameError ?? "");
        v.Check(request.Type is { } t && DnsRecordValues.Editable.Contains(t), "type",
            $"One of {string.Join(", ", DnsRecordValues.Editable)}.");
        v.Check(request.Ttl is null or >= 0, "ttl", "0 seconds or more.");
        v.ThrowIfInvalid();
        var type = request.Type!.Value;
        var data = Parse(type, request.Value, zoneName);
        var display = DnsRecordValues.Display(type, data.Value, data.Priority);
        var zone = await EditAsync(id, request.ZoneVersion, (zone, file) =>
        {
            var named = file.Records.Where(r => SameName(r.Name, name!)).ToList();
            if (type == DnsZoneResourceType.CNAME ? named.Count > 0 : named.Any(r => r.RecordType == DnsZoneResourceType.CNAME))
            {
                throw ApiException.Invalid("type", $"A name with a CNAME record has no other records: {name} has {string.Join(", ", named.Select(r => r.RecordType).Distinct())}.");
            }
            if (named.Any(r => r.RecordType == type && DnsRecordValues.Same(type, r.Value, r.Priority, data.Value, data.Priority) && r.Priority == data.Priority))
            {
                throw ApiException.Invalid("value", $"The zone file has {name} {type} {display} already.");
            }
            var ttl = request.Ttl ?? file.DefaultTtl;
            return new TextEdit(DnsZoneEditor.Add(file, name!, type, ttl, data, Clock.Today), $"{zone.ZoneName}: {name} {type} {display} added",
                DnsZoneLogEntryType.NEW_ENTRY, $"{name} {type} {display} added to the zone file by {Who()}");
        }, ct);
        var added = zone.DnsZoneEntries.Where(e => SameName(e.Name, name!) && e.RecordType == type
            && DnsRecordValues.Same(type, e.ReferenceValue, e.Priority, data.Value, data.Priority)).ToList();
        return ToRecord(added.LastOrDefault(e => e.Updated == Clock.Never) ?? added.Last());
    }

    /// <summary>
    /// The last check's answer for a name and type replaces their records (docs/fix-run1-plan.md §10.4): confirmed, from an
    /// answer no older than the zone's interval and the one the person saw. The audit and the zone's log keep both.
    /// </summary>
    public async Task<DnsZoneDetail> AcceptAsync(Guid id, DnsRecordAcceptRequest request, CancellationToken ct)
    {
        if (!request.Confirmed)
        {
            throw new ApiException(StatusCodes.Status400BadRequest, "confirmation_required",
                "Accepting the resolvers' answer needs the explicit confirmation that it is right (confirmed: true).");
        }
        var v = new ApiValidator();
        v.Check(!string.IsNullOrWhiteSpace(request.Name), "name", "The name is required.");
        v.Check(request.Type is { } t && t != DnsZoneResourceType.SOA, "type", "A record type other than SOA.");
        v.ThrowIfInvalid();
        var (name, type) = (request.Name!.Trim().TrimEnd('.').ToLowerInvariant(), request.Type!.Value);
        await EditAsync(id, request.ZoneVersion, (zone, file) =>
        {
            var entries = zone.DnsZoneEntries.Where(e => e.RecordType == type && SameName(e.Name, name)).ToList();
            if (entries.Count == 0)
            {
                throw ApiException.NotFound("DNS records");
            }
            if (entries.All(e => e.Ignore))
            {
                throw ApiException.Conflict("not_checked", "These records are ignored: PNMT doesn't ask the resolvers for them.");
            }
            var answers = DnsZoneAnswers.Read(zone.LastAnswers);
            if (answers?.Of(name, type) is not { } set || Clock.UtcNow - answers.Checked > TimeSpan.FromSeconds(zone.Interval))
            {
                throw ApiException.Conflict("check_again", "Check again first: the last check is older than the zone's interval.");
            }
            if (set.Failed || set.Answers.Count == 0)
            {
                throw ApiException.Conflict("no_answer", "The resolvers gave no answer in the last check: check again, or delete the records.");
            }
            var answer = set.Answers.Select(a => DnsRecordValues.Display(type, a.Value, a.Priority)).Order(StringComparer.Ordinal).ToList();
            if (request.Values is { } seen && !seen.Order(StringComparer.Ordinal).SequenceEqual(answer, StringComparer.Ordinal))
            {
                throw ApiException.Conflict("answer_changed", "The resolvers' answer changed since the page showed it: look at it again.");
            }
            var records = file.Records.Where(r => r.RecordType == type && SameName(r.Name, name)).ToList();
            var was = string.Join(", ", records.Select(r => DnsRecordValues.Display(type, r.Value, r.Priority)));
            var now = string.Join(", ", set.Answers.Select(a => DnsRecordValues.Display(type, a.Value, a.Priority)));
            if (records.Count == set.Answers.Count && DnsPairing.Of(entries, set.Answers) is { Differing.Count: 0, Extra.Count: 0, Unanswered.Count: 0 })
            {
                throw ApiException.Conflict("no_change", "The zone file has this answer already.");
            }
            Audit.AuditLog.Change($"{name} {type}", was, now);
            var text = DnsZoneEditor.ReplaceSet(file, name, type, set.Answers.Select(a => new DnsRecordData(a.Value, a.Priority)).ToList(), Clock.Today);
            return new TextEdit(text, $"{zone.ZoneName}: {name} {type} accepted from the resolvers: {was} → {now}",
                DnsZoneLogEntryType.ENTRY_ACCEPTED, $"{name} {type}: {was} → {now}, the resolvers' answer accepted by {Who()}");
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>What the resolvers answer now (docs/fix-run1-plan.md §10.5): the record form's <i>Look up</i>.</summary>
    public async Task<DnsLookupResult> LookupAsync(Guid id, DnsLookupRequest request, CancellationToken ct)
    {
        var zone = await db.DnsZones.AsNoTracking().Include(z => z.DnsZoneEntries).SingleOrDefaultAsync(z => z.Id == id, ct)
            ?? throw ApiException.NotFound("DNS zone");
        var v = new ApiValidator();
        var (name, nameError) = DnsRecordInput.Owner(request.Name, zone.ZoneName);
        v.Check(nameError is null, "name", nameError ?? "");
        v.Check(request.Type is { } t && DnsRecordValues.Editable.Contains(t), "type", $"One of {string.Join(", ", DnsRecordValues.Editable)}.");
        v.ThrowIfInvalid();
        var type = request.Type!.Value;
        var servers = DnsResolver.Servers(db.TryGetKeyValueByEnum<string>(Models.Enums.KeyValueKeyEnums.DNS_SERVERS, out var configured)
            ? configured
            : string.Join(',', new[] { configuration["dns:server1"], configuration["dns:server2"] }.OfType<string>()));
        var result = await Task.Run(() => lookups.Query(servers, name!, type), ct);
        return new DnsLookupResult(name!, type, result.Failed, result.Error, Items(zone.DnsZoneEntries, name!, type, result.Answers));
    }

    /// <summary>What an edit writes: the new text, the audit's sentence, and a line for the zone's log.</summary>
    private sealed record TextEdit(string Text, string Summary, DnsZoneLogEntryType? LogType = null, string? LogMessage = null);

    /// <summary>
    /// One edit of the zone file, under the zone's row lock: from the version the page loaded (409 <c>zone_changed</c>
    /// otherwise), and not while DnsCheckTask still reads a text saved as a whole. The entries follow in the same
    /// transaction (<see cref="DnsZoneEntries.Reconcile"/>), show the last answers, and the zone is checked within seconds.
    /// <paramref name="edit"/> answers null for nothing to change.
    /// </summary>
    private async Task<DnsZoneEntity> EditAsync(Guid id, string? zoneVersion, Func<DnsZoneEntity, DnsZoneFile, TextEdit?> edit, CancellationToken ct)
    {
        new ApiValidator().Check(!string.IsNullOrWhiteSpace(zoneVersion), "zoneVersion", "The zone's version from the page is required.").ThrowIfInvalid();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM dnszones WHERE "Id" = {id} FOR UPDATE""", ct);
        var zone = await db.DnsZones.Include(z => z.DnsZoneEntries).SingleOrDefaultAsync(z => z.Id == id, ct)
            ?? throw ApiException.NotFound("DNS zone");
        AuditLog.Target(AuditTarget.Of(AuditTargets.DnsZone, id, zone.ZoneName, zone.HostId));
        if (VersionOf(zone.ZoneFileContent) != zoneVersion)
        {
            throw ApiException.Conflict("zone_changed", "The zone file changed since the page loaded it: reload, and make the change again.");
        }
        if (zone.RequiresProcessing)
        {
            throw ApiException.Conflict("zone_processing", "PNMT is still reading the zone file: try again in a few seconds.");
        }
        var file = new DnsZoneFile(zone.ZoneFileContent);
        TextEdit? result;
        try
        {
            result = edit(zone, file);
        }
        catch (DnsZoneEditException ex)
        {
            throw ApiException.Conflict("zone_edit_refused", ex.Message);
        }
        if (result is not null)
        {
            zone.ZoneFileContent = result.Text;
            var reconciled = DnsZoneEntries.Reconcile(db, zone, new DnsZoneFile(result.Text).Records);
            var touched = reconciled.Added.Concat(reconciled.Changed).Select(e => (e.Name.ToLowerInvariant(), e.RecordType)).ToHashSet();
            DnsZoneEntries.ShowAnswers(zone.DnsZoneEntries.Concat(reconciled.Added).Distinct()
                .Where(e => touched.Contains((e.Name.ToLowerInvariant(), e.RecordType))), DnsZoneAnswers.Read(zone.LastAnswers));
            zone.ForceUpdate = true;
            AuditLog.Summary(result.Summary);
            if (result.LogType is { } logType)
            {
                db.DnsZoneLogEntries.Add(DnsCheckTask.NewDnsLogEntry(logType, zone, result.LogMessage!));
            }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return zone;
    }

    /// <summary>The record of the zone file an entry was made from; 409 when the text no longer has it.</summary>
    private static DnsZoneResourceRecord Find(DnsZoneFile file, DnsZoneEntryEntity entry)
    {
        var candidates = file.Records.Where(r => r.RecordType == entry.RecordType && SameName(r.Name, entry.Name)).ToList();
        return candidates.FirstOrDefault(r => r.Value == entry.ReferenceValue && (entry.Priority is null || r.Priority == entry.Priority))
            ?? candidates.FirstOrDefault(r => DnsRecordValues.Same(entry.RecordType, r.Value, r.Priority, entry.ReferenceValue, entry.Priority))
            ?? throw ApiException.Conflict("record_not_in_file", "The zone file no longer has this record: reload the page.");
    }

    private static DnsRecordData Parse(DnsZoneResourceType type, string? value, string zoneName)
    {
        var (data, error) = DnsRecordInput.Data(type, value, zoneName);
        return data ?? throw ApiException.Invalid("value", error!);
    }

    private string Who() => accessor.HttpContext?.User.Identity?.Name is { Length: > 0 } name ? name : "someone";

    /// <summary>Newest first; for one zone, or for all when <paramref name="zoneId"/> is null.</summary>
    public async Task<Paged<DnsLogEntry>> LogAsync(Guid? zoneId, PageQuery query, CancellationToken ct)
    {
        var log = db.DnsZoneLogEntries.AsNoTracking();
        if (zoneId is { } id)
        {
            if (!await db.DnsZones.AnyAsync(z => z.Id == id, ct))
            {
                throw ApiException.NotFound("DNS zone");
            }
            log = log.Where(l => l.DnsZoneId == id);
        }
        if (Text.Pattern(query.Search) is { } pattern)
        {
            log = log.Where(l => EF.Functions.ILike(l.Message, pattern, @"\"));
        }
        return await Paging.PageAsync(log
            .OrderByDescending(l => l.Created).ThenBy(l => l.Id)
            .Select(l => new DnsLogEntry(l.Id, l.Created, l.DnsZoneId, l.DnsZone != null ? l.DnsZone.ZoneName : null, l.EntryType, l.Message)),
            query, ct);
    }

    private async Task<string> ValidateAsync(DnsZoneRequest request, CancellationToken ct)
    {
        var v = new ApiValidator();
        string? zoneName = null;
        if (string.IsNullOrWhiteSpace(request.ZoneFileContent))
        {
            v.Add("zoneFileContent", "The zone file is required.");
        }
        else
        {
            try
            {
                zoneName = new DnsZoneFile(request.ZoneFileContent).Name;
            }
            catch (Exception)
            {
                zoneName = null;
            }
            v.Check(zoneName is not null, "zoneFileContent", "Not a zone file PNMTD can read: it needs an SOA record, its name absolute or under $ORIGIN.");
        }
        v.Check(request.Interval is >= 60 and <= 604_800, "interval", "Between 60 and 604800 seconds.");
        if (request.HostId is { } hostId)
        {
            v.Check(await db.Hosts.AnyAsync(h => h.Id == hostId, ct), "hostId", "No such host.");
        }
        v.ThrowIfInvalid();
        return zoneName!;
    }

    private static void Apply(DnsZoneEntity zone, DnsZoneRequest request)
    {
        zone.ZoneFileContent = request.ZoneFileContent!;
        zone.HostId = request.HostId;
        zone.Interval = request.Interval;
        zone.Enabled = request.Enabled;
    }
}
