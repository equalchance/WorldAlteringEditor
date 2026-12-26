using MapEditorLibrary.Models;
using MapEditorLibrary.Models.Enums;
using System.Text;

namespace MapEditorLibrary.TI;

/// <summary>
/// Full-text and reference search over map triggers: matches trigger name, ID, folder,
/// note, plain-English sentence, and referenced teams, variables, waypoints, houses,
/// technos, triggers, and tags.
/// </summary>
public static class TITriggerSearch
{
    public static string BuildSearchText(
        Map map,
        Trigger trigger,
        TriggerSentenceFormatter formatter,
        TriggerAttachmentSummary? attachments = null)
    {
        if (map == null || trigger == null)
            return string.Empty;

        var sb = new StringBuilder(256);

        void Add(string s)
        {
            if (!string.IsNullOrWhiteSpace(s))
            {
                sb.Append(s);
                sb.Append(' ');
            }
        }

        Add(trigger.Name);
        Add(trigger.ID);
        Add(trigger.HouseType?.ININame);
        Add(trigger.LinkedTrigger?.Name);
        Add(trigger.LinkedTrigger?.ID);
        Add(map.TIMetadata.GetFolder(trigger));
        Add(map.TIMetadata.GetNote(trigger));

        if (formatter != null)
            Add(formatter.FormatTrigger(map, trigger, attachments));

        // Also index raw parameter IDs and resolved names for direct search by ID or name
        foreach (var cond in trigger.Conditions)
        {
            var evType = map.EditorConfig?.TriggerEventTypes.GetValueOrDefault(cond.ConditionIndex);
            Add(evType?.Name);
            int count = evType != null ? Math.Min(cond.Parameters.Length, evType.Parameters.Length) : cond.Parameters.Length;
            for (int i = 0; i < count; i++)
            {
                var pType = evType?.Parameters[i].TriggerParamType ?? TriggerParamType.Unknown;
                if (pType == TriggerParamType.Unused || (int)pType < 0)
                    continue;
                AddParamTokens(sb, map, trigger, cond.Parameters[i], pType, isAction: false);
            }
        }

        foreach (var act in trigger.Actions)
        {
            var actType = map.EditorConfig?.TriggerActionTypes.GetValueOrDefault(act.ActionIndex);
            Add(actType?.Name);
            int count = actType != null ? Math.Min(act.Parameters.Length, actType.Parameters.Length) : act.Parameters.Length;
            for (int i = 0; i < count; i++)
            {
                var pType = actType?.Parameters[i].TriggerParamType ?? TriggerParamType.Unknown;
                if (pType == TriggerParamType.Unused || (int)pType < 0)
                    continue;
                AddParamTokens(sb, map, trigger, act.Parameters[i], pType, isAction: true);
            }
        }

        return sb.ToString();
    }

    private static void AddParamTokens(StringBuilder sb, Map map, Trigger trigger, string raw, TriggerParamType pType, bool isAction)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            sb.Append(raw);
            sb.Append(' ');
        }

        string resolved = TriggerSentenceFormatter.ResolveParamValue(map, trigger, raw, pType, null, isAction);
        if (!string.IsNullOrWhiteSpace(resolved) && resolved != raw)
        {
            sb.Append(resolved);
            sb.Append(' ');
        }
    }

    public static bool Matches(string searchText, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        if (string.IsNullOrEmpty(searchText))
            return false;

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (!searchText.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }
}
