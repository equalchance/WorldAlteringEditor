using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MapEditorTI.Tests;

[TestClass]
public class ConditionGroupsTests
{
    private static TriggerCondition Ev(int id, string p1 = "0", string p2 = "0")
    {
        var c = new TriggerCondition { ConditionIndex = id };
        c.Parameters[0] = p1;
        c.Parameters[1] = p2;
        return c;
    }

    private static int[] Ids(IEnumerable<TriggerCondition> list) => list.Select(c => c.ConditionIndex).ToArray();

    [TestMethod]
    public void AddingToDanglingNotDoesNotNegateTheNewEvent()
    {
        var list = new List<TriggerCondition> { Ev(706) };
        TIConditionGroups.AddEventToGroup(list, 0, Ev(1));
        CollectionAssert.AreEqual(new[] { 1, 706 }, Ids(list));
    }

    [TestMethod]
    public void EmptyList_ParsesAndFlattensCleanly()
    {
        var list = new List<TriggerCondition>();
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(0, parsed.Groups.Count);
        Assert.IsFalse(parsed.HasOr);
        Assert.IsFalse(parsed.HasIssues);
        CollectionAssert.AreEqual(Array.Empty<int>(), Ids(TIConditionGroups.Flatten(parsed)));
    }

    [TestMethod]
    public void PlainAndEvents_SingleGroup()
    {
        var list = new List<TriggerCondition> { Ev(13, "0", "10"), Ev(36, "0", "2") };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(1, parsed.Groups.Count);
        Assert.AreEqual(2, parsed.Groups[0].Items.Count);
        Assert.IsFalse(parsed.HasOr);
        Assert.IsFalse(parsed.HasIssues);
        CollectionAssert.AreEqual(new[] { 13, 36 }, Ids(TIConditionGroups.Flatten(parsed)));
    }

    [TestMethod]
    public void StandardOrAndNot_ParsesAndRoundTrips()
    {
        // (13 AND NOT 30) OR (1 AND 37)
        var list = new List<TriggerCondition>
        {
            Ev(13, "0", "300"),
            Ev(706),
            Ev(30, "0", "1"),
            Ev(705),
            Ev(1, "0", "2"),
            Ev(37, "0", "4")
        };

        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(2, parsed.Groups.Count);
        Assert.IsTrue(parsed.HasOr);
        Assert.IsFalse(parsed.HasIssues);

        Assert.AreEqual(2, parsed.Groups[0].Items.Count);
        Assert.IsFalse(parsed.Groups[0].Items[0].IsNegated);
        Assert.IsTrue(parsed.Groups[0].Items[1].IsNegated);
        Assert.AreEqual(30, parsed.Groups[0].Items[1].Condition.ConditionIndex);

        Assert.AreEqual(2, parsed.Groups[1].Items.Count);
        Assert.AreEqual(1, parsed.Groups[1].Items[0].Condition.ConditionIndex);
        Assert.AreEqual(37, parsed.Groups[1].Items[1].Condition.ConditionIndex);

        CollectionAssert.AreEqual(new[] { 13, 706, 30, 705, 1, 37 }, Ids(TIConditionGroups.Flatten(parsed)));
    }

    [TestMethod]
    public void OddCase_OrFirst_PreservedLosslessly()
    {
        var list = new List<TriggerCondition> { Ev(705), Ev(13, "0", "5") };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(2, parsed.Groups.Count);
        Assert.IsTrue(parsed.Groups[0].IsEmpty);
        Assert.AreEqual(1, parsed.Groups[1].Items.Count);
        Assert.IsTrue(parsed.HasIssues);
        CollectionAssert.AreEqual(new[] { 705, 13 }, Ids(TIConditionGroups.Flatten(parsed)));

        // Removing the empty leading group cleans up the dangling OR
        Assert.IsTrue(TIConditionGroups.RemoveEmptyGroup(list, 0));
        CollectionAssert.AreEqual(new[] { 13 }, Ids(list));
    }

