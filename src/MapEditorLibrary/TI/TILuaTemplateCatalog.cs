using System.Text;

namespace MapEditorLibrary.TI;

public sealed class TILuaTemplate
{
    public string FileName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string WhatItShows { get; init; } = string.Empty;
    public string ChangeNotes { get; init; } = string.Empty;
    public string RawText { get; init; } = string.Empty;
    public string InsertableCode { get; init; } = string.Empty;
    public IReadOnlyList<string> DefinedFunctions { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Loads example Lua script templates from Config/LuaTemplates/*.lua
/// (falling back to Config/Default/LuaTemplates/*.lua).
/// </summary>
public static class TILuaTemplateCatalog
{
    public const string TemplatesFolderName = "LuaTemplates";

    public static string ResolveTemplatesDirectory()
    {
        string customDir = Path.Combine(Environment.CurrentDirectory, "Config", TemplatesFolderName);
        if (Directory.Exists(customDir))
            return customDir;

        string defaultDir = Path.Combine(Environment.CurrentDirectory, "Config", "Default", TemplatesFolderName);
        if (Directory.Exists(defaultDir))
            return defaultDir;

        string baseDefault = Path.Combine(AppContext.BaseDirectory, "Config", "Default", TemplatesFolderName);
        if (Directory.Exists(baseDefault))
            return baseDefault;

        return null;
    }

    public static List<TILuaTemplate> LoadFromConfigDir()
    {
        string dir = ResolveTemplatesDirectory();
        return LoadFromDirectory(dir);
    }

    public static List<TILuaTemplate> LoadFromDirectory(string directory)
    {
        var list = new List<TILuaTemplate>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return list;

        foreach (string path in Directory.EnumerateFiles(directory, "*.lua", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                list.Add(Parse(Path.GetFileName(path), raw));
            }
            catch
            {
                // Skip unreadable files rather than failing the whole window
            }
        }

        return list;
    }

    public static TILuaTemplate Parse(string fileName, string rawText)
    {
        string normalized = TILuaScriptStorage.NormalizeForEditor(rawText ?? string.Empty);
        string[] lines = normalized.Split('\n');

        string title = Path.GetFileNameWithoutExtension(fileName ?? "example");
        string whatItShows = string.Empty;
        var changeLines = new List<string>();
        var bodyLines = new List<string>();

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (i == 0 && TryStripPrefix(trimmed, "-- Title:", out string t))
            {
                title = t;
                continue;
            }
            if (i <= 2 && string.IsNullOrEmpty(whatItShows) && TryStripPrefix(trimmed, "-- What it shows:", out string w))
            {
                whatItShows = w;
                continue;
            }
            if (TryStripPrefix(trimmed, "-- Change:", out string c))
            {
                changeLines.Add(c);
                // Keep -- Change: comment in the inserted code so the mapper sees what to adjust
                bodyLines.Add(line);
                continue;
            }

            bodyLines.Add(line);
        }

        // Trim leading blank lines from body
        while (bodyLines.Count > 0 && string.IsNullOrWhiteSpace(bodyLines[0]))
            bodyLines.RemoveAt(0);

        string insertable = string.Join("\n", bodyLines).TrimEnd('\n');
        var definedFns = TILuaAnalyzer.ExtractTopLevelFunctionNames(insertable);

        return new TILuaTemplate
        {
            FileName = fileName ?? string.Empty,
            Title = title,
            WhatItShows = whatItShows,
            ChangeNotes = string.Join("\n", changeLines),
            RawText = normalized,
            InsertableCode = insertable,
            DefinedFunctions = definedFns
        };
    }

    private static bool TryStripPrefix(string line, string prefix, out string value)
    {
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = line[prefix.Length..].Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }
}
