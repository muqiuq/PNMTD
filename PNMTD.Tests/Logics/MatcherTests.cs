using System.Diagnostics;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The trigger (docs/logic-plan.md §4.1, §15), pure: codes and ranges, the kinds by StatusCodeRules, <i>when it starts</i> against <i>every
/// event</i> with the event before, the timespan sensors' intermediates, the message's filter with the regular expression's timeout, what
/// the notification rules did, and the scope.
/// </summary>
[TestClass]
public sealed class MatcherTests
{
    private static LogicTrigger Trigger(string? codes = null, LogicCodeKind kind = LogicCodeKind.NotOk, LogicChange change = LogicChange.EveryEvent,
        LogicMessageMatch? message = null, LogicNotified notified = LogicNotified.Any) =>
        new() { Codes = codes, CodeKind = kind, Change = change, Message = message, Notified = notified };

    [TestMethod]
    [DataRow("471", 471, true)]
    [DataRow("471", 472, false)]
    [DataRow("471, 473-479", 473, true)]
    [DataRow("471, 473-479", 479, true)]
    [DataRow("471, 473-479", 472, false)]
    [DataRow("471, 473-479", 480, false)]
    [DataRow("471;473 - 475", 474, true)]
    [DataRow(" 200  210 ", 210, true)]
    [DataRow("471, x", 471, false)]
    [DataRow("479-473", 475, false)]
    public void CodesAndRanges(string codes, int code, bool expected)
    {
        Assert.AreEqual(expected, LogicMatcher.CodeMatches(Trigger(codes), code), $"{codes} on {code}");
    }

    [TestMethod]
    public void BadCodesSayWhy()
    {
        Assert.IsFalse(LogicMatcher.TryParseCodes("471, abc", out _, out var error));
        Assert.AreEqual("\"abc\" is not a code", error);
        Assert.IsFalse(LogicMatcher.TryParseCodes("479-473", out _, out error));
        Assert.AreEqual("\"479-473\" is not a range of codes", error);
        Assert.IsTrue(LogicMatcher.TryParseCodes("471, 473-479", out var ranges, out _));
        CollectionAssert.AreEqual(new[] { new LogicCodeRange(471, 471), new LogicCodeRange(473, 479) }, ranges.ToArray());
        Assert.IsTrue(LogicMatcher.TryParseCodes("  ", out ranges, out _));
        Assert.AreEqual(0, ranges.Count, "empty: the kind decides");
    }

    [TestMethod]
    [DataRow(LogicCodeKind.Any, 200, true)]
    [DataRow(LogicCodeKind.Any, 500, true)]
    [DataRow(LogicCodeKind.Ok, 200, true)]
    [DataRow(LogicCodeKind.Ok, 939, false)]
    [DataRow(LogicCodeKind.Warning, 939, true)]
    [DataRow(LogicCodeKind.Warning, 439, false)]
    [DataRow(LogicCodeKind.Failure, 439, true)]
    [DataRow(LogicCodeKind.Failure, 1200, true)]
    [DataRow(LogicCodeKind.Failure, 939, false)]
    [DataRow(LogicCodeKind.NotOk, 939, true)]
    [DataRow(LogicCodeKind.NotOk, 439, true)]
    [DataRow(LogicCodeKind.NotOk, 201, false)]
    public void KindsFollowTheOneRule(LogicCodeKind kind, int code, bool expected)
    {
        Assert.AreEqual(expected, LogicMatcher.CodeMatches(Trigger(kind: kind), code));
        Assert.AreEqual(kind switch
        {
            LogicCodeKind.Ok => StatusCodeRules.IsSuccess(code),
            LogicCodeKind.Warning => StatusCodeRules.IsWarning(code),
            LogicCodeKind.Failure => StatusCodeRules.IsFailure(code),
            LogicCodeKind.NotOk => !StatusCodeRules.IsSuccess(code),
            _ => true,
        }, expected, "as StatusCodeRules says");
    }

