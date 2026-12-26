using MapEditorLibrary.Models;

namespace MapEditorLibrary.TI;

/// <summary>
/// Parses, validates, edits, and flattens TI trigger condition groups built on
/// event 705 (OR) and event 706 (NOT) without losing odd or hand-edited layouts.
/// </summary>
public static class TIConditionGroups
{
    public const int OrEventId = 705;
    public const int NotEventId = 706;

    public sealed class ConditionItem
    {
        public TriggerCondition Condition { get; set; }
        public int ConditionIndexInList { get; set; } = -1;
        public List<TriggerCondition> NotConditions { get; } = new();
        public List<int> NotConditionIndicesInList { get; } = new();

        public int NotCount => NotConditions.Count;
        public bool IsNegated => (NotCount % 2) == 1;
        public bool IsDoubleNegated => NotCount >= 2;
        public bool IsDanglingNot => Condition == null && NotCount > 0;
    }

    public sealed class ConditionGroup
    {
        public List<ConditionItem> Items { get; } = new();
        public TriggerCondition LeadingOrCondition { get; set; }
        public int LeadingOrConditionIndex { get; set; } = -1;
        public bool IsEmpty => Items.Count == 0;
    }

    public sealed class ConditionGroupList
    {
        public List<ConditionGroup> Groups { get; } = new();
        public bool HasOr => Groups.Count > 1;

        public bool HasIssues =>
            Groups.Any(g => g.IsEmpty || g.Items.Any(i => i.IsDanglingNot || i.IsDoubleNegated));
    }

    public static bool IsSupported(EditorConfig config)
    {
        return config != null
            && config.TriggerEventTypes.ContainsKey(OrEventId)
            && config.TriggerEventTypes.ContainsKey(NotEventId);
    }

    public static TriggerCondition CreateOrCondition()
    {
        return new TriggerCondition { ConditionIndex = OrEventId };
    }

    public static TriggerCondition CreateNotCondition()
    {
        return new TriggerCondition { ConditionIndex = NotEventId };
    }

    /// <summary>
    /// Losslessly parses a flat list of trigger conditions into AND-groups separated by OR (705),
    /// attaching any preceding NOT (706) helper events to their target condition.
    /// Odd layouts (leading/trailing/consecutive ORs, dangling NOTs, double NOTs) are preserved
    /// faithfully so viewing or saving a map never corrupts them.
    /// </summary>
    public static ConditionGroupList Parse(IList<TriggerCondition> conditions)
    {
        var result = new ConditionGroupList();
        if (conditions == null || conditions.Count == 0)
            return result;

        var currentGroup = new ConditionGroup();
        result.Groups.Add(currentGroup);

        var pendingNots = new List<(TriggerCondition Cond, int Index)>();

        void FlushDanglingNots()
        {
            if (pendingNots.Count == 0)
                return;

            var dangling = new ConditionItem();
            foreach (var (cond, idx) in pendingNots)
            {
                dangling.NotConditions.Add(cond);
                dangling.NotConditionIndicesInList.Add(idx);
            }
            currentGroup.Items.Add(dangling);
            pendingNots.Clear();
        }

        for (int i = 0; i < conditions.Count; i++)
        {
            var c = conditions[i];
            if (c.ConditionIndex == OrEventId)
            {
                FlushDanglingNots();
                currentGroup = new ConditionGroup
                {
                    LeadingOrCondition = c,
                    LeadingOrConditionIndex = i
                };
                result.Groups.Add(currentGroup);
            }
            else if (c.ConditionIndex == NotEventId)
            {
                pendingNots.Add((c, i));
            }
            else
            {
                var item = new ConditionItem
                {
                    Condition = c,
                    ConditionIndexInList = i
                };
                foreach (var (cond, idx) in pendingNots)
                {
                    item.NotConditions.Add(cond);
                    item.NotConditionIndicesInList.Add(idx);
                }
                pendingNots.Clear();
                currentGroup.Items.Add(item);
            }
        }

        FlushDanglingNots();
        return result;
    }

    /// <summary>
    /// Flattens a parsed group list back into the exact flat condition list expected by the game.
    /// </summary>
    public static List<TriggerCondition> Flatten(ConditionGroupList model)
    {
        var flat = new List<TriggerCondition>();
        if (model == null || model.Groups.Count == 0)
            return flat;

        for (int g = 0; g < model.Groups.Count; g++)
        {
            var group = model.Groups[g];
            if (g > 0)
            {
                flat.Add(group.LeadingOrCondition ?? CreateOrCondition());
            }

            foreach (var item in group.Items)
            {
                foreach (var notCond in item.NotConditions)
                    flat.Add(notCond);

                if (item.Condition != null)
                    flat.Add(item.Condition);
            }
        }

        return flat;
    }

