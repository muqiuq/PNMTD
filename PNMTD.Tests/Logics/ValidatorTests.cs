using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The validator's structural part (docs/logic-plan.md §4, §8.2, §9.1), without a database: the trigger (codes, scope, message filter), the
/// conditions, the timing by mode, the actions per kind and place, the texts' placeholders, the actions' rights, and the templates.
/// </summary>
[TestClass]
public sealed class ValidatorTests
{
    private static readonly LogicLimits Limits = new(10, 3600);
    private static readonly Guid Sensor = Guid.NewGuid();
    private static readonly Guid Board = Guid.NewGuid();

    private static LogicAction Push(LogicWho? who = null) => new() { Kind = LogicActionKind.Pushover, Who = who ?? new LogicWho() };

    private static LogicDefinition Valid(params LogicAction[] actions) => new()
    {
        Trigger = new LogicTrigger { Scope = new LogicScope { SensorIds = [Sensor] }, Codes = "471" },
        Actions = actions.Length == 0 ? [Push()] : actions,
    };

    private static Dictionary<string, string[]> Errors(LogicDefinition d, LogicMode mode = LogicMode.WhileItLasts)
    {
        var v = new ApiValidator();
        LogicValidator.CheckDefinition(v, mode, LogicValidator.Normalize(d), Limits);
        try
        {
            v.ThrowIfInvalid();
            return [];
        }
        catch (ApiException e)
        {
            return new Dictionary<string, string[]>(e.Errors!);
        }
    }

