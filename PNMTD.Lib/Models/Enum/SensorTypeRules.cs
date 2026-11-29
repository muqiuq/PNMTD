using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Lib.Models.Enum
{
    public static class SensorTypeRules
    {
        public static bool IsEditable(this SensorType sensorType)
        {
            if (sensorType == SensorType.DNS) return false;
            return true;
        }

        public static bool HideParameters(this SensorType sensorType)
        {
            if (sensorType == SensorType.DNS) return true;
            return false;
        }

        public static bool HideTextId(this SensorType sensorType)
        {
            if (sensorType == SensorType.DNS) return true;
            return false;
        }

        public static bool UsesIntervalAndGracePeriod(this SensorType sensorType)
        {
            if (sensorType == SensorType.DNS) return false;
            return true;
        }

        /// <summary>
        /// The types a person may set to be acknowledgeable (docs/fix-run1-plan.md §4.1). Not PING (the next ping writes over it), the
        /// timespans (only their own codes count), ENCAPSULADED (its children carry the state), nor the typed sensors, which have their own.
        /// </summary>
        public static bool CanAcknowledge(this SensorType sensorType) =>
            sensorType is SensorType.SIMPLE or SensorType.VALUECHECK or SensorType.HEARTBEAT or SensorType.HEARTBEAT_VALUECHECK;

        /// <summary>
        /// The typed sensors that are acknowledgeable as PNMT makes them, with their own success code (docs/checklists-plan.md §7.2): a
        /// checklist assignment's, whose acknowledgement is a CHECKLIST_DONE. Nobody sets it; the sensor is made so.
        /// </summary>
        public static bool AcknowledgeableAsMade(this SensorType sensorType) => sensorType is SensorType.CHECKLIST;
    }
}