    [TestMethod]
    [DataRow(LogicChange.Starts, null, 471, true, "no event before: a start")]
    [DataRow(LogicChange.Starts, 200, 471, true, "from OK: a start")]
    [DataRow(LogicChange.Starts, 471, 471, false, "the same code again: not a start")]
    [DataRow(LogicChange.Starts, 472, 471, true, "472 isn't one of the codes")]
    [DataRow(LogicChange.EveryEvent, 471, 471, true, "every event")]
    [DataRow(LogicChange.EveryEvent, null, 200, false, "every event still needs the code")]
    public void StartsAgainstEveryEvent(LogicChange change, int? previous, int code, bool expected, string why)
    {
        var result = LogicMatcher.Match(Trigger("471", change: change), code, previous, null, null);
        Assert.AreEqual(expected, result.Matches, why);
        var part = result.Parts.Single(p => p.Part == "Change");
        if (change == LogicChange.Starts && previous == 471)
        {
            Assert.AreEqual("The event before also had 471: not a start.", part.Detail);
        }
    }

    [TestMethod]
    public void AStartIsJudgedByTheKindToo()
    {
        Assert.IsFalse(LogicMatcher.Match(Trigger(kind: LogicCodeKind.NotOk, change: LogicChange.Starts), 500, 939, null, null).Matches,
            "warning then failure: still not OK, not a start");
        Assert.IsTrue(LogicMatcher.Match(Trigger(kind: LogicCodeKind.Failure, change: LogicChange.Starts), 500, 939, null, null).Matches,
            "a warning isn't a failure: the failure starts");
    }

    [TestMethod]
    public void TimespanSensorsCountOnlyTheirVerdicts()
    {
        Assert.IsTrue(PreviousEvent.IsTimespanIntermediate(SensorType.ONE_WITHIN_TIMESPAN, 200));
        Assert.IsTrue(PreviousEvent.IsTimespanIntermediate(SensorType.ONE_WITHIN_TIMESPAN, PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED), "the other kind's verdict");
        Assert.IsFalse(PreviousEvent.IsTimespanIntermediate(SensorType.ONE_WITHIN_TIMESPAN, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED));
        Assert.IsFalse(PreviousEvent.IsTimespanIntermediate(SensorType.ONE_WITHIN_TIMESPAN, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_OK));
        Assert.IsTrue(PreviousEvent.IsTimespanIntermediate(SensorType.ALL_WITHIN_TIMESPAN, 500));
        Assert.IsFalse(PreviousEvent.IsTimespanIntermediate(SensorType.ALL_WITHIN_TIMESPAN, PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED));
        Assert.IsFalse(PreviousEvent.IsTimespanIntermediate(SensorType.SIMPLE, 500), "only timespan sensors have intermediates");
        // The event before a verdict is the last verdict: 480 after 280 starts, 480 after 480 doesn't, whatever came between.
        var failed = Trigger(PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED.ToString(), change: LogicChange.Starts);
        Assert.IsTrue(LogicMatcher.Match(failed, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_OK, null, null).Matches);
        Assert.IsFalse(LogicMatcher.Match(failed, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED, null, null).Matches);
    }

    [TestMethod]
    [DataRow(LogicMessageMode.Contains, "approved", "RMA 4711 APPROVED by vendor", true)]
    [DataRow(LogicMessageMode.Contains, "approved", "RMA 4711 rejected", false)]
    [DataRow(LogicMessageMode.Contains, "approved", null, false)]
    [DataRow(LogicMessageMode.Matches, @"^RMA \d+ approved", "RMA 4711 approved", true)]
    [DataRow(LogicMessageMode.Matches, @"^RMA \d+ approved", "RMA 4711 APPROVED", false)]
    [DataRow(LogicMessageMode.Matches, @"(?i)approved", "APPROVED", true)]
    [DataRow(LogicMessageMode.Matches, @"(unclosed", "anything", false)]
    public void TheMessage(LogicMessageMode mode, string text, string? message, bool expected)
    {
        Assert.AreEqual(expected, LogicMatcher.MessageMatches(new LogicMessageMatch(mode, text), message));
        var result = LogicMatcher.Match(Trigger(kind: LogicCodeKind.Any, message: new LogicMessageMatch(mode, text)), 210, null, message, null);
        Assert.AreEqual(expected, result.Matches);
        Assert.AreEqual(expected, result.StillMatches, "an open run needs the message too");
    }

