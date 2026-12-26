using MapEditorLibrary.Models;
using Rampastring.Tools;
using System.Globalization;

namespace MapEditorLibrary.TI;

/// <summary>
/// Stores TI-only trigger editor metadata (folders and per-trigger notes) in the
/// map's [TIEditorTriggers] INI section, which the game and official WAE ignore and preserve.
/// Writes nothing when a map has no folders or notes so untouched maps save identically to WAE.
/// </summary>
public sealed class TITriggerMetadataStore
{
    public const string IniSectionName = "TIEditorTriggers";
    private const string FolderListPrefix = "FolderList.";
    private const string FolderKeyPrefix = "Folder.";
    private const string NoteKeyPrefix = "Note.";

    private readonly List<string> folders = new();
    private readonly Dictionary<Trigger, string> triggerFolders = new();
    private readonly Dictionary<Trigger, string> triggerNotes = new();

    // Only keys understood at load time belong to this editor. Other tools may add their own.
    private readonly HashSet<string> owned = new(StringComparer.Ordinal);
    private Dictionary<string, string> baseline = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Folders => folders;

    public void Clear()
    {
        owned.Clear();
        baseline.Clear();
        folders.Clear();
        triggerFolders.Clear();
        triggerNotes.Clear();
    }

    public static string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        string cleaned = name.Replace("\r", " ").Replace("\n", " ").Replace(";", "").Trim();
        return cleaned;
    }

    public static string SanitizeNote(string note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return string.Empty;

        return note.Replace("\r", "").Trim();
    }

    public bool AddFolder(string folderName)
    {
        string clean = SanitizeFolderName(folderName);
        if (string.IsNullOrEmpty(clean))
            return false;

        if (FindFolderCanonical(clean) != null)
            return false;

        folders.Add(clean);
        return true;
    }

    public bool RenameFolder(string oldName, string newName)
    {
        string oldCanonical = FindFolderCanonical(oldName);
        string newClean = SanitizeFolderName(newName);
        if (oldCanonical == null || string.IsNullOrEmpty(newClean))
            return false;

        string existingNew = FindFolderCanonical(newClean);
        if (existingNew != null && !string.Equals(existingNew, oldCanonical, StringComparison.OrdinalIgnoreCase))
            return false;

        int idx = folders.IndexOf(oldCanonical);
        if (idx >= 0)
            folders[idx] = newClean;

        var toUpdate = triggerFolders
            .Where(kvp => string.Equals(kvp.Value, oldCanonical, StringComparison.OrdinalIgnoreCase))
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var t in toUpdate)
            triggerFolders[t] = newClean;

        return true;
    }

    public bool RemoveFolder(string folderName)
    {
        string canonical = FindFolderCanonical(folderName);
        if (canonical == null)
            return false;

        folders.Remove(canonical);

        var toClear = triggerFolders
            .Where(kvp => string.Equals(kvp.Value, canonical, StringComparison.OrdinalIgnoreCase))
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var t in toClear)
            triggerFolders.Remove(t);

        return true;
    }

    public string GetFolder(Trigger trigger)
    {
        if (trigger == null)
            return null;

        return triggerFolders.TryGetValue(trigger, out var folder) ? folder : null;
    }

    public void SetFolder(Trigger trigger, string folderName)
    {
        if (trigger == null)
            return;

        string clean = SanitizeFolderName(folderName);
        if (string.IsNullOrEmpty(clean))
        {
            triggerFolders.Remove(trigger);
            return;
        }

        string canonical = FindFolderCanonical(clean);
        if (canonical == null)
        {
            folders.Add(clean);
            canonical = clean;
        }

        triggerFolders[trigger] = canonical;
    }

    public string GetNote(Trigger trigger)
    {
        if (trigger == null)
            return string.Empty;

        return triggerNotes.TryGetValue(trigger, out var note) ? note : string.Empty;
    }

    public void SetNote(Trigger trigger, string note)
    {
        if (trigger == null)
            return;

        string clean = SanitizeNote(note);
        if (string.IsNullOrEmpty(clean))
            triggerNotes.Remove(trigger);
        else
            triggerNotes[trigger] = clean;
    }

    public void CopyMetadata(Trigger source, Trigger target)
    {
        if (source == null || target == null)
            return;

        string folder = GetFolder(source);
        if (!string.IsNullOrEmpty(folder))
            SetFolder(target, folder);

        string note = GetNote(source);
        if (!string.IsNullOrEmpty(note))
            SetNote(target, note);
    }

    public void RemoveTrigger(Trigger trigger)
    {
        if (trigger == null)
            return;

        triggerFolders.Remove(trigger);
        triggerNotes.Remove(trigger);
    }

    public bool HasAnyData(Map map)
    {
        if (folders.Count > 0)
            return true;

        if (map == null)
            return triggerFolders.Count > 0 || triggerNotes.Count > 0;

        foreach (var t in map.Triggers)
        {
            if (triggerFolders.ContainsKey(t) || triggerNotes.ContainsKey(t))
                return true;
        }

        return false;
    }

    public void ReadFromIni(Map map, IniFile mapIni)
    {
        Clear();
        if (map == null || mapIni == null)
            return;

        var section = mapIni.GetSection(IniSectionName);
        if (section == null)
            return;

        var triggerById = new Dictionary<string, Trigger>(StringComparer.Ordinal);
        foreach (var t in map.Triggers)
        {
            if (!string.IsNullOrEmpty(t.ID))
                triggerById[t.ID] = t;
        }

        // First read ordered folder list
        var numberedFolders = new List<(int Index, string Name)>();
        foreach (var kvp in section.Keys)
        {
            if (kvp.Key.StartsWith(FolderListPrefix, StringComparison.Ordinal))
            {
                string idxStr = kvp.Key[FolderListPrefix.Length..];
                if (int.TryParse(idxStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) &&
                    idx >= 0 && !string.IsNullOrWhiteSpace(kvp.Value))
                {
                    owned.Add(kvp.Key);
                    numberedFolders.Add((idx, kvp.Value));
                }
            }
        }

        foreach (var (_, name) in numberedFolders.OrderBy(f => f.Index))
            AddFolder(name);

        // Then read per-trigger folders and notes
        foreach (var kvp in section.Keys)
        {
            if (kvp.Key.StartsWith(FolderKeyPrefix, StringComparison.Ordinal))
            {
                string id = kvp.Key[FolderKeyPrefix.Length..];
                if (triggerById.TryGetValue(id, out var trigger))
                {
                    owned.Add(kvp.Key);
                    SetFolder(trigger, kvp.Value);
                }
            }
            else if (kvp.Key.StartsWith(NoteKeyPrefix, StringComparison.Ordinal))
            {
                string id = kvp.Key[NoteKeyPrefix.Length..];
                if (triggerById.TryGetValue(id, out var trigger))
                {
                    owned.Add(kvp.Key);
                    SetNote(trigger, UnescapeNote(kvp.Value));
                }
            }
        }
        baseline = Snapshot(map);
    }

    private Dictionary<string, string> Snapshot(Map map)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
            values[FolderListPrefix + i.ToString(CultureInfo.InvariantCulture)] = folders[i];

        foreach (var trigger in map.Triggers)
        {
            if (triggerFolders.TryGetValue(trigger, out var folder))
                values[FolderKeyPrefix + trigger.ID] = folder;
            if (triggerNotes.TryGetValue(trigger, out var note))
                values[NoteKeyPrefix + trigger.ID] = EscapeNote(note);
        }
        return values;
    }

    public string ContentKey(Map map) => System.Text.Json.JsonSerializer.Serialize(Snapshot(map));

    public void WriteToIni(Map map, IniFile mapIni)
    {
        if (map == null || mapIni == null)
            return;

        var next = Snapshot(map);
        var section = mapIni.GetSection(IniSectionName);
        if (section != null && next.Count == baseline.Count &&
            next.All(pair => baseline.TryGetValue(pair.Key, out string value) && value == pair.Value))
            return;
        if (section == null)
        {
            if (next.Count == 0)
                return;
            section = new IniSection(IniSectionName);
            mapIni.AddSection(section);
        }

        foreach (string key in owned)
            if (!next.ContainsKey(key))
                section.RemoveKey(key);
        foreach (var pair in next)
            section.SetStringValue(pair.Key, pair.Value);
        if (section.Keys.Count == 0)
            mapIni.RemoveSection(IniSectionName);

        owned.Clear();
        owned.UnionWith(next.Keys);
        baseline = next;
    }

    private string FindFolderCanonical(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
            return null;

        return folders.Find(f => string.Equals(f, folderName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static string EscapeNote(string note)
    {
        return note.Replace("\\", "\\\\").Replace("\n", "\\n").Replace(";", "\\s");
    }

    private static string UnescapeNote(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var sb = new System.Text.StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                if (raw[i + 1] == 's') { sb.Append(';'); i++; continue; }
                if (raw[i + 1] == 'n') { sb.Append('\n'); i++; continue; }
                if (raw[i + 1] == '\\') { sb.Append('\\'); i++; continue; }
            }
            sb.Append(raw[i]);
        }
        return sb.ToString();
    }
}
