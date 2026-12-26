using MapEditorLibrary.GameMath;
using MapEditorLibrary.Models;
using System.Runtime.CompilerServices;

namespace MapEditorLibrary.TI;

public sealed record TIMapProblem(string Text, AITriggerType Trigger = null, TechnoBase Object = null, bool Empty = false, Trigger MissionTrigger = null);

public static class TIMapProblems
{
    private sealed record Preview(Point2D Original, Point2D Display, int SubCell, string Type);
    private static readonly ConditionalWeakTable<TechnoBase, Preview> previews = new();
    private static readonly ConditionalWeakTable<AITriggerType, string[]> missing = new();

    public static void PreviewMove(TechnoBase obj, Point2D target, string type) =>
        previews.Add(obj, new Preview(obj.Position, target, obj is Infantry i ? (int)i.SubCell : -1, type));

    public static Point2D SavedPosition(TechnoBase obj) =>
        previews.TryGetValue(obj, out var p) && p.Display == obj.Position ? p.Original : obj.Position;

    public static int SavedSubCell(Infantry obj) =>
        previews.TryGetValue(obj, out var p) && p.Display == obj.Position ? p.SubCell : (int)obj.SubCell;

    public static void MissingTeam(AITriggerType trigger, string primary, string secondary) =>
        missing.Add(trigger, new[] { primary, secondary });

    public static string PrimaryId(AITriggerType trigger) =>
        trigger.PrimaryTeam?.ININame ?? (missing.TryGetValue(trigger, out var ids) ? ids[0] : Constants.NoneValue1);

    private static bool EmptyTeam(string id) => string.Equals(id, "<none>", StringComparison.OrdinalIgnoreCase);
    public static bool IsEmpty(AITriggerType t) => t.PrimaryTeam == null && t.SecondaryTeam == null &&
        missing.TryGetValue(t, out var ids) && EmptyTeam(ids[0]) && EmptyTeam(ids[1]);

    public static IEnumerable<TIMapProblem> List(Map map)
    {
        foreach (var t in map.AITriggerTypes)
        {
            if (t.PrimaryTeam == null)
                yield return new($"{t.Name} ({t.ININame}) - " + (IsEmpty(t) ? "empty AI trigger" : $"missing team {PrimaryId(t)}"), t, Empty: IsEmpty(t));

            if (t.SecondaryTeam == null && t.UnresolvedSecondaryId != null)
                yield return new($"{t.Name} ({t.ININame}) - missing secondary team {t.UnresolvedSecondaryId}", t);
        }

        var waypoints = map.Waypoints.Select(wp => wp.Identifier).ToHashSet();
        foreach (var trigger in map.Triggers)
        {
            for (int i = 0; i < trigger.Actions.Count; i++)
            {
                var action = trigger.Actions[i];
                // Edge and production waves ignore their placeholder waypoint.
                if (action.ActionIndex != 80 && !(action.ActionIndex == 706 && action.Parameters[4] == "0"))
                    continue;
                var code = action.Parameters[6];
                if (!TriggerSentenceFormatter.TryParseAlphaWaypoint(code, out int id) || !waypoints.Contains(id))
                    yield return new($"{trigger.Name} ({trigger.ID}) - action {i + 1} missing waypoint {code}", MissionTrigger: trigger);
            }
        }

        foreach (var obj in map.Units.Cast<TechnoBase>().Concat(map.Infantry).Concat(map.Aircraft).Concat(map.Structures))
            if (previews.TryGetValue(obj, out var p) && obj.Position == p.Display)
                yield return new($"{p.Type} outside map at {p.Original.X}, {p.Original.Y} - preview at {p.Display.X}, {p.Display.Y}", Object: obj);
    }

    public static void AcceptMove(TechnoBase obj) => previews.Remove(obj);

    public static void RemoveEmpty(Map map, IEnumerable<AITriggerType> selection)
    {
        foreach (var t in selection.ToList())
            if (IsEmpty(t) && map.AITriggerTypes.Remove(t))
                map.LoadedINI.GetSection("AITriggerTypesEnable")?.RemoveKey(t.ININame);
    }
}
