using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Models;
using MapEditorLibrary.Models.Enums;
using System.Globalization;
using System.Text;

namespace MapEditorLibrary.TI;

/// <summary>
/// Precomputed attachment counts for a trigger, so formatting or searching hundreds of triggers
/// does not scan every map object repeatedly.
/// </summary>
public readonly struct TriggerAttachmentSummary
{
    public int Structures { get; init; }
    public int Units { get; init; }
    public int Infantry { get; init; }
    public int Aircraft { get; init; }
    public int CellTags { get; init; }
    public int TeamTypes { get; init; }

    public int Total => Structures + Units + Infantry + Aircraft + CellTags + TeamTypes;

    public string Format()
    {
        var parts = new List<string>();
        if (CellTags > 0) parts.Add(CellTags == 1 ? "1 cell" : $"{CellTags} cells");
        if (Structures > 0) parts.Add(Structures == 1 ? "1 building" : $"{Structures} buildings");
        if (Units > 0) parts.Add(Units == 1 ? "1 unit" : $"{Units} units");
        if (Infantry > 0) parts.Add(Infantry == 1 ? "1 infantry" : $"{Infantry} infantry");
        if (Aircraft > 0) parts.Add(Aircraft == 1 ? "1 aircraft" : $"{Aircraft} aircraft");
        if (TeamTypes > 0) parts.Add(TeamTypes == 1 ? "1 team" : $"{TeamTypes} teams");
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    public static Dictionary<Trigger, TriggerAttachmentSummary> BuildMapIndex(Map map)
    {
        var result = new Dictionary<Trigger, TriggerAttachmentSummary>();
        if (map == null)
            return result;

        var counts = new Dictionary<Trigger, int[]>();
        int[] GetBucket(Tag tag)
        {
            if (tag?.Trigger == null)
                return null;
            if (!counts.TryGetValue(tag.Trigger, out var arr))
            {
                arr = new int[6];
                counts[tag.Trigger] = arr;
            }
            return arr;
        }

        foreach (var s in map.Structures) { var b = GetBucket(s.AttachedTag); if (b != null) b[0]++; }
        foreach (var u in map.Units) { var b = GetBucket(u.AttachedTag); if (b != null) b[1]++; }
        foreach (var i in map.Infantry) { var b = GetBucket(i.AttachedTag); if (b != null) b[2]++; }
        foreach (var a in map.Aircraft) { var b = GetBucket(a.AttachedTag); if (b != null) b[3]++; }
        foreach (var ct in map.CellTags) { var b = GetBucket(ct.Tag); if (b != null) b[4]++; }
        foreach (var tt in map.TeamTypes) { var b = GetBucket(tt.Tag); if (b != null) b[5]++; }

        foreach (var kvp in counts)
        {
            var a = kvp.Value;
            result[kvp.Key] = new TriggerAttachmentSummary
            {
                Structures = a[0],
                Units = a[1],
                Infantry = a[2],
                Aircraft = a[3],
                CellTags = a[4],
                TeamTypes = a[5]
            };
        }

        return result;
    }

    public static TriggerAttachmentSummary ComputeForTrigger(Map map, Trigger trigger)
    {
        if (map == null || trigger == null)
            return default;

        var tags = map.Tags.Where(t => t.Trigger == trigger).ToHashSet();
        if (tags.Count == 0)
            return default;

        return new TriggerAttachmentSummary
        {
            Structures = map.Structures.Count(s => s.AttachedTag != null && tags.Contains(s.AttachedTag)),
            Units = map.Units.Count(u => u.AttachedTag != null && tags.Contains(u.AttachedTag)),
            Infantry = map.Infantry.Count(i => i.AttachedTag != null && tags.Contains(i.AttachedTag)),
            Aircraft = map.Aircraft.Count(a => a.AttachedTag != null && tags.Contains(a.AttachedTag)),
            CellTags = map.CellTags.Count(ct => ct.Tag != null && tags.Contains(ct.Tag)),
            TeamTypes = map.TeamTypes.Count(tt => tt.Tag != null && tags.Contains(tt.Tag)),
        };
    }
}

/// <summary>
/// Formats a trigger into a plain-English read-only sentence with resolved parameter names,
/// OR/NOT groups, start state, difficulty, repetition, and attachment details.
/// </summary>
public sealed class TriggerSentenceFormatter
{
    private readonly TriggerSentenceConfig sentenceConfig;

    public TriggerSentenceFormatter(TriggerSentenceConfig sentenceConfig)
    {
        this.sentenceConfig = sentenceConfig ?? new TriggerSentenceConfig();
    }

    public string FormatTrigger(Map map, Trigger trigger, TriggerAttachmentSummary? precomputedAttachments = null)
    {
        if (map == null || trigger == null)
            return string.Empty;

        var sb = new StringBuilder();

        string conditionText = FormatConditions(map, trigger);
        string actionText = FormatActions(map, trigger);

        if (trigger.Conditions.Count == 0)
        {
            sb.Append("No events required. Actions: ");
            sb.Append(actionText);
            sb.Append('.');
        }
        else
        {
            sb.Append("When ");
            sb.Append(conditionText);
            sb.Append(", then: ");
            sb.Append(actionText);
            sb.Append('.');
        }

        string meta = FormatMetadata(map, trigger, precomputedAttachments);
        if (!string.IsNullOrEmpty(meta))
        {
            sb.Append(' ');
            sb.Append('[');
            sb.Append(meta);
            sb.Append(']');
        }

        return sb.ToString();
    }

    public string FormatConditions(Map map, Trigger trigger)
    {
        if (trigger.Conditions.Count == 0)
            return "no events";

        bool useGroups = TIConditionGroups.IsSupported(map.EditorConfig);
        if (!useGroups)
        {
            return string.Join(" and ", trigger.Conditions.Select(c => FormatSingleEvent(map, trigger, c, false, false)));
        }

        var groups = TIConditionGroups.Parse(trigger.Conditions);
        var groupTexts = new List<string>(groups.Groups.Count);

        foreach (var group in groups.Groups)
        {
            if (group.IsEmpty)
            {
                continue;
            }

            var itemTexts = new List<string>(group.Items.Count);
            foreach (var item in group.Items)
            {
                if (item.IsDanglingNot)
                {
                    itemTexts.Add(item.NotCount > 1 ? $"[dangling NOT x{item.NotCount}]" : "[dangling NOT]");
                }
                else
                {
                    itemTexts.Add(FormatSingleEvent(map, trigger, item.Condition, item.IsNegated, item.IsDoubleNegated));
                }
            }

            groupTexts.Add(string.Join(" and ", itemTexts));
        }

        return groupTexts.Count == 0 ? "no OR group can fire" : string.Join(", or ", groupTexts);
    }

    public string FormatSingleEvent(Map map, Trigger trigger, TriggerCondition condition, bool isNegated, bool isDoubleNegated)
    {
        if (condition == null)
            return string.Empty;

        var eventType = map.EditorConfig?.TriggerEventTypes.GetValueOrDefault(condition.ConditionIndex);

        if (condition.ConditionIndex == 700)
        {
            string formatted700 = FormatEvent700(map, trigger, condition, isNegated && !isDoubleNegated);
            return WrapNegation(formatted700, isNegated, isDoubleNegated, usedNegatedTemplate: isNegated && !isDoubleNegated);
        }

        if (condition.ConditionIndex == 703)
        {
            string formatted703 = FormatEvent703(map, trigger, condition, isNegated && !isDoubleNegated);
            return WrapNegation(formatted703, isNegated, isDoubleNegated, usedNegatedTemplate: isNegated && !isDoubleNegated);
        }

        if (condition.ConditionIndex == 60)
        {
            string g1 = ResolveParamValue(map, trigger, condition.Parameters[1], TriggerParamType.GlobalVariable, null, isAction: false);
            string g2 = ResolveParamValue(map, trigger, condition.Parameters[2], TriggerParamType.GlobalVariable, null, isAction: false);
            return WrapNegation($"global {g1} equals global {g2}", isNegated, isDoubleNegated, usedNegatedTemplate: false);
        }

        string template = null;
        bool usedNegatedTemplate = false;

        if (isNegated && !isDoubleNegated &&
            sentenceConfig.NegatedEventTemplates.TryGetValue(condition.ConditionIndex, out var negTpl))
        {
            template = negTpl;
            usedNegatedTemplate = true;
        }
        else if (sentenceConfig.EventTemplates.TryGetValue(condition.ConditionIndex, out var posTpl))
        {
            template = posTpl;
        }

        string text;
        if (template != null)
        {
            text = ExpandTemplate(template, map, trigger,
                eventType?.Parameters.Select(p => (p.TriggerParamType, p.NameOverride, p.PresetOptions)).ToArray(),
                condition.Parameters, isAction: false);
        }
        else
        {
            text = FormatEventFallback(map, trigger, condition, eventType);
        }

        return WrapNegation(text, isNegated, isDoubleNegated, usedNegatedTemplate);
    }

    private static string WrapNegation(string text, bool isNegated, bool isDoubleNegated, bool usedNegatedTemplate)
    {
        if (isDoubleNegated)
        {
            string prefix = isNegated ? "not (odd multi-NOT) " : "(double NOT) ";
            return prefix + text;
        }

        if (isNegated && !usedNegatedTemplate)
            return "not (" + text + ")";

        return text;
    }

    private static string FormatEvent700(Map map, Trigger trigger, TriggerCondition condition, bool negated)
    {
        string house = ResolveParamValue(map, trigger, condition.Parameters[1], TriggerParamType.HouseType, null, isAction: false);
        int dist = ParseInt(condition.Parameters[2], 0);
        if (dist <= 0)
            return negated ? $"no unit of {house} is near attached object" : $"a unit of {house} comes near attached object";
        return negated
            ? $"no unit of {house} is within {dist} cells of attached object"
            : $"a unit of {house} comes within {dist} cells of attached object";
    }

    private static string FormatEvent703(Map map, Trigger trigger, TriggerCondition condition, bool negated)
    {
        string house = trigger.HouseType?.ININame ?? "(no house)";
        int count = ParseInt(condition.Parameters[1], 0);
        string techno = ResolveParamValue(map, trigger, condition.Parameters[2], TriggerParamType.Techno, null, isAction: false);
        if (count == 1)
            return negated ? $"{house} owns at least 1 {techno}" : $"{house} owns no {techno}";
        return negated ? $"{house} owns at least {count} {techno}" : $"{house} owns fewer than {count} {techno}";
    }

    public string FormatActions(Map map, Trigger trigger)
    {
        if (trigger.Actions.Count == 0)
            return "do nothing";

        return string.Join("; ", trigger.Actions.Select(a => FormatSingleAction(map, trigger, a)));
    }

    public string FormatSingleAction(Map map, Trigger trigger, TriggerAction action)
    {
        if (action == null)
            return string.Empty;

        var actionType = map.EditorConfig?.TriggerActionTypes.GetValueOrDefault(action.ActionIndex);

        switch (action.ActionIndex)
        {
            case 702:
                return FormatAction702(map, trigger, action);
            case 703:
                return FormatAction703(map, trigger, action);
            case 704:
                return FormatAction704(map, trigger, action);
            case 705:
                return FormatAction705(map, trigger, action, actionType);
            case 706:
                return FormatAction706(map, trigger, action);
            case 707:
                return FormatAction707(map, trigger, action);
            case 708:
                return FormatAction708(action);
        }

        if (sentenceConfig.ActionTemplates.TryGetValue(action.ActionIndex, out var template))
        {
            return ExpandTemplate(template, map, trigger,
                actionType?.Parameters.Select(p => (p.TriggerParamType, p.NameOverride, p.PresetOptions)).ToArray(),
                action.Parameters, isAction: true);
        }

        return FormatActionFallback(map, trigger, action, actionType);
    }

    private static string FormatAction702(Map map, Trigger trigger, TriggerAction action)
    {
        string techno = ResolveParamValue(map, trigger, action.Parameters[1], TriggerParamType.Techno, null, isAction: true);
        int level = ParseInt(action.Parameters[2], 0);
        return level >= 11
            ? $"set tech level of {techno} to {level} (locked)"
            : $"set tech level of {techno} to {level}";
    }

    private static string FormatAction703(Map map, Trigger trigger, TriggerAction action)
    {
        string targetWp = ResolveParamValue(map, trigger, action.Parameters[6], TriggerParamType.WaypointZZ, null, isAction: true);
        int first = ParseInt(action.Parameters[1], 0);
        int last = ParseInt(action.Parameters[2], 0);
        return $"move waypoint {targetWp} to random waypoint from {FormatWaypoint(first)} to {FormatWaypoint(last)}";
    }

    private static string FormatAction704(Map map, Trigger trigger, TriggerAction action)
    {
        int order = ParseInt(action.Parameters[1], 0);
        int number = ParseInt(action.Parameters[2], 0);
        int player = ParseInt(action.Parameters[4], 0);
        string target = player >= 1 && player <= 8 ? $"player {player}" : (trigger.HouseType?.ININame ?? "(no house)");
        string wp = ResolveParamValue(map, trigger, action.Parameters[6], TriggerParamType.WaypointZZ, null, isAction: true);
        string house = ResolveParamValue(map, trigger, action.Parameters[3], TriggerParamType.HouseType, null, isAction: true);

        return order switch
        {
            0 => $"switch off Advanced AI for {target}",
            1 => $"switch on Advanced AI for {target}",
            2 => $"tell {target} AI to hold (only defend)",
            3 => $"tell {target} AI to attack freely",
            4 => $"tell {target} AI to attack now",
            5 => number > 0
                ? $"tell {target} AI to attack waypoint {wp} with {number}% of army"
                : $"tell {target} AI to attack waypoint {wp} with whole army",
            6 => $"tell {target} AI to attack {house}",
            7 => $"call {target} AI attacks back",
            8 => $"tell {target} AI to wait at waypoint {wp}",
            9 => $"tell {target} AI to wait at base",
            10 => $"set {target} AI level to {FormatAiDifficultyLevel(number)}",
            11 => $"let {target} AI take the units of the map",
            _ => $"AI command #{order} for {target}"
        };
    }

    private static string FormatAiDifficultyLevel(int level) => level switch
    {
        0 => "Beginner",
        1 => "Easy",
        2 => "Medium",
        3 => "Hard",
        4 => "Brutal",
        _ => level.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatAction705(Map map, Trigger trigger, TriggerAction action, TriggerActionType actionType)
    {
        var presets = actionType?.Parameters.Length > 1 ? actionType.Parameters[1]?.PresetOptions : null;
        string personality = ResolveParamValue(map, trigger, action.Parameters[1], TriggerParamType.Number, presets, isAction: true);
        int player = ParseInt(action.Parameters[2], 0);
        string target = player >= 1 && player <= 8 ? $"player {player}" : (trigger.HouseType?.ININame ?? "(no house)");
        return $"set AI personality of {target} to {personality}";
    }

    private static string FormatAction706(Map map, Trigger trigger, TriggerAction action)
    {
        string team = ResolveParamValue(map, trigger, action.Parameters[1], TriggerParamType.TeamType, null, isAction: true);
        int seconds = ParseInt(action.Parameters[2], 0);
        int when = ParseInt(action.Parameters[3], 0);
        int how = ParseInt(action.Parameters[4], 0);
        int waves = ParseInt(action.Parameters[5], 0);
        string wp = ResolveParamValue(map, trigger, action.Parameters[6], TriggerParamType.WaypointZZ, null, isAction: true);

        int low = seconds / 2;
        int high = (seconds * 3) / 2;
        string timing = when switch
        {
            1 => $"every {low} to {high} seconds",
            2 => $"every {seconds} seconds after the last one is gone",
            3 => $"every {low} to {high} seconds after the last one is gone",
            _ => $"every {seconds} seconds"
        };

        string spawn = how switch
        {
            1 => "from the edge of the map",
            2 => "from the base",
            _ => $"at waypoint {wp}"
        };

        string waveText = waves <= 0 ? "without end" : (waves == 1 ? "1 wave" : $"{waves} waves");
        return $"send team {team} {timing} {spawn}, {waveText}";
    }

    private static string FormatAction707(Map map, Trigger trigger, TriggerAction action)
    {
        string team = ResolveParamValue(map, trigger, action.Parameters[1], TriggerParamType.TeamType, null, isAction: true);
        int which = ParseInt(action.Parameters[2], 0);
        string house = ResolveParamValue(map, trigger, action.Parameters[3], TriggerParamType.HouseType, null, isAction: true);

        return which switch
        {
            1 => $"stop sending all teams of the house of {team}",
            2 => $"stop sending all teams of {house}",
            _ => $"stop sending team {team}"
        };
    }

    private static string FormatAction708(TriggerAction action)
    {
        string fn = action.Parameters[1]?.Trim() ?? string.Empty;
        return string.IsNullOrEmpty(fn) ? "run Lua function (none)" : $"run Lua function '{fn}'";
    }

    /// <summary>
    /// Builds a short parameter summary to display behind an event or action name in list boxes.
    /// </summary>
    public static string FormatEventShortSummary(Map map, Trigger trigger, TriggerCondition condition)
    {
        if (map == null || condition == null)
            return string.Empty;

        var eventType = map.EditorConfig?.TriggerEventTypes.GetValueOrDefault(condition.ConditionIndex);
        if (eventType == null)
            return string.Empty;

        var parts = new List<string>();
        int count = Math.Min(condition.Parameters.Length, eventType.Parameters.Length);
        for (int i = 0; i < count; i++)
        {
            var p = eventType.Parameters[i];
            if (p == null || p.TriggerParamType == TriggerParamType.Unused || (int)p.TriggerParamType < 0)
                continue;

            string raw = condition.Parameters[i];
            if (condition.ConditionIndex == 700 && i == 2 && ParseInt(raw, 0) == 0)
                continue;

            string resolved = ResolveShortParam(map, trigger, raw, p.TriggerParamType, p.PresetOptions, isAction: false);
            if (string.IsNullOrEmpty(resolved))
                continue;

            if ((condition.ConditionIndex == 13 || condition.ConditionIndex == 47) && i == 1)
                resolved += "s";
            else if (condition.ConditionIndex == 700 && i == 2)
                resolved += " cells";

            parts.Add(resolved);
        }

        return string.Join(", ", parts);
    }

    /// <summary>
    /// Builds a short parameter summary to display behind an action name in list boxes.
    /// </summary>
    public static string FormatActionShortSummary(Map map, Trigger trigger, TriggerAction action)
    {
        if (map == null || action == null)
            return string.Empty;

        var actionType = map.EditorConfig?.TriggerActionTypes.GetValueOrDefault(action.ActionIndex);
        if (actionType == null)
            return string.Empty;

        if (action.ActionIndex == 706)
        {
            string team = ResolveShortParam(map, trigger, action.Parameters[1], TriggerParamType.TeamType, null, isAction: true);
            int how = ParseInt(action.Parameters[4], 0);
            if (how == 0)
            {
                string wp = ResolveShortParam(map, trigger, action.Parameters[6], TriggerParamType.WaypointZZ, null, isAction: true);
                return string.IsNullOrEmpty(wp) ? team : $"{team} @ {wp}";
            }
            return how == 1 ? $"{team} (edge)" : $"{team} (base)";
        }

        if (action.ActionIndex == 707)
        {
            int which = ParseInt(action.Parameters[2], 0);
            if (which == 2)
                return ResolveShortParam(map, trigger, action.Parameters[3], TriggerParamType.HouseType, null, isAction: true);
            return ResolveShortParam(map, trigger, action.Parameters[1], TriggerParamType.TeamType, null, isAction: true);
        }

        if (action.ActionIndex == 704)
        {
            var presets = actionType.Parameters[1]?.PresetOptions;
            string orderText = ResolveShortParam(map, trigger, action.Parameters[1], TriggerParamType.Number, presets, isAction: true);
            int order = ParseInt(action.Parameters[1], 0);
            if (order == 5 || order == 8)
            {
                string wp = ResolveShortParam(map, trigger, action.Parameters[6], TriggerParamType.WaypointZZ, null, isAction: true);
                return $"{orderText} @ {wp}";
            }
            if (order == 6)
                return $"{orderText} {ResolveShortParam(map, trigger, action.Parameters[3], TriggerParamType.HouseType, null, isAction: true)}";
            if (order == 10)
                return $"{orderText}: {FormatAiDifficultyLevel(ParseInt(action.Parameters[2], 0))}";
            return orderText;
        }

        if (action.ActionIndex == 708)
            return action.Parameters[1]?.Trim() ?? string.Empty;

        var parts = new List<string>();
        string waypointPart = null;
        int count = Math.Min(action.Parameters.Length, actionType.Parameters.Length);
        for (int i = 0; i < count; i++)
        {
            var p = actionType.Parameters[i];
            if (p == null || p.TriggerParamType == TriggerParamType.Unused || (int)p.TriggerParamType < 0)
                continue;

            // Skip optional trailing Vinifera color/duration params on TextTrigger when 0
            if (action.ActionIndex == 11 && i >= 2)
                continue;
            if (action.ActionIndex == 17 && i >= 2 && ParseInt(action.Parameters[i], 0) == 0)
                continue;

            string resolved = ResolveShortParam(map, trigger, action.Parameters[i], p.TriggerParamType, p.PresetOptions, isAction: true);
            if (string.IsNullOrEmpty(resolved))
                continue;

            if (p.TriggerParamType == TriggerParamType.WaypointZZ)
                waypointPart = resolved;
            else
                parts.Add(resolved);
        }

        if (!string.IsNullOrEmpty(waypointPart))
        {
            if (parts.Count == 0)
                return waypointPart;
            return $"{string.Join(", ", parts)} @ {waypointPart}";
        }

        return string.Join(", ", parts);
    }

    private static string ResolveShortParam(
        Map map,
        Trigger currentTrigger,
        string rawValue,
        TriggerParamType paramType,
        List<string> presetOptions,
        bool isAction)
    {
        if (paramType == TriggerParamType.WaypointZZ)
        {
            if (int.TryParse(rawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) && n >= 0)
                return Helpers.WaypointNumberToAlphabeticalString(n);
            return rawValue?.Trim() ?? string.Empty;
        }

        if (paramType == TriggerParamType.Waypoint)
        {
            if (int.TryParse(rawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) && n >= 0)
            {
                string alpha = Helpers.WaypointNumberToAlphabeticalString(n);
                return string.IsNullOrEmpty(alpha) ? n.ToString(CultureInfo.InvariantCulture) : alpha;
            }
            return rawValue?.Trim() ?? string.Empty;
        }

        string full = ResolveParamValue(map, currentTrigger, rawValue, paramType, presetOptions, isAction);
        if (paramType != TriggerParamType.Text && full.Length >= 2 && full[0] == '\'' && full[^1] == '\'')
            return full[1..^1];
        if (paramType == TriggerParamType.Trigger && full.StartsWith("trigger '", StringComparison.Ordinal) && full.EndsWith('\''))
            return full[9..^1];
        return full;
    }

    private static int ParseInt(string value, int fallback)
        => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private string FormatEventFallback(Map map, Trigger trigger, TriggerCondition condition, TriggerEventType eventType)
    {
        if (eventType == null)
            return $"Unknown event #{condition.ConditionIndex}";

        var parts = new List<string>();
        int count = Math.Min(condition.Parameters.Length, eventType.Parameters.Length);
        for (int i = 0; i < count; i++)
        {
            var p = eventType.Parameters[i];
            if (p.TriggerParamType == TriggerParamType.Unused || (int)p.TriggerParamType < 0)
                continue;

            string label = string.IsNullOrWhiteSpace(p.NameOverride) ? p.TriggerParamType.ToString() : p.NameOverride;
            string val = ResolveParamValue(map, trigger, condition.Parameters[i], p.TriggerParamType, p.PresetOptions, isAction: false);
            parts.Add($"{label}: {val}");
        }

        return parts.Count == 0 ? eventType.Name : $"{eventType.Name} ({string.Join(", ", parts)})";
    }

    private string FormatActionFallback(Map map, Trigger trigger, TriggerAction action, TriggerActionType actionType)
    {
        if (actionType == null)
            return $"Unknown action #{action.ActionIndex}";

        var parts = new List<string>();
        int count = Math.Min(action.Parameters.Length, actionType.Parameters.Length);
        for (int i = 0; i < count; i++)
        {
            var p = actionType.Parameters[i];
            if (p.TriggerParamType == TriggerParamType.Unused || (int)p.TriggerParamType < 0)
                continue;

            string label = string.IsNullOrWhiteSpace(p.NameOverride) ? p.TriggerParamType.ToString() : p.NameOverride;
            string val = ResolveParamValue(map, trigger, action.Parameters[i], p.TriggerParamType, p.PresetOptions, isAction: true);
            parts.Add($"{label}: {val}");
        }

        return parts.Count == 0 ? actionType.Name : $"{actionType.Name} ({string.Join(", ", parts)})";
    }

    private string ExpandTemplate(
        string template,
        Map map,
        Trigger trigger,
        (TriggerParamType Type, string NameOverride, List<string> Presets)[] paramDefs,
        string[] rawValues,
        bool isAction)
    {
        string result = template.Replace("{House}", trigger.HouseType?.ININame ?? "(no house)", StringComparison.Ordinal);

        for (int i = 0; i < rawValues.Length; i++)
        {
            string placeholder = $"{{P{i + 1}}}";
            if (!result.Contains(placeholder, StringComparison.Ordinal))
                continue;

            TriggerParamType pType = paramDefs != null && i < paramDefs.Length ? paramDefs[i].Type : TriggerParamType.Unknown;
            List<string> presets = paramDefs != null && i < paramDefs.Length ? paramDefs[i].Presets : null;
            string resolved = ResolveParamValue(map, trigger, rawValues[i], pType, presets, isAction);
            result = result.Replace(placeholder, resolved, StringComparison.Ordinal);
        }

        return result;
    }

    public static string ResolveParamValue(
        Map map,
        Trigger currentTrigger,
        string rawValue,
        TriggerParamType paramType,
        List<string> presetOptions,
        bool isAction)
    {
        rawValue ??= string.Empty;
        bool isInt = int.TryParse(rawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int intVal);

        if (presetOptions != null && presetOptions.Count > 0 && isInt)
        {
            string prefix = intVal.ToString(CultureInfo.InvariantCulture);
            string match = presetOptions.Find(o => o == prefix || o.StartsWith(prefix + " ", StringComparison.Ordinal));
            if (match != null)
            {
                int spaceIdx = match.IndexOf(' ');
                return spaceIdx > 0 && spaceIdx + 1 < match.Length ? match[(spaceIdx + 1)..].Trim() : match;
            }
        }

        switch (paramType)
        {
            case TriggerParamType.HouseType:
                if (!isInt)
                    return rawValue;
                if (intVal == -1)
                    return isAction ? (currentTrigger?.HouseType?.ININame ?? "trigger house") : "any house";
                if (intVal == -4)
                    return "any human player";
                if (intVal == 8997)
                    return "triggering house";
                var ht = map.FindHouseType(intVal);
                return ht != null ? ht.ININame : $"house #{intVal}";

            case TriggerParamType.House:
                if (!isInt)
                    return rawValue;
                if (intVal == -1)
                    return isAction ? (currentTrigger?.HouseType?.ININame ?? "trigger house") : "any house";
                if (intVal == -4)
                    return "any human player";
                if (intVal == 8997)
                    return "triggering house";
                var houses = map.GetHouses();
                return intVal >= 0 && intVal < houses.Count ? houses[intVal].ININame : $"house #{intVal}";

            case TriggerParamType.TeamType:
                if (string.IsNullOrWhiteSpace(rawValue) || rawValue == "0")
                    return "(no team)";
                var tt = map.TeamTypes.Find(t => t.ININame == rawValue) ?? map.Rules?.TeamTypes.Find(t => t.ININame == rawValue);
                if (tt == null)
                    return $"(missing team {rawValue})";
                return string.IsNullOrWhiteSpace(tt.Name) ? $"'{tt.ININame}'" : $"'{tt.Name}'";

            case TriggerParamType.Trigger:
                if (currentTrigger != null && rawValue == currentTrigger.ID)
                    return "this trigger";
                var other = map.Triggers.Find(t => t.ID == rawValue);
                if (other == null)
                    return $"(missing trigger {rawValue})";
                return string.IsNullOrWhiteSpace(other.Name) ? $"trigger '{other.ID}'" : $"trigger '{other.Name}'";

            case TriggerParamType.Tag:
                var tag = map.Tags.Find(t => t.ID == rawValue);
                if (tag == null)
                    return $"(missing tag {rawValue})";
                return string.IsNullOrWhiteSpace(tag.Name) ? $"'{tag.ID}'" : $"'{tag.Name}'";

            case TriggerParamType.LocalVariable:
                if (!isInt)
                    return rawValue;
                var lv = map.LocalVariables.Find(v => v.Index == intVal);
                return lv != null && !string.IsNullOrWhiteSpace(lv.Name) ? $"'{lv.Name}'" : $"#{intVal}";

            case TriggerParamType.GlobalVariable:
                if (!isInt)
                    return rawValue;
                var gv = map.Rules?.GlobalVariables.Find(v => v.Index == intVal);
                return gv != null && !string.IsNullOrWhiteSpace(gv.Name) ? $"'{gv.Name}'" : $"#{intVal}";

            case TriggerParamType.Waypoint:
                if (!isInt || intVal < 0)
                    return rawValue;
                return FormatWaypoint(intVal);

            case TriggerParamType.WaypointZZ:
                if (isInt && intVal >= 0)
                    return FormatWaypoint(intVal);
                if (TryParseAlphaWaypoint(rawValue, out int wpNum))
                    return FormatWaypoint(wpNum);
                return rawValue;

            case TriggerParamType.Techno:
                if (string.IsNullOrWhiteSpace(rawValue))
                    return "(none)";
                var techno = map.GetAllTechnoTypes().Find(t => t.ININame == rawValue);
                return techno != null ? techno.GetEditorDisplayName() : rawValue;

            case TriggerParamType.BuildingName:
                var bByName = map.Rules?.BuildingTypes.Find(b => b.ININame == rawValue);
                return bByName != null ? bByName.GetEditorDisplayName() : rawValue;

            case TriggerParamType.Building:
                return ResolveIndexedTechno(map.Rules?.BuildingTypes, isInt, intVal, rawValue, "building");
            case TriggerParamType.Unit:
                return ResolveIndexedTechno(map.Rules?.UnitTypes, isInt, intVal, rawValue, "unit");
            case TriggerParamType.Infantry:
                return ResolveIndexedTechno(map.Rules?.InfantryTypes, isInt, intVal, rawValue, "infantry");
            case TriggerParamType.Aircraft:
                return ResolveIndexedTechno(map.Rules?.AircraftTypes, isInt, intVal, rawValue, "aircraft");

            case TriggerParamType.SuperWeapon:
                if (isInt && map.Rules != null && intVal >= 0 && intVal < map.Rules.SuperWeaponTypes.Count)
                    return map.Rules.SuperWeaponTypes[intVal].GetDisplayStringWithoutIndex();
                return $"superweapon #{rawValue}";

            case TriggerParamType.SuperWeaponName:
                var sw = map.Rules?.SuperWeaponTypes.Find(s => s.ININame.Equals(rawValue, StringComparison.Ordinal));
                return sw != null ? sw.GetDisplayStringWithoutIndex() : rawValue;

            case TriggerParamType.Text:
                if (!isInt)
                    return rawValue;
                string line = map.Rules?.TutorialLines?.GetStringByIdOrEmptyString(intVal);
                if (string.IsNullOrWhiteSpace(line))
                    return $"#{intVal}";
                const int maxLen = 45;
                if (line.Length > maxLen)
                    line = line[..(maxLen - 3)] + "...";
                return $"'{line}'";

            case TriggerParamType.Theme:
                if (!isInt)
                    return rawValue;
                var theme = map.Rules?.Themes?.Get(intVal);
                return theme != null ? $"'{theme.Name}'" : $"theme #{intVal}";

            case TriggerParamType.Speech:
                if (Constants.IsRA2YR)
                    return rawValue;
                if (isInt)
                {
                    var speech = map.EditorConfig?.Speeches?.Get(intVal);
                    if (speech != null)
                        return $"'{speech.Name}'";
                }
                return $"speech #{rawValue}";

            case TriggerParamType.Sound:
                if (Constants.IsRA2YR)
                    return rawValue;
                if (isInt)
                {
                    var sound = map.Rules?.Sounds?.Get(intVal);
                    if (sound != null)
                        return $"'{sound.Name}'";
                }
                return $"sound #{rawValue}";

            case TriggerParamType.Animation:
                if (isInt && map.Rules != null && intVal >= 0 && intVal < map.Rules.AnimTypes.Count)
                    return map.Rules.AnimTypes[intVal].ININame;
                return $"anim #{rawValue}";

            case TriggerParamType.ParticleSystem:
                if (isInt && map.Rules != null && intVal >= 0 && intVal < map.Rules.ParticleSystemTypes.Count)
                    return map.Rules.ParticleSystemTypes[intVal].ININame;
                return rawValue;

            case TriggerParamType.Color:
                if (isInt && map.Rules != null)
                {
                    var color = map.Rules.Colors.Find(c => c.Index == intVal);
                    if (color != null)
                        return color.Name;
                }
                return rawValue;

            case TriggerParamType.Float:
                if (isInt)
                {
                    float f = BitConverter.ToSingle(BitConverter.GetBytes(intVal));
                    return f.ToString("0.##", CultureInfo.InvariantCulture);
                }
                return rawValue;

            case TriggerParamType.Weapon:
                if (isInt && map.Rules?.Weapons != null && intVal >= 0 && intVal < map.Rules.Weapons.Count)
                    return map.Rules.Weapons[intVal].ININame;
                return $"weapon #{rawValue}";

            case TriggerParamType.SpotlightBehaviour:
                if (isInt)
                {
                    return intVal switch
                    {
                        0 => "no spotlight",
                        1 => "normal",
                        2 => "circle",
                        3 => "follow unit",
                        _ => rawValue
                    };
                }
                return rawValue;

            case TriggerParamType.Quarry:
                if (isInt)
                {
                    return intVal switch
                    {
                        0 => "anything",
                        1 => "buildings",
                        2 => "harvesters",
                        3 => "infantry",
                        4 => "vehicles",
                        5 => "factories",
                        6 => "defenses",
                        7 => "threats",
                        8 => "power plants",
                        _ => rawValue
                    };
                }
                return rawValue;

            case TriggerParamType.Boolean:
                if (isInt)
                    return intVal != 0 ? "on" : "off";
                return rawValue;

            default:
                return string.IsNullOrEmpty(rawValue) ? "0" : rawValue;
        }
    }

    private static string ResolveIndexedTechno<T>(List<T> list, bool isInt, int intVal, string rawValue, string kind) where T : TechnoType
    {
        if (isInt && list != null && intVal >= 0 && intVal < list.Count)
            return list[intVal].GetEditorDisplayName();
        return $"{kind} #{rawValue}";
    }

    public static string FormatWaypoint(int waypointNumber)
    {
        string alpha = Helpers.WaypointNumberToAlphabeticalString(waypointNumber);
        return string.IsNullOrEmpty(alpha) ? waypointNumber.ToString(CultureInfo.InvariantCulture) : $"{alpha} ({waypointNumber})";
    }

    public static bool TryParseAlphaWaypoint(string value, out int waypointNumber)
    {
        waypointNumber = -1;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string upper = value.Trim().ToUpperInvariant();
        foreach (char c in upper)
        {
            if (c is < 'A' or > 'Z')
                return false;
        }

        waypointNumber = Helpers.GetWaypointNumberFromAlphabeticalString(upper);
        return waypointNumber >= 0;
    }

    private static string FormatMetadata(Map map, Trigger trigger, TriggerAttachmentSummary? precomputedAttachments)
    {
        var parts = new List<string>();

        if (trigger.Disabled)
            parts.Add("Off at start");

        var tag = map.Tags.Find(t => t.Trigger == trigger);
        if (tag == null)
        {
            parts.Add("No tag");
        }
        else
        {
            parts.Add(tag.Repeating switch
            {
                0 => "Once",
                1 => "Once (all attached)",
                2 => "Repeating",
                _ => $"Type {tag.Repeating}"
            });
        }

        if (!trigger.Easy || !trigger.Normal || !trigger.Hard)
        {
            var diffs = new List<string>();
            if (trigger.Easy) diffs.Add("Easy");
            if (trigger.Normal) diffs.Add("Medium");
            if (trigger.Hard) diffs.Add("Hard");
            parts.Add(diffs.Count == 0 ? "No difficulty enabled" : string.Join("/", diffs) + " only");
        }

        var attached = precomputedAttachments ?? TriggerAttachmentSummary.ComputeForTrigger(map, trigger);
        if (attached.Total > 0)
            parts.Add("Attached: " + attached.Format());

        if (trigger.LinkedTrigger != null)
        {
            string linkedName = string.IsNullOrWhiteSpace(trigger.LinkedTrigger.Name)
                ? trigger.LinkedTrigger.ID
                : trigger.LinkedTrigger.Name;
            parts.Add($"Linked -> '{linkedName}'");
        }

        return string.Join(" | ", parts);
    }
}
