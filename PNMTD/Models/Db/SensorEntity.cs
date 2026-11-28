using PNMTD.Lib.Models.Enum;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PNMTD.Models.Db
{
    [Table("sensors")]
    [Audited]
    public class SensorEntity
    {
        [Key]
        public Guid Id { get; set; }

        public Guid? OlderSiblingId { get; set; }

        public virtual SensorEntity? OlderSibling { get; set; }

        public Guid ParentId { get; set; }

        public virtual HostEntity Parent { get; set; }

        public SensorType Type { get; set; }

        public string Name { get; set; }

        public string? Status { get; set; }

        [AuditSecret]

        public string SecretWriteToken { get; set; }

        [AuditSecret]

        public string? SecretReadToken { get; set; }

        public string? TextId { get; set; }

        [AuditIgnore]

        public DateTime Created { get; set; }

        public bool Enabled { get; set; }

        public bool Ignore { get; set; }

        public int Interval { get; set; }

        public int GracePeriod { get; set; }

        public string? Parameters { get; set; }

        public string? Source { get ; set; }

        /// <summary>Free text for every sensor type, as on hosts (docs/udp-iot-plan.md §4.1). The sensor API never reads it.</summary>
        public string? Notes { get; set; }

        /// <summary>Null: the host's (docs/ai-operations-plan.md §11.1).</summary>
        public Lib.Models.Enum.Importance? Importance { get; set; }

        /// <summary>
        /// Whether a person may acknowledge the sensor (docs/fix-run1-plan.md §4.2): only for <see cref="SensorTypeRules.CanAcknowledge"/>'s
        /// types. An acknowledgement writes <see cref="AcknowledgeCode"/> with <see cref="AcknowledgeMessage"/> and the person's name.
        /// </summary>
        public bool Acknowledgeable { get; set; }

        /// <summary>The acknowledgement's code: a success, 0 to 399; <see cref="Lib.Models.PNMTStatusCodes.ACKNOWLEDGED"/> by default.</summary>
        public int AcknowledgeCode { get; set; } = Lib.Models.PNMTStatusCodes.ACKNOWLEDGED;

        /// <summary>The start of the acknowledgement's message, at most 200 characters: "Acknowledged by Anna Muster (amuster)".</summary>
        [MaxLength(200)]
        public string AcknowledgeMessage { get; set; } = DefaultAcknowledgeMessage;

        public const string DefaultAcknowledgeMessage = "Acknowledged";

        public virtual List<NotificationRuleSensorEntity> SubscribedByNotifications { get; set; } = new List<NotificationRuleSensorEntity>();
    }
}

