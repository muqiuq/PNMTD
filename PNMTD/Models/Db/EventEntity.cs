using PNMTD.Lib.Models;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PNMTD.Models.Db
{
    [Table("events")]
    [NotAudited("sensor events: monitoring data")]
    public class EventEntity
    {
        [Key]
        public Guid Id { get; set; }

        public Guid SensorId { get; set; }

        public virtual SensorEntity Sensor { get; set; }

        public DateTime Created { get; set; }

        public string? Message { get; set; }

        public string Source { get; set; }

        /// <summary>A success, by <see cref="StatusCodeRules"/> (docs/fix-run1-plan.md §3.1): a warning isn't one.</summary>
        public bool IsSuccess
        {
            get
            {
                return StatusCodeRules.IsSuccess(Code);
            }
        }

        public int Code { get; set; }

        public virtual List<NotificationRuleEventEntity> NotificationRuleEvents { get; set; } = new List<NotificationRuleEventEntity>();

    }
}