    [TestMethod]
    public void OddCase_OrLast_PreservedLosslessly()
    {
        var list = new List<TriggerCondition> { Ev(13, "0", "5"), Ev(705) };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(2, parsed.Groups.Count);
        Assert.AreEqual(1, parsed.Groups[0].Items.Count);
        Assert.IsTrue(parsed.Groups[1].IsEmpty);
        Assert.IsTrue(parsed.HasIssues);
        CollectionAssert.AreEqual(new[] { 13, 705 }, Ids(TIConditionGroups.Flatten(parsed)));

        Assert.IsTrue(TIConditionGroups.RemoveEmptyGroup(list, 1));
        CollectionAssert.AreEqual(new[] { 13 }, Ids(list));
    }

    [TestMethod]
    public void OddCase_OrTwice_PreservedLosslessly()
    {
        var list = new List<TriggerCondition> { Ev(1), Ev(705), Ev(705), Ev(4) };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(3, parsed.Groups.Count);
        Assert.AreEqual(1, parsed.Groups[0].Items.Count);
        Assert.IsTrue(parsed.Groups[1].IsEmpty);
        Assert.AreEqual(1, parsed.Groups[2].Items.Count);
        Assert.IsTrue(parsed.HasIssues);
        CollectionAssert.AreEqual(new[] { 1, 705, 705, 4 }, Ids(TIConditionGroups.Flatten(parsed)));

        Assert.IsTrue(TIConditionGroups.RemoveEmptyGroup(list, 1));
        CollectionAssert.AreEqual(new[] { 1, 705, 4 }, Ids(list));
    }

    [TestMethod]
    public void OddCase_NotAtEnd_AndNotBeforeOr_PreservedLosslessly()
    {
        var list = new List<TriggerCondition> { Ev(13), Ev(706), Ev(705), Ev(1), Ev(706) };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(2, parsed.Groups.Count);
        Assert.IsTrue(parsed.Groups[0].Items[1].IsDanglingNot);
        Assert.IsTrue(parsed.Groups[1].Items[1].IsDanglingNot);
        Assert.IsTrue(parsed.HasIssues);
        CollectionAssert.AreEqual(new[] { 13, 706, 705, 1, 706 }, Ids(TIConditionGroups.Flatten(parsed)));

        // Removing dangling NOTs leaves valid expression
        Assert.IsTrue(TIConditionGroups.RemoveItem(list, 1, 1));
        Assert.IsTrue(TIConditionGroups.RemoveItem(list, 0, 1));
        CollectionAssert.AreEqual(new[] { 13, 705, 1 }, Ids(list));
    }

    [TestMethod]
    public void OddCase_NotTwice_PreservedAndTogglesCleanly()
    {
        var list = new List<TriggerCondition> { Ev(706), Ev(706), Ev(30, "0", "1") };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(1, parsed.Groups.Count);
        Assert.AreEqual(1, parsed.Groups[0].Items.Count);
        Assert.AreEqual(2, parsed.Groups[0].Items[0].NotCount);
        Assert.IsFalse(parsed.Groups[0].Items[0].IsNegated);
        Assert.IsTrue(parsed.Groups[0].Items[0].IsDoubleNegated);
        Assert.IsTrue(parsed.HasIssues);
        CollectionAssert.AreEqual(new[] { 706, 706, 30 }, Ids(TIConditionGroups.Flatten(parsed)));

        // Toggling double-NOT collapses to single NOT (since double-NOT is effectively positive)
        Assert.IsTrue(TIConditionGroups.ToggleNot(list, 0, 0));
        CollectionAssert.AreEqual(new[] { 706, 30 }, Ids(list));

        // Toggling again removes NOT completely
        Assert.IsTrue(TIConditionGroups.ToggleNot(list, 0, 0));
        CollectionAssert.AreEqual(new[] { 30 }, Ids(list));
    }

    [TestMethod]
    public void OddCase_TripleNot_TogglesToPositive()
    {
        var list = new List<TriggerCondition> { Ev(706), Ev(706), Ev(706), Ev(30) };
        var parsed = TIConditionGroups.Parse(list);
        Assert.AreEqual(3, parsed.Groups[0].Items[0].NotCount);
        Assert.IsTrue(parsed.Groups[0].Items[0].IsNegated);
        Assert.IsTrue(TIConditionGroups.ToggleNot(list, 0, 0));
        CollectionAssert.AreEqual(new[] { 30 }, Ids(list));
    }

