using MapEditorLibrary.Models;
using MapEditorLibrary.Models.Enums;

namespace MapEditorLibrary.TI;

public static class TITriggerReferences
{
    // Free text, numbers and Lua function names can look exactly like IDs.
    public static IEnumerable<(string[] Values, int Index, TriggerParamType Kind)> Fields(Map map, Trigger trigger)
    {
        foreach (var action in trigger.Actions)
        {
            if (!map.EditorConfig.TriggerActionTypes.TryGetValue(action.ActionIndex, out var type))
                continue;
            for (int i = 0; i < Math.Min(action.Parameters.Length, type.Parameters.Length); i++)
                if (IsReference(type.Parameters[i].TriggerParamType))
                    yield return (action.Parameters, i, type.Parameters[i].TriggerParamType);
        }
        foreach (var condition in trigger.Conditions)
        {
            if (!map.EditorConfig.TriggerEventTypes.TryGetValue(condition.ConditionIndex, out var type))
                continue;
            for (int i = 0; i < Math.Min(condition.Parameters.Length, type.Parameters.Length); i++)
                if (IsReference(type.Parameters[i].TriggerParamType))
                    yield return (condition.Parameters, i, type.Parameters[i].TriggerParamType);
        }
    }

    private static bool IsReference(TriggerParamType kind) =>
        kind is TriggerParamType.Trigger or TriggerParamType.Tag or TriggerParamType.TeamType;

    public static bool IsReferenced(Map map, Trigger trigger)
    {
        if (TriggerAttachmentSummary.ComputeForTrigger(map, trigger).Total > 0)
            return true;

        var ids = map.Tags.Where(t => t.Trigger == trigger).Select(t => t.ID).ToHashSet();
        ids.Add(trigger.ID);
        return map.Triggers.Any(t => t != trigger && (t.LinkedTrigger == trigger ||
            Fields(map, t).Any(f => ids.Contains(f.Values[f.Index]))));
    }

    public static bool PreparePaste(Map map, Trigger trigger, Tag tag, string original, string originalTag, string link)
    {
        if (trigger.HouseType == null || trigger.Conditions.Any(c => !map.EditorConfig.TriggerEventTypes.ContainsKey(c.ConditionIndex)) ||
            trigger.Actions.Any(a => !map.EditorConfig.TriggerActionTypes.ContainsKey(a.ActionIndex)))
            return false;

        if (!string.IsNullOrEmpty(link))
        {
            trigger.LinkedTrigger = link == original ? trigger : map.Triggers.Find(t => t.ID == link);
            if (trigger.LinkedTrigger == null)
                return false;
        }

        foreach (var (values, i, kind) in Fields(map, trigger))
        {
            string id = values[i];
            if (string.IsNullOrEmpty(id) || id == Constants.NoneValue1 || id == Constants.NoneValue2 || id == "0")
                continue;
            if (kind == TriggerParamType.Trigger && id == original)
                values[i] = trigger.ID;
            else if (kind == TriggerParamType.Tag && id == originalTag)
                values[i] = tag.ID;
            else if (kind == TriggerParamType.Trigger && !map.Triggers.Exists(t => t.ID == id) ||
                     kind == TriggerParamType.Tag && !map.Tags.Exists(t => t.ID == id) ||
                     kind == TriggerParamType.TeamType && !map.TeamTypes.Exists(t => t.ININame == id))
                return false;
        }
        return true;
    }
}
