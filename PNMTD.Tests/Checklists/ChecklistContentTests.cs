using PNMTD.Api.V1.Contracts;
using PNMTD.Checklists;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// A revision's content without the database (docs/checklists-plan.md §4.1–§4.3): its JSON, the keys of new and kept items, what a
/// revision changed, and the import's edges.
/// </summary>
[TestClass]
public sealed class ChecklistContentTests
{
    private static ChecklistItemRequest Item(string text, string? key = null) => new(key, text, null, null, null, null, null, null, null, null, null);

    [TestMethod]
    public void TheJsonIsCamelCaseWithEnumsAsStringsAndReadsBack()
    {
        var content = ChecklistRules.Build([new ChecklistSectionRequest(null, "Room", null,
            [new ChecklistItemRequest(null, "Temperature", null, null, ChecklistItemKind.Value, true, false, "°C", 18, 26, ChecklistPhoto.Optional)])], new HashSet<string>());
        var json = content.Write();
        StringAssert.Contains(json, "\"sections\":[{\"key\":\"s1\",\"title\":\"Room\",\"help\":null}]");
        StringAssert.Contains(json, "\"sectionKey\":\"s1\"");
        StringAssert.Contains(json, "\"kind\":\"Value\"");
        StringAssert.Contains(json, "\"photo\":\"Optional\"");
        StringAssert.Contains(json, "\"notApplicableAllowed\":false");
        Assert.AreEqual(content.Items[0], ChecklistContent.Read(json).Items[0]);
        Assert.AreEqual(0, ChecklistContent.Read("{}").Items.Count);
    }

    [TestMethod]
    public void NewItemsTakeKeysAfterEveryKeyTheChecklistHad()
    {
        var known = new HashSet<string> { "s1", "i1", "i2", "i9" };
        var content = ChecklistRules.Build([new ChecklistSectionRequest("s1", "A", null, [Item("kept", "i2"), Item("new"), Item("newer")])], known);
        CollectionAssert.AreEqual(new[] { "i2", "i10", "i11" }, content.Items.Select(i => i.Key).ToList());
        Assert.ThrowsExactly<PNMTD.Api.ApiException>(() =>
            ChecklistRules.Build([new ChecklistSectionRequest(null, "A", null, [Item("twice", "i1"), Item("again", "i1")])], known));
    }

    [TestMethod]
    public void ARevisionSaysWhatMovedWithinASectionAndWhatWasReworded()
    {
        var before = ChecklistRules.Build([new ChecklistSectionRequest(null, "A", null, [Item("one"), Item("two"), Item("three")]),
            new ChecklistSectionRequest(null, "B", null, [Item("four")])], new HashSet<string>());
        var keys = ChecklistRules.Keys([before]);
        var after = ChecklistRules.Build([new ChecklistSectionRequest("s2", "B", null, [Item("four", "i4"), Item("one", "i1")]),
            new ChecklistSectionRequest("s1", "A renamed", null, [Item("three", "i3"), Item("TWO", "i2")])], keys);
        var changes = ChecklistRevisionDiff.Compare(before, after).Select(c => (c.Kind, c.Text)).ToList();
        CollectionAssert.Contains(changes, (ChecklistChangeKind.ItemMoved, "Moved one from A renamed to B"));
        CollectionAssert.Contains(changes, (ChecklistChangeKind.ItemReworded, "Reworded two to TWO"));
        CollectionAssert.Contains(changes, (ChecklistChangeKind.SectionRenamed, "Renamed the section A to A renamed"));
        Assert.AreEqual(1, changes.Count(c => c.Kind == ChecklistChangeKind.ItemMoved && c.Text.Contains("within", StringComparison.Ordinal)),
            "of three and two, one moved: " + string.Join("; ", changes));
        Assert.AreEqual(1, changes.Count(c => c.Kind == ChecklistChangeKind.SectionMoved));
    }

    [TestMethod]
    public void TheImportCutsLongItemsKeepingTheirTextAsHelp()
    {
        var long_ = string.Join(' ', Enumerable.Repeat("word", 60));
        var sections = ChecklistImport.Read($"# Title\n\n- [ ] {long_}\n\n  More about it.\n");
        var item = sections.Single().Items!.Single();
        Assert.IsTrue(item.Text!.Length <= ChecklistRules.MaxText && item.Text.EndsWith('…'));
        StringAssert.StartsWith(item.Help, long_);
        StringAssert.Contains(item.Help, "More about it.");
        // An ordered list's task items count too; a page of plain text has none.
        Assert.AreEqual(1, ChecklistImport.Read("1. [ ] Numbered").Single().Items!.Count);
        Assert.AreEqual(0, ChecklistImport.Read("No tasks here.\n\n- just a list").Count);
    }
}
