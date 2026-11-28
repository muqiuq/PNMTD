using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Services.DnsZones
{
    public static class DnsZoneMapper
    {

        public static DnsZoneEntity DnsZoneToEntity(this DnsZoneFile dnsZoneFile)
        {
            var dnsZoneEntity = new DnsZoneEntity()
            {
                ZoneName = dnsZoneFile.Name,
                Id = Guid.NewGuid(),
                Enabled = true,
                ZoneFileContent = dnsZoneFile.Raw
            };

            var dnsZoneEntities = dnsZoneFile.Records.Select(r => r.ToEntry(dnsZoneEntity)).ToList();

            dnsZoneEntity.DnsZoneEntries.AddRange(dnsZoneEntities);

            return dnsZoneEntity;
        }

        /// <summary>A new entry for a record; the SOA's is ignored (its serial changes with every edit).</summary>
        public static DnsZoneEntryEntity ToEntry(this DnsZoneResourceRecord r, DnsZoneEntity zone) => new()
        {
            DnsZoneId = zone.Id,
            DnsZone = zone,
            ReferenceValue = r.Value,
            Priority = r.Priority,
            RecordType = r.RecordType,
            Id = Guid.NewGuid(),
            TTL = r.Timeout,
            Updated = Clock.Never,
            Ignore = r.RecordType == Lib.Models.Enum.DnsZoneResourceType.SOA,
            Name = r.Name
        };

    }
}
