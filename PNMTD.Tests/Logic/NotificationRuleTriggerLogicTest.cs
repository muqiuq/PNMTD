using PNMTD.Lib.Logic;
using PNMTD.Lib.Models.Enum;
using PNMTD.Lib.Models.Poco;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Tests.Logic
{
    [TestClass]
    public class NotificationRuleTriggerLogicTest
    {

        public const int SUCCESS_STATUS_CODE = EventEntityPoco.END_OF_SUCCESS_CODES - 10;
        public const int ANOTHER_SUCCESS_STATUS_CODE = EventEntityPoco.END_OF_SUCCESS_CODES - 20;
        public const int FAILURE_STATUS_CODE = EventEntityPoco.END_OF_SUCCESS_CODES + 10;
        public const int ANOTHER_FAILURE_STATUS_CODE = EventEntityPoco.END_OF_SUCCESS_CODES + 20;

        [TestMethod]
        public void ALWAYS()
        {
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ALWAYS, SUCCESS_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ALWAYS, SUCCESS_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ALWAYS, FAILURE_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ALWAYS, FAILURE_STATUS_CODE, SUCCESS_STATUS_CODE));
        }

        [TestMethod]
        public void ONLY_ON_CHANGE()
        {
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_ON_CHANGE, SUCCESS_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_ON_CHANGE, SUCCESS_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_ON_CHANGE, FAILURE_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_ON_CHANGE, FAILURE_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_ON_CHANGE, SUCCESS_STATUS_CODE, ANOTHER_SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_ON_CHANGE, FAILURE_STATUS_CODE, ANOTHER_FAILURE_STATUS_CODE));
        }

        [TestMethod]
        public void ONLY_FAILURES()
        {
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES, SUCCESS_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES, SUCCESS_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES, FAILURE_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES, FAILURE_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES, SUCCESS_STATUS_CODE, ANOTHER_SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES, FAILURE_STATUS_CODE, ANOTHER_FAILURE_STATUS_CODE));
        }

        [TestMethod]
        public void ONLY_FAILURES_ON_CHANGE()
        {
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE, SUCCESS_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE, SUCCESS_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE, FAILURE_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE, FAILURE_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE, SUCCESS_STATUS_CODE, ANOTHER_SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE, FAILURE_STATUS_CODE, ANOTHER_FAILURE_STATUS_CODE));
        }

        [TestMethod]
        public void ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK()
        {
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK, SUCCESS_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK, SUCCESS_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK, FAILURE_STATUS_CODE, FAILURE_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK, FAILURE_STATUS_CODE, SUCCESS_STATUS_CODE));
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK, SUCCESS_STATUS_CODE, ANOTHER_SUCCESS_STATUS_CODE));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK, FAILURE_STATUS_CODE, ANOTHER_FAILURE_STATUS_CODE));
        }

        // docs/fix-run1-plan.md §3.3.1: every rule type and every pair of kinds, with and without Warnings. S, W, F: a success, a
        // warning, a failure; S2, W2, F2 another code of the same kind. Each row: old, new, then the five types in the enum's order
        // (ALWAYS, ONLY_ON_CHANGE, ONLY_FAILURES, ONLY_FAILURES_ON_CHANGE, ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK).
        private const int S = 200, S2 = 201, W = 954, W2 = 999, F = 454, F2 = 500;

        private static readonly NotificationRuleType[] Types =
        [
            NotificationRuleType.ALWAYS, NotificationRuleType.ONLY_ON_CHANGE, NotificationRuleType.ONLY_FAILURES,
            NotificationRuleType.ONLY_FAILURES_ON_CHANGE, NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK,
        ];

        private static void Check(bool warnings, params (int Old, int New, string Sent)[] rows)
        {
            foreach (var (old, @new, sent) in rows)
            {
                for (var i = 0; i < Types.Length; i++)
                {
                    Assert.AreEqual(sent[i] == 'x', NotificationRuleTriggerLogic.Eval(Types[i], old, @new, warnings),
                        $"{Types[i]}, {old} → {@new}, warnings {warnings}");
                }
            }
        }

        [TestMethod]
        public void WithoutWarningsAWarningIsOkAndOnlyAnEndOfAFailureIsSent()
        {
            Check(false,
                (S, S, "x...."), (S, S2, "xx..."), (S, W, "....."), (S, F, "xxxxx"),
                (W, S, "xx..."), (W, W, "....."), (W, W2, "....."), (W, F, "xxxxx"),
                (F, S, "xx..x"), (F, W, "xx..x"), (F, F, "x.x.."), (F, F2, "xxxxx"));
        }

        [TestMethod]
        public void WithWarningsAWarningIsLikeAFailure()
        {
            Check(true,
                (S, S, "x...."), (S, S2, "xx..."), (S, W, "xxxxx"), (S, F, "xxxxx"),
                (W, S, "xx..x"), (W, W, "x.x.."), (W, W2, "xxxxx"), (W, F, "xxxxx"),
                (F, S, "xx..x"), (F, W, "xxxxx"), (F, F, "x.x.."), (F, F2, "xxxxx"));
        }

        [TestMethod]
        public void TheSubjectFollowsTheSwitch()
        {
            Assert.AreEqual("Alert", NotificationRuleTriggerLogic.Subject(F, false));
            Assert.AreEqual("Resolved", NotificationRuleTriggerLogic.Subject(S, true));
            Assert.AreEqual("Resolved", NotificationRuleTriggerLogic.Subject(W, false), "back to OK for a rule without warnings");
            Assert.AreEqual("Warning", NotificationRuleTriggerLogic.Subject(W, true));
            Assert.IsTrue(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ALWAYS, -1, S), "no previous event counts as OK");
            Assert.IsFalse(NotificationRuleTriggerLogic.Eval(NotificationRuleType.ALWAYS, -1, W));
        }

    }
}