    private static void Passes(LogicDefinition d, LogicMode mode = LogicMode.WhileItLasts)
    {
        var errors = Errors(d, mode);
        Assert.AreEqual(0, errors.Count, string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")));
    }

    private static string Refused(LogicDefinition d, string field, LogicMode mode = LogicMode.WhileItLasts)
    {
        var errors = Errors(d, mode);
        Assert.IsTrue(errors.ContainsKey(field), $"{field} expected among: {string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}"))}");
        return string.Join(" ", errors[field]);
    }

    [TestMethod]
    public void AValidDefinitionPasses() => Passes(Valid());

    [TestMethod]
    public void CodesAreListsAndRangesFrom0To999OrAKind()
    {
        Passes(Valid() with { Trigger = Valid().Trigger with { Codes = "471, 473-479" } });
        Passes(Valid() with { Trigger = Valid().Trigger with { Codes = "0,999 ,  200 - 299," } });
        Passes(Valid() with { Trigger = Valid().Trigger with { Codes = "471 472; 473 - 479" } });
        Assert.IsTrue(LogicCodes.Matches(new LogicTrigger { Codes = "471 472; 473 - 479" }, 476), "spaces separate, as the task's matcher reads them");
        Refused(Valid() with { Trigger = Valid().Trigger with { Codes = "473–479" } }, "definition.trigger.codes");
        Passes(Valid() with { Trigger = Valid().Trigger with { Codes = null, CodeKind = LogicCodeKind.Failure } });
        StringAssert.Contains(Refused(Valid() with { Trigger = Valid().Trigger with { Codes = "47a" } }, "definition.trigger.codes"), "47a");
        StringAssert.Contains(Refused(Valid() with { Trigger = Valid().Trigger with { Codes = "1000" } }, "definition.trigger.codes"), "0 to 999");
        StringAssert.Contains(Refused(Valid() with { Trigger = Valid().Trigger with { Codes = "479-473" } }, "definition.trigger.codes"), "first code");
        Refused(Valid() with { Trigger = Valid().Trigger with { Codes = " , " } }, "definition.trigger.codes");
        Refused(Valid() with { Trigger = Valid().Trigger with { Codes = "-5" } }, "definition.trigger.codes");
        Refused(Valid() with { Trigger = Valid().Trigger with { Codes = null, CodeKind = (LogicCodeKind)42 } }, "definition.trigger.codeKind");

        var list = new LogicTrigger { Codes = "471, 473-479" };
        Assert.IsTrue(LogicCodes.Matches(list, 471) && LogicCodes.Matches(list, 475) && LogicCodes.Matches(list, 479));
        Assert.IsFalse(LogicCodes.Matches(list, 472) || LogicCodes.Matches(list, 480));
        Assert.IsTrue(LogicCodes.Matches(LogicCodeKind.NotOk, 950) && LogicCodes.Matches(LogicCodeKind.NotOk, 500));
        Assert.IsFalse(LogicCodes.Matches(LogicCodeKind.NotOk, 200));
        Assert.IsTrue(LogicCodes.Matches(LogicCodeKind.Warning, 939) && !LogicCodes.Matches(LogicCodeKind.Warning, 439));
        Assert.IsTrue(LogicCodes.Matches(LogicCodeKind.Failure, 1000) && !LogicCodes.Matches(LogicCodeKind.Failure, 950));
        Assert.IsTrue(LogicCodes.Matches(LogicCodeKind.Ok, 201) && LogicCodes.Matches(LogicCodeKind.Any, 471));
        Assert.AreEqual("471, 473-479", LogicCodes.Describe(list));
    }

    [TestMethod]
    public void TheScopeIsntEmptyAndAMessageFilterCompiles()
    {
        StringAssert.Contains(Refused(Valid() with { Trigger = Valid().Trigger with { Scope = new LogicScope() } }, "definition.trigger.scope"), "Which sensors");
        Passes(Valid() with { Trigger = Valid().Trigger with { Scope = new LogicScope { Everything = true, ImportanceAtLeast = Lib.Models.Enum.Importance.High } } });
        Passes(Valid() with { Trigger = Valid().Trigger with { Scope = new LogicScope { HostIds = [Guid.NewGuid()], ExcludeSensorIds = [Sensor] } } });
        Refused(Valid() with { Trigger = Valid().Trigger with { Scope = new LogicScope { SensorIds = [Guid.Empty] } } }, "definition.trigger.scope.sensorIds");
        Passes(Valid() with { Trigger = Valid().Trigger with { Message = new LogicMessageMatch(LogicMessageMode.Matches, "^on battery.*[0-9]+ ?%$") } });
        Passes(Valid() with { Trigger = Valid().Trigger with { Message = new LogicMessageMatch(LogicMessageMode.Contains, "approved") } });
        StringAssert.Contains(Refused(Valid() with { Trigger = Valid().Trigger with { Message = new LogicMessageMatch(LogicMessageMode.Matches, "(unclosed") } },
            "definition.trigger.message.text"), "Not a regular expression");
        Refused(Valid() with { Trigger = Valid().Trigger with { Message = new LogicMessageMatch(LogicMessageMode.Contains, "  ") } }, "definition.trigger.message.text");
        Refused(Valid() with { Trigger = Valid().Trigger with { Message = new LogicMessageMatch(LogicMessageMode.Contains, new string('x', 501)) } },
            "definition.trigger.message.text");
        Refused(Valid() with { Trigger = Valid().Trigger with { Change = (LogicChange)9 } }, "definition.trigger.change");
        Refused(Valid() with { Trigger = Valid().Trigger with { Notified = (LogicNotified)9 } }, "definition.trigger.notified");
    }

    [TestMethod]
    public void ConditionsHaveTheirKindsFields()
    {
        LogicDefinition With(LogicCondition c) => Valid() with { Conditions = [c] };
        Passes(With(new LogicCondition { Kind = LogicConditionKind.Time, When = LogicTimeWhen.WorkingHours }));
        Passes(With(new LogicCondition { Kind = LogicConditionKind.Time, When = LogicTimeWhen.Window, Weekdays = [DayOfWeek.Monday], From = "22:00", To = "06:30" }));
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Time }), "definition.conditions[0].when");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Time, When = LogicTimeWhen.Window, From = "25:00", To = "06:00" }), "definition.conditions[0].from");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Time, When = LogicTimeWhen.Window, From = "8:00", To = "17:00" }), "definition.conditions[0].from");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Time, When = LogicTimeWhen.Window, From = "08:00" }), "definition.conditions[0].to");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Time, When = LogicTimeWhen.Window, From = "08:00", To = "08:00" }), "definition.conditions[0].to");
        Passes(With(new LogicCondition { Kind = LogicConditionKind.Sensor, SensorId = Guid.NewGuid(), State = LogicSensorState.Ok, Is = false }));
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Sensor, State = LogicSensorState.Ok }), "definition.conditions[0].sensorId");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.Sensor, SensorId = Guid.NewGuid() }), "definition.conditions[0].state");
        Passes(With(new LogicCondition { Kind = LogicConditionKind.HowOften, Count = 3, WithinMinutes = 1440 }));
        Refused(With(new LogicCondition { Kind = LogicConditionKind.HowOften, Count = 0, WithinMinutes = 60 }), "definition.conditions[0].count");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.HowOften, Count = 3, WithinMinutes = 0 }), "definition.conditions[0].withinMinutes");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.HowOften, Count = 3, WithinMinutes = 10_081 }), "definition.conditions[0].withinMinutes");
        Passes(With(new LogicCondition { Kind = LogicConditionKind.HowMany, AtLeast = 3, State = LogicSensorState.Failure }));
        Refused(With(new LogicCondition { Kind = LogicConditionKind.HowMany, AtLeast = 0, State = LogicSensorState.NotOk }), "definition.conditions[0].atLeast");
        Refused(With(new LogicCondition { Kind = LogicConditionKind.HowMany, AtLeast = 2, State = LogicSensorState.Ok }), "definition.conditions[0].state");
        Refused(With(new LogicCondition { Kind = (LogicConditionKind)7 }), "definition.conditions[0].kind");
    }

    [TestMethod]
    public void TheTimingGoesByMode()
    {
        Passes(Valid() with { WaitMinutes = 5 });
        Refused(Valid() with { WaitMinutes = 0 }, "definition.waitMinutes");
        Refused(Valid() with { WaitMinutes = 241 }, "definition.waitMinutes");
        StringAssert.Contains(Refused(Valid() with { WaitMinutes = 5 }, "definition.waitMinutes", LogicMode.EachTime), "while it lasts");
        Passes(Valid() with { CooldownMinutes = 10_080 }, LogicMode.EachTime);
        Refused(Valid() with { CooldownMinutes = 10_081 }, "definition.cooldownMinutes", LogicMode.EachTime);
        Refused(Valid() with { CooldownMinutes = -1 }, "definition.cooldownMinutes", LogicMode.EachTime);
        StringAssert.Contains(Refused(Valid() with { CooldownMinutes = 30 }, "definition.cooldownMinutes"), "each time");
        var end = Valid() with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })] };
        Passes(end);
        Refused(end, "definition.endActions", LogicMode.EachTime);
    }

    [TestMethod]
    public void OneToMaxActionsWithThoseWhenItsOver()
    {
        StringAssert.Contains(Refused(Valid() with { Actions = [] }, "definition.actions"), "At least one");
        Passes(Valid([.. Enumerable.Range(0, 9).Select(_ => Push())]) with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })] });
        StringAssert.Contains(Refused(Valid([.. Enumerable.Range(0, 10).Select(_ => Push())]) with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })] },
            "definition.actions"), "At most 10");
    }

    [TestMethod]
    public void EachKindHasItsPlace()
    {
        var line = new LogicAction { Kind = LogicActionKind.LoungeLine };
        var lounge = new LogicAction { Kind = LogicActionKind.LoungeMessage, BoardKind = BoardMessageKind.Warning };
        StringAssert.Contains(Refused(Valid(line), "definition.actions[0].kind"), "when it's over");
        Passes(Valid(lounge) with { EndActions = [line] });
        StringAssert.Contains(Refused(Valid() with { EndActions = [line] }, "definition.endActions[0].kind"), "needs a lounge message");
        foreach (var kind in new[] { LogicActionKind.BoardMessage, LogicActionKind.LoungeMessage, LogicActionKind.Acknowledge, LogicActionKind.ChecklistRun,
                     LogicActionKind.RedmineTicket })
        {
            StringAssert.Contains(Refused(Valid() with { EndActions = [new LogicAction { Kind = kind }] }, "definition.endActions[0].kind"), "When it's over:", kind.ToString());
        }
        Passes(Valid() with
        {
            EndActions =
            [
                Push(new LogicWho { Kind = LogicWhoKind.Same }), new LogicAction { Kind = LogicActionKind.Email, Who = new LogicWho { Kind = LogicWhoKind.Same } },
                new LogicAction { Kind = LogicActionKind.Address, Address = "ops@example.com" },
                new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = Guid.NewGuid(), Code = 200 },
            ],
        });
        StringAssert.Contains(Refused(Valid(Push(new LogicWho { Kind = LogicWhoKind.Same })), "definition.actions[0].who.kind"), "when it's over");
        var boardOnly = Valid(new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [Board], BoardKind = BoardMessageKind.Alert, Seconds = 60 });
        StringAssert.Contains(Refused(boardOnly with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })] }, "definition.endActions[0].who.kind"),
            "no Pushover or e-mail");
        Refused(Valid(new LogicAction { Kind = (LogicActionKind)99 }), "definition.actions[0].kind");
    }

    [TestMethod]
    public void EachKindHasItsFields()
    {
        LogicAction BoardAction(int? seconds = 60) => new() { Kind = LogicActionKind.BoardMessage, BoardIds = [Board], BoardKind = BoardMessageKind.Alert, Seconds = seconds };
        Passes(Valid(BoardAction()));
        Passes(Valid(BoardAction() with { BoardIds = [], AllBoards = true }));
        Refused(Valid(BoardAction() with { BoardIds = [] }), "definition.actions[0].boardIds");
        Refused(Valid(BoardAction() with { BoardIds = [Guid.Empty] }), "definition.actions[0].boardIds");
        Refused(Valid(BoardAction(9)), "definition.actions[0].seconds");
        StringAssert.Contains(Refused(Valid(BoardAction(3601)), "definition.actions[0].seconds"), "10 to 3600");
        Refused(Valid(BoardAction(null)), "definition.actions[0].seconds");
        Refused(Valid(BoardAction() with { BoardKind = null }), "definition.actions[0].boardKind");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.LoungeMessage }), "definition.actions[0].boardKind");

        Refused(Valid(new LogicAction { Kind = LogicActionKind.Pushover }), "definition.actions[0].who");
        Refused(Valid(Push(new LogicWho { Kind = LogicWhoKind.Person })), "definition.actions[0].who.id");
        Refused(Valid(Push(new LogicWho { Kind = LogicWhoKind.Group, Id = Guid.Empty })), "definition.actions[0].who.id");
        Passes(Valid(Push(new LogicWho { Kind = LogicWhoKind.Responsibility, Id = Guid.NewGuid(), StandInGroupId = Guid.NewGuid() })));
        StringAssert.Contains(Refused(Valid(Push(new LogicWho { StandInUserId = Guid.NewGuid(), StandInGroupId = Guid.NewGuid() })), "definition.actions[0].who"),
            "One stand-in");
        StringAssert.Contains(Refused(Valid(Push(new LogicWho { Fallbacks = false, StandInUserId = Guid.NewGuid() })), "definition.actions[0].who"), "fallbacks on");
        Passes(Valid(Push(new LogicWho { Fallbacks = false })));
        Refused(Valid(Push() with { Priority = (LogicPushoverPriority)9 }), "definition.actions[0].priority");

        foreach (var address in new[] { "pushover://uQiRzpo4DXghDmr9QzzfQu27cmVRsG", "ops@example.com", "https://chat.example/hooks/abc" })
        {
            Passes(Valid(new LogicAction { Kind = LogicActionKind.Address, Address = address }));
        }
        Refused(Valid(new LogicAction { Kind = LogicActionKind.Address, Address = "the team" }), "definition.actions[0].address");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.Address }), "definition.actions[0].address");

        Passes(Valid(new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = Guid.NewGuid(), Code = 0, PassThrough = true }));
        Refused(Valid(new LogicAction { Kind = LogicActionKind.SensorEvent, Code = 400 }), "definition.actions[0].sensorId");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = Guid.NewGuid(), Code = 1000 }), "definition.actions[0].code");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = Guid.NewGuid() }), "definition.actions[0].code");

        Passes(Valid(new LogicAction { Kind = LogicActionKind.Acknowledge, Text = "Closed day, expected" }));

        Passes(Valid(new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = Guid.NewGuid(), Who = new LogicWho(), DueMinutes = 30 }));
        Refused(Valid(new LogicAction { Kind = LogicActionKind.ChecklistRun, Who = new LogicWho() }), "definition.actions[0].checklistId");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = Guid.NewGuid() }), "definition.actions[0].who");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = Guid.NewGuid(), Who = new LogicWho(), DueMinutes = 0 }),
            "definition.actions[0].dueMinutes");

        Passes(Valid(new LogicAction { Kind = LogicActionKind.RedmineTicket, ProjectId = 3, TrackerId = 1 }));
        Refused(Valid(new LogicAction { Kind = LogicActionKind.RedmineTicket, TrackerId = 1 }), "definition.actions[0].projectId");
        Refused(Valid(new LogicAction { Kind = LogicActionKind.RedmineTicket, ProjectId = 3, TrackerId = 0 }), "definition.actions[0].trackerId");
    }

    [TestMethod]
    public void EscalationIsForPushoverAndEmailInThenWhileItLasts()
    {
        Passes(Valid(Push() with { EscalateEveryMinutes = 15 }));
        Passes(Valid(new LogicAction { Kind = LogicActionKind.Email, Who = new LogicWho(), EscalateEveryMinutes = 240 }));
        Refused(Valid(Push() with { EscalateEveryMinutes = 4 }), "definition.actions[0].escalateEveryMinutes");
        Refused(Valid(Push() with { EscalateEveryMinutes = 241 }), "definition.actions[0].escalateEveryMinutes");
        Refused(Valid(Push() with { EscalateEveryMinutes = 15 }), "definition.actions[0].escalateEveryMinutes", LogicMode.EachTime);
        Refused(Valid(new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = Guid.NewGuid(), Who = new LogicWho(), EscalateEveryMinutes = 15 }),
            "definition.actions[0].escalateEveryMinutes");
        Refused(Valid() with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same }) with { EscalateEveryMinutes = 15 }] },
            "definition.endActions[0].escalateEveryMinutes");
    }

    [TestMethod]
    public void TextsKnowTheirPlaceholdersAndATitleIsOneLine()
    {
        Passes(Valid(Push() with { Title = "{host}: {sensor} — {state}", Text = "{code} {previousCode} {previousState} {message} {time} {date} {since} {duration} {logic} {link} {count}" }));
        StringAssert.Contains(Refused(Valid(Push() with { Title = "{host}: {sensr}" }), "definition.actions[0].title"), "{sensr}");
        var text = Refused(Valid(Push() with { Text = "{nope} and {nope} and {other}" }), "definition.actions[0].text");
        StringAssert.Contains(text, "{nope}");
        StringAssert.Contains(text, "{other}");
        Refused(Valid(Push() with { Title = "two\nlines" }), "definition.actions[0].title");
        Refused(Valid(Push() with { Title = new string('x', 201) }), "definition.actions[0].title");
        Refused(Valid(Push() with { Text = new string('x', 2001) }), "definition.actions[0].text");
        Refused(Valid() with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same }) with { Text = "{unknown}" }] }, "definition.endActions[0].text");
        var stripped = LogicValidator.Normalize(Valid(Push() with { Title = "UPS\0 cellar" }));
        Assert.AreEqual("UPS cellar", stripped.Actions[0].Title, "PostgreSQL's jsonb holds no NUL");
    }

    [TestMethod]
    public void NullsFromJsonReadAsEmpty()
    {
        var json = """{"v":1,"trigger":{"scope":{"sensorIds":null,"hostIds":null,"everything":true,"excludeSensorIds":null}},"conditions":null,"actions":[{"kind":"pushover","who":{},"boardIds":null}],"endActions":null}""";
        var d = LogicValidator.Normalize(LogicDefinitions.Read(json));
        Assert.AreEqual(0, d.Trigger.Scope.SensorIds.Count);
        Assert.AreEqual(0, d.Conditions.Count);
        Assert.AreEqual(0, d.EndActions.Count);
        Passes(d);
    }

    [TestMethod]
    public void EachActionNeedsItsRightAndReachingPeopleOnlyLogicEdit()
    {
        var expected = new Dictionary<LogicActionKind, (Area, Level)?>
        {
            [LogicActionKind.BoardMessage] = (Area.Boards, Level.Message),
            [LogicActionKind.LoungeMessage] = (Area.Lounge, Level.Use),
            [LogicActionKind.LoungeLine] = (Area.Lounge, Level.Use),
            [LogicActionKind.SensorEvent] = (Area.Monitoring, Level.Edit),
            [LogicActionKind.Acknowledge] = (Area.Monitoring, Level.Acknowledge),
            [LogicActionKind.ChecklistRun] = (Area.Checklists, Level.Edit),
            [LogicActionKind.RedmineTicket] = (Area.Redmine, Level.Manage),
            [LogicActionKind.Pushover] = null,
            [LogicActionKind.Email] = null,
            [LogicActionKind.Address] = null,
        };
        CollectionAssert.AreEquivalent(Enum.GetValues<LogicActionKind>(), expected.Keys.ToArray(), "every kind has its right");
        foreach (var (kind, right) in expected)
        {
            Assert.AreEqual(right, LogicValidator.RightOf(kind), kind.ToString());
        }
        var logicEdit = new UserRights(false, new Dictionary<Area, Level> { [Area.Logic] = Level.Edit });
        var d = Valid(Push(), new LogicAction { Kind = LogicActionKind.Address, Address = "ops@example.com" },
            new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = Guid.NewGuid(), Code = 400 });
        var missing = LogicValidator.FirstMissingRight(d, logicEdit)!;
        Assert.AreEqual((false, 2, LogicActionKind.SensorEvent, Area.Monitoring, Level.Edit), (missing.End, missing.Index, missing.Kind, missing.Area, missing.Level));
        Assert.AreEqual("definition.actions[2]", missing.Field);
        Assert.AreEqual("Then, action 3 (an event on a sensor) needs Monitoring: Edit, which you don't have.", missing.Message);
        var monitoring = new UserRights(false, new Dictionary<Area, Level> { [Area.Logic] = Level.Edit, [Area.Monitoring] = Level.Edit });
        Assert.IsNull(LogicValidator.FirstMissingRight(d, monitoring), "Edit includes what the event needs");
        Assert.IsNotNull(LogicValidator.FirstMissingRight(Valid(new LogicAction { Kind = LogicActionKind.Acknowledge }),
            new UserRights(false, new Dictionary<Area, Level> { [Area.Monitoring] = Level.Details })), "Details is below Acknowledge");
        Assert.IsNull(LogicValidator.FirstMissingRight(Valid(new LogicAction { Kind = LogicActionKind.BoardMessage }),
            new UserRights(false, new Dictionary<Area, Level> { [Area.Boards] = Level.Manage })), "Manage includes Message");
        var end = LogicValidator.FirstMissingRight(Valid(new LogicAction { Kind = LogicActionKind.LoungeMessage }) with { EndActions = [new LogicAction { Kind = LogicActionKind.LoungeLine }] },
            new UserRights(false, new Dictionary<Area, Level> { [Area.Lounge] = Level.Use }));
        Assert.IsNull(end);
        Assert.IsNull(LogicValidator.FirstMissingRight(d, new UserRights(true, new Dictionary<Area, Level>())), "an admin has every right");
        var e = Assert.ThrowsExactly<ApiException>(() => LogicValidator.CheckRights(d, logicEdit));
        Assert.AreEqual((403, LogicErrors.ActionRight), (e.Status, e.Code));
        Assert.AreEqual("SensorEvent", e.Extensions!["action"]);
    }

    /// <summary>Every template, its blanks filled, passes; left blank, each blank is asked for (§8.1).</summary>
    [TestMethod]
    public void EveryTemplateFilledInPassesAndItsBlanksAreAskedFor()
    {
        CollectionAssert.AreEqual(new[] { "u1", "u2", "u3", "u4", "u4-night", "u6", "u7", "u8", "u14", "u15" }, LogicTemplates.All.Select(t => t.Key).ToArray());
        foreach (var t in LogicTemplates.All)
        {
            Assert.IsTrue(t.Name.Length is > 0 and <= 100 && t.Description.Length > 0, t.Key);
            var blank = Errors(t.Definition, t.Mode);
            Assert.IsTrue(blank.Values.SelectMany(v => v).All(m => m.StartsWith("Pick the", StringComparison.Ordinal)),
                $"{t.Key}: {string.Join("; ", blank.Select(b => $"{b.Key}: {string.Join(" ", b.Value)}"))}");
            Assert.AreEqual(t.Key == "u15", blank.Count == 0, $"{t.Key}: only U15 (every sensor from High, no stand-in) has no blank");
            Passes(ApiLogicData.Fill(t.Definition, _ => Guid.NewGuid()), t.Mode);
        }
    }
}
