using PNMTD.Lib.Models.Enum;

namespace PNMTD.Services.DnsZones
{
    public class DnsZoneResourceRecord
    {

        public string Name { get; set; }

        public int Timeout { get; set; }

        public int? Priority { get; set; }

        public DnsZoneResourceType RecordType { get; set; }

        public string Value { get; set; }

        /// <summary>Where it is in the zone file it was read from (docs/fix-run1-plan.md §10.2).</summary>
        public DnsZoneLine? Line { get; set; }

    }
}