    private static void WriteBack(IList<TriggerCondition> target, ConditionGroupList model)
    {
        // A trailing NOT must stay at the end when an event is added or moved.
        foreach (var group in model.Groups)
        {
            var dangling = group.Items.FindAll(item => item.IsDanglingNot);
            group.Items.RemoveAll(item => item.IsDanglingNot);
            group.Items.AddRange(dangling);
        }
        var flat = Flatten(model);
        target.Clear();
        foreach (var c in flat)
            target.Add(c);
    }

    public static bool ToggleNot(IList<TriggerCondition> conditions, int groupIndex, int itemIndex)
    {
        var model = Parse(conditions);
        if (groupIndex < 0 || groupIndex >= model.Groups.Count)
            return false;

        var group = model.Groups[groupIndex];
        if (itemIndex < 0 || itemIndex >= group.Items.Count)
            return false;

        var item = group.Items[itemIndex];
        if (item.IsDanglingNot)
        {
            group.Items.RemoveAt(itemIndex);
            CleanupEmptyGroupsAfterRemoval(model, groupIndex);
        }
        else if (item.IsNegated)
        {
            // Negated (1, 3, ... NOTs) -> positive (0 NOTs)
            item.NotConditions.Clear();
            item.NotConditionIndicesInList.Clear();
        }
        else
        {
            // Positive (0, 2, ... NOTs) -> single NOT
            var kept = item.NotConditions.Count > 0 ? item.NotConditions[0] : CreateNotCondition();
            item.NotConditions.Clear();
            item.NotConditionIndicesInList.Clear();
            item.NotConditions.Add(kept);
        }

        WriteBack(conditions, model);
        return true;
    }

    public static void AddEventToGroup(IList<TriggerCondition> conditions, int groupIndex, TriggerCondition newCondition)
    {
        ArgumentNullException.ThrowIfNull(newCondition);

        var model = Parse(conditions);
        if (model.Groups.Count == 0)
        {
            var g = new ConditionGroup();
            g.Items.Add(new ConditionItem { Condition = newCondition });
            model.Groups.Add(g);
        }
        else
        {
            int targetGroup = Math.Clamp(groupIndex, 0, model.Groups.Count - 1);
            model.Groups[targetGroup].Items.Add(new ConditionItem { Condition = newCondition });
        }

        WriteBack(conditions, model);
    }

    /// <summary>
    /// Adds a new OR group containing <paramref name="firstCondition"/>.
    /// If the trigger currently has no events at all, adds it as group 0 without a dangling OR.
    /// Returns the index of the group where the condition was placed.
    /// </summary>
    public static int AddNewOrGroup(IList<TriggerCondition> conditions, TriggerCondition firstCondition, int afterGroupIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(firstCondition);

        var model = Parse(conditions);
        if (model.Groups.Count == 0)
        {
            var g = new ConditionGroup();
            g.Items.Add(new ConditionItem { Condition = firstCondition });
            model.Groups.Add(g);
            WriteBack(conditions, model);
            return 0;
        }

        int insertAt = afterGroupIndex >= 0 && afterGroupIndex < model.Groups.Count
            ? afterGroupIndex + 1
            : model.Groups.Count;

        var newGroup = new ConditionGroup { LeadingOrCondition = CreateOrCondition() };
        newGroup.Items.Add(new ConditionItem { Condition = firstCondition });
        model.Groups.Insert(insertAt, newGroup);

        WriteBack(conditions, model);
        return insertAt;
    }

    public static bool MoveItemToGroup(IList<TriggerCondition> conditions, int fromGroupIndex, int itemIndex, int toGroupIndex, bool createNewOrGroup = false)
    {
        var model = Parse(conditions);
        if (fromGroupIndex < 0 || fromGroupIndex >= model.Groups.Count)
            return false;

        var sourceGroup = model.Groups[fromGroupIndex];
        if (itemIndex < 0 || itemIndex >= sourceGroup.Items.Count)
            return false;

        var item = sourceGroup.Items[itemIndex];

        if (createNewOrGroup)
        {
            // Moving the sole item of a group into a brand new group would just recreate the same group.
            if (sourceGroup.Items.Count == 1 && fromGroupIndex == model.Groups.Count - 1)
                return false;

            sourceGroup.Items.RemoveAt(itemIndex);
            var newGroup = new ConditionGroup { LeadingOrCondition = CreateOrCondition() };
            newGroup.Items.Add(item);
            model.Groups.Add(newGroup);
            CleanupEmptyGroupsAfterRemoval(model, fromGroupIndex);
            WriteBack(conditions, model);
            return true;
        }

        if (toGroupIndex < 0 || toGroupIndex >= model.Groups.Count || toGroupIndex == fromGroupIndex)
            return false;

        sourceGroup.Items.RemoveAt(itemIndex);
        model.Groups[toGroupIndex].Items.Add(item);
        CleanupEmptyGroupsAfterRemoval(model, fromGroupIndex);
        WriteBack(conditions, model);
        return true;
    }

