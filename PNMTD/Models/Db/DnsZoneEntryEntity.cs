using PNMTD.Lib.Models.Enum;
using PNMTD.Services.DnsZones;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PNMTD.Models.Db
{
    [Table("dnszoneentries")]
    [Audited]
    public class DnsZoneEntryEntity
    {
        [Key]
        public Guid Id { get; set; }

        public bool Ignore { get; set; }

        [AuditIgnore]
        public int NumOfFailuresInARow { get; set; }

        public Guid DnsZoneId { get; set; }

        public virtual DnsZoneEntity DnsZone { get; set; }

        public int TTL { get; set; }

        public DnsZoneResourceType RecordType { get; set; }

        public string Name { get; set; }

        public string ReferenceValue { get; set; }

        /// <summary>MX's priority, compared as well (docs/fix-run1-plan.md §10.2, §14.1 question 14); null for other types.</summary>
        public int? Priority { get; set; }

        [AuditIgnore]
        public string? ActualValue { get; set; }

        /// <summary>The priority the resolvers answer for MX.</summary>
        [AuditIgnore]
        public int? ActualPriority { get; set; }

        [AuditIgnore]
        public DateTime Updated { get; set; }

        [AuditIgnore]
        public bool IsMatch { get; set; }
    }
}