    [TestMethod]
    public void ARegularExpressionThatTakesTooLongCountsAsNoMatch()
    {
        var input = new string('a', 40_000) + "!";
        var watch = Stopwatch.StartNew();
        var result = LogicMatcher.Match(Trigger(kind: LogicCodeKind.Any, message: new LogicMessageMatch(LogicMessageMode.Matches, @"^(a+)+$")), 500, null, input, null);
        watch.Stop();
        Assert.IsFalse(result.Matches);
        StringAssert.Contains(result.Parts.Single(p => p.Part == "Message").Detail, "longer than 250 ms");
        Assert.IsLessThan(5000, watch.ElapsedMilliseconds, "bounded by the timeout");
    }

    [TestMethod]
    [DataRow(LogicNotified.Any, 0, true)]
    [DataRow(LogicNotified.Any, 2, true)]
    [DataRow(LogicNotified.NobodyReached, 0, true)]
    [DataRow(LogicNotified.NobodyReached, 1, false)]
    [DataRow(LogicNotified.SomebodyReached, 0, false)]
    [DataRow(LogicNotified.SomebodyReached, 3, true)]
    public void WhatTheRulesDid(LogicNotified notified, int reached, bool expected)
    {
        var result = LogicMatcher.Match(Trigger(kind: LogicCodeKind.Failure, notified: notified), 500, 200, null, new LogicNotifiedFacts(reached, reached));
        Assert.AreEqual(expected, result.Matches);
        Assert.IsTrue(result.StillMatches, "the rules decide only the opening");
        Assert.AreEqual(notified != LogicNotified.SomebodyReached,
            LogicMatcher.Match(Trigger(kind: LogicCodeKind.Failure, notified: notified), 500, 200, null, null).Matches, "a sample: nobody reached");
    }

    [TestMethod]
    public void AnOpenRunCountsTheSameCodeAndClosesOnAnother()
    {
        var trigger = Trigger("471", change: LogicChange.Starts);
        var again = LogicMatcher.Match(trigger, 471, 471, null, null);
        Assert.IsFalse(again.Matches, "not a start");
        Assert.IsTrue(again.StillMatches, "but it still belongs to the open run");
        Assert.IsFalse(LogicMatcher.Match(trigger, 200, 471, null, null).StillMatches, "back to OK closes");
        Assert.IsFalse(LogicMatcher.Match(trigger, 201, 471, null, null).StillMatches, "an acknowledgement closes");
    }

    [TestMethod]
    public void TheScope()
    {
        Guid sensor = Guid.NewGuid(), other = Guid.NewGuid(), host = Guid.NewGuid();
        Assert.IsTrue(LogicScopes.Covers(new LogicScope { SensorIds = [sensor] }, sensor, host, Importance.Low));
        Assert.IsFalse(LogicScopes.Covers(new LogicScope { SensorIds = [other] }, sensor, host, Importance.High));
        Assert.IsTrue(LogicScopes.Covers(new LogicScope { HostIds = [host] }, sensor, host, Importance.Low));
        Assert.IsFalse(LogicScopes.Covers(new LogicScope { HostIds = [host], ExcludeSensorIds = [sensor] }, sensor, host, Importance.Low), "excluded");
        Assert.IsTrue(LogicScopes.Covers(new LogicScope { SensorIds = [sensor], ExcludeSensorIds = [sensor] }, sensor, host, Importance.Low),
            "a sensor named directly counts, as a rule's link does");
        Assert.IsTrue(LogicScopes.Covers(new LogicScope { Everything = true }, sensor, host, Importance.Low));
        Assert.IsFalse(LogicScopes.Covers(new LogicScope { Everything = true, ImportanceAtLeast = Importance.High }, sensor, host, Importance.Normal));
        Assert.IsTrue(LogicScopes.Covers(new LogicScope { Everything = true, ImportanceAtLeast = Importance.High }, sensor, host, Importance.High));
        Assert.IsFalse(LogicScopes.Covers(new LogicScope { ImportanceAtLeast = Importance.Low }, sensor, host, Importance.High),
            "an importance alone narrows everything; it covers nothing by itself");
        Assert.IsFalse(LogicScopes.Covers(new LogicScope(), sensor, host, Importance.High), "empty");
    }
}