    [TestMethod]
    public void OddCase_OnlyHelperEvents_PreservedLosslessly()
    {
        var onlyOr = new List<TriggerCondition> { Ev(705) };
        CollectionAssert.AreEqual(new[] { 705 }, Ids(TIConditionGroups.Flatten(TIConditionGroups.Parse(onlyOr))));

        var onlyNot = new List<TriggerCondition> { Ev(706) };
        CollectionAssert.AreEqual(new[] { 706 }, Ids(TIConditionGroups.Flatten(TIConditionGroups.Parse(onlyNot))));
    }

    [TestMethod]
    public void EditOperations_AddOr_MoveGroups_Delete_ProduceExactGameLines()
    {
        var list = new List<TriggerCondition>();
        // Add first event
        TIConditionGroups.AddEventToGroup(list, 0, Ev(1, "0", "1"));
        CollectionAssert.AreEqual(new[] { 1 }, Ids(list));

        // Add OR group (like Nod 16 fortress bridge: Entered By Nod OR Entered By NodNW)
        int g2 = TIConditionGroups.AddNewOrGroup(list, Ev(1, "0", "24"));
        Assert.AreEqual(1, g2);
        CollectionAssert.AreEqual(new[] { 1, 705, 1 }, Ids(list));

        // Add third OR group
        int g3 = TIConditionGroups.AddNewOrGroup(list, Ev(1, "0", "25"));
        Assert.AreEqual(2, g3);
        CollectionAssert.AreEqual(new[] { 1, 705, 1, 705, 1 }, Ids(list));
        Assert.AreEqual("1", list[0].Parameters[1]);
        Assert.AreEqual("24", list[2].Parameters[1]);
        Assert.AreEqual("25", list[4].Parameters[1]);

        // Toggle NOT on second group's event
        Assert.IsTrue(TIConditionGroups.ToggleNot(list, 1, 0));
        CollectionAssert.AreEqual(new[] { 1, 705, 706, 1, 705, 1 }, Ids(list));

        // Move NOT-marked event from group 1 into group 0 -> group 1 disappears cleanly with its OR
        Assert.IsTrue(TIConditionGroups.MoveItemToGroup(list, 1, 0, 0));
        CollectionAssert.AreEqual(new[] { 1, 706, 1, 705, 1 }, Ids(list));

        // Move item out into a new OR group
        Assert.IsTrue(TIConditionGroups.MoveItemToGroup(list, 0, 1, -1, createNewOrGroup: true));
        CollectionAssert.AreEqual(new[] { 1, 705, 1, 705, 706, 1 }, Ids(list));

        // Clone NOT-marked event -> preserves NOT
        var cloned = TIConditionGroups.CloneItem(list, 2, 0);
        Assert.IsNotNull(cloned);
        CollectionAssert.AreEqual(new[] { 1, 705, 1, 705, 706, 1, 706, 1 }, Ids(list));

        // Delete both items in group 2 -> trailing OR is automatically removed
        Assert.IsTrue(TIConditionGroups.RemoveItem(list, 2, 1));
        Assert.IsTrue(TIConditionGroups.RemoveItem(list, 2, 0));
        CollectionAssert.AreEqual(new[] { 1, 705, 1 }, Ids(list));
    }

    [TestMethod]
    public void MoveUpAndDown_CrossesGroupBoundariesCleanly()
    {
        var list = new List<TriggerCondition> { Ev(13), Ev(705), Ev(706), Ev(30), Ev(1) };

        // Move (NOT 30) up across OR boundary into group 0
        Assert.IsTrue(TIConditionGroups.MoveItemUp(list, 1, 0));
        CollectionAssert.AreEqual(new[] { 13, 706, 30, 705, 1 }, Ids(list));

        // Move (NOT 30) back down across OR boundary into group 1
        Assert.IsTrue(TIConditionGroups.MoveItemDown(list, 0, 1));
        CollectionAssert.AreEqual(new[] { 13, 705, 706, 30, 1 }, Ids(list));
    }

    [TestMethod]
    public void IsSupported_OnlyWhenConfigHas705And706()
    {
        var config = new EditorConfig();
        Assert.IsFalse(TIConditionGroups.IsSupported(config));

        config.TriggerEventTypes[705] = new TriggerEventType(705) { Name = "OR (TI)" };
        Assert.IsFalse(TIConditionGroups.IsSupported(config));

        config.TriggerEventTypes[706] = new TriggerEventType(706) { Name = "NOT (TI)" };
        Assert.IsTrue(TIConditionGroups.IsSupported(config));
    }
}