    public static bool MoveItemUp(IList<TriggerCondition> conditions, int groupIndex, int itemIndex)
    {
        var model = Parse(conditions);
        if (groupIndex < 0 || groupIndex >= model.Groups.Count)
            return false;

        var group = model.Groups[groupIndex];
        if (itemIndex < 0 || itemIndex >= group.Items.Count)
            return false;

        if (itemIndex > 0)
        {
            (group.Items[itemIndex - 1], group.Items[itemIndex]) = (group.Items[itemIndex], group.Items[itemIndex - 1]);
            WriteBack(conditions, model);
            return true;
        }

        if (groupIndex > 0)
        {
            var item = group.Items[itemIndex];
            group.Items.RemoveAt(itemIndex);
            model.Groups[groupIndex - 1].Items.Add(item);
            CleanupEmptyGroupsAfterRemoval(model, groupIndex);
            WriteBack(conditions, model);
            return true;
        }

        return false;
    }

    public static bool MoveItemDown(IList<TriggerCondition> conditions, int groupIndex, int itemIndex)
    {
        var model = Parse(conditions);
        if (groupIndex < 0 || groupIndex >= model.Groups.Count)
            return false;

        var group = model.Groups[groupIndex];
        if (itemIndex < 0 || itemIndex >= group.Items.Count)
            return false;

        if (itemIndex < group.Items.Count - 1)
        {
            (group.Items[itemIndex], group.Items[itemIndex + 1]) = (group.Items[itemIndex + 1], group.Items[itemIndex]);
            WriteBack(conditions, model);
            return true;
        }

        if (groupIndex < model.Groups.Count - 1)
        {
            var item = group.Items[itemIndex];
            group.Items.RemoveAt(itemIndex);
            model.Groups[groupIndex + 1].Items.Insert(0, item);
            CleanupEmptyGroupsAfterRemoval(model, groupIndex);
            WriteBack(conditions, model);
            return true;
        }

        return false;
    }

    public static bool RemoveItem(IList<TriggerCondition> conditions, int groupIndex, int itemIndex)
    {
        var model = Parse(conditions);
        if (groupIndex < 0 || groupIndex >= model.Groups.Count)
            return false;

        var group = model.Groups[groupIndex];
        if (itemIndex < 0 || itemIndex >= group.Items.Count)
            return false;

        group.Items.RemoveAt(itemIndex);
        CleanupEmptyGroupsAfterRemoval(model, groupIndex);
        WriteBack(conditions, model);
        return true;
    }

    public static bool RemoveEmptyGroup(IList<TriggerCondition> conditions, int groupIndex)
    {
        var model = Parse(conditions);
        if (groupIndex < 0 || groupIndex >= model.Groups.Count)
            return false;

        if (!model.Groups[groupIndex].IsEmpty)
            return false;

        model.Groups.RemoveAt(groupIndex);
        if (model.Groups.Count > 0)
            model.Groups[0].LeadingOrCondition = null;

        WriteBack(conditions, model);
        return true;
    }

    public static TriggerCondition CloneItem(IList<TriggerCondition> conditions, int groupIndex, int itemIndex)
    {
        var model = Parse(conditions);
        if (groupIndex < 0 || groupIndex >= model.Groups.Count)
            return null;

        var group = model.Groups[groupIndex];
        if (itemIndex < 0 || itemIndex >= group.Items.Count)
            return null;

        var original = group.Items[itemIndex];
        if (original.IsDanglingNot)
            return null;

        var cloneItem = new ConditionItem
        {
            Condition = original.Condition.DoClone()
        };
        for (int i = 0; i < original.NotCount; i++)
            cloneItem.NotConditions.Add(CreateNotCondition());

        group.Items.Insert(itemIndex + 1, cloneItem);
        WriteBack(conditions, model);
        return cloneItem.Condition;
    }

    public static (int GroupIndex, int ItemIndex) FindCondition(ConditionGroupList model, TriggerCondition target)
    {
        if (model == null || target == null)
            return (-1, -1);

        for (int g = 0; g < model.Groups.Count; g++)
        {
            var items = model.Groups[g].Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i].Condition, target))
                    return (g, i);
            }
        }

        return (-1, -1);
    }

    private static void CleanupEmptyGroupsAfterRemoval(ConditionGroupList model, int affectedGroupIndex)
    {
        if (affectedGroupIndex >= 0 && affectedGroupIndex < model.Groups.Count && model.Groups[affectedGroupIndex].IsEmpty)
        {
            model.Groups.RemoveAt(affectedGroupIndex);
        }

        if (model.Groups.Count > 0)
            model.Groups[0].LeadingOrCondition = null;
    }
}
