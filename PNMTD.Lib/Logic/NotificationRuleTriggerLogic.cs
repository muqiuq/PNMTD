using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Lib.Logic
{
    public static class NotificationRuleTriggerLogic
    {
        /// <summary>
        /// Whether a rule sends an event (docs/fix-run1-plan.md §3.3.1). Each code is OK or not OK by the rule's <paramref name="warnings"/>
        /// switch, then the rule type decides as before; "a change" still means that the code changed.
        /// <list type="bullet">
        /// <item>Without the switch a warning is OK: Failure → Warning is back to OK, and no other warning event is sent, for
        ///   <see cref="NotificationRuleType.ALWAYS"/> too.</item>
        /// <item>With it a warning is not OK, as a failure.</item>
        /// </list>
        /// </summary>
        public static bool Eval(NotificationRuleType type, int oldStatusCode, int newStatusCode, bool warnings = false)
        {
            var oldOk = IsOk(oldStatusCode, warnings);
            var newOk = IsOk(newStatusCode, warnings);
            var backToOk = !oldOk && newOk;
            if (!warnings && StatusCodeRules.IsWarning(newStatusCode) && !backToOk) return false;

            if (type == NotificationRuleType.ALWAYS) return true;
            if (!newOk && type == NotificationRuleType.ONLY_FAILURES) return true;

            if (oldStatusCode != newStatusCode)
            {
                if (type == NotificationRuleType.ONLY_ON_CHANGE) return true;
                if (!newOk
                && (type == NotificationRuleType.ONLY_FAILURES_ON_CHANGE
                || type == NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK)) return true;

                if (backToOk && type == NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>OK for a rule: a success, and a warning unless the rule includes warnings.</summary>
        public static bool IsOk(int code, bool warnings) => StatusCodeRules.KindOf(code) switch
        {
            CodeKind.Success => true,
            CodeKind.Warning => !warnings,
            _ => false,
        };

        /// <summary>The subject (docs/fix-run1-plan.md §3.3.1): Alert for a failure, Warning for a warning the rule includes, else Resolved.</summary>
        public static string Subject(int code, bool warnings) => StatusCodeRules.KindOf(code) switch
        {
            CodeKind.Failure => "Alert",
            CodeKind.Warning when warnings => "Warning",
            _ => "Resolved",
        };
    }
}
