using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Lib.Models.Enum
{
    public enum DnsZoneLogEntryType
    {
        NEW_ENTRY,
        REMOVED_ENTRY,
        ENTRY_DISCREPANCY,

        /// <summary>The resolvers' answer made the reference (docs/fix-run1-plan.md §10.4).</summary>
        ENTRY_ACCEPTED,
    }
}
