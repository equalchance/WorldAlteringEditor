using MapEditorLibrary.Models;
using Rampastring.Tools;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MapEditorLibrary.TI;

/// <summary>
/// Reads and writes a map's embedded Lua script in the [LuaScript] INI section,
/// matching the exact encoding used by the game engine and the WAE load/save scripts.
/// </summary>
public static class TILuaScriptStorage
{
    public const string SectionName = "LuaScript";
    public const int MaxEncodedLineUtf8Bytes = 2000;

    public static bool HasScript(Map map)
    {
        return HasScript(map?.LoadedINI);
    }

    public static bool HasScript(IniFile ini)
    {
        var section = ini?.GetSection(SectionName);
        return section != null && section.Keys.Count > 0;
    }

    public static string ReadFromMap(Map map)
    {
        return ReadFromIni(map?.LoadedINI);
    }

    public static string ReadFromIni(IniFile ini)
    {
        var section = ini?.GetSection(SectionName);
        if (section == null || section.Keys.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        bool first = true;
        foreach (var pair in section.Keys)
        {
            if (!first)
                sb.Append('\n');
            first = false;

            string raw = pair.Value ?? string.Empty;
            string line = raw.StartsWith("|", StringComparison.Ordinal) ? raw[1..] : raw;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '~' && i + 1 < line.Length && (line[i + 1] == ',' || line[i + 1] == '~'))
                    sb.Append(line[++i] == ',' ? ';' : '~');
                else
                    sb.Append(line[i]);
            }
        }

        return sb.ToString();
    }

    public static bool TryEncodeLines(string scriptText, out List<string> encodedLines, out string error)
    {
        encodedLines = new List<string>();
        error = null;

        string normalized = NormalizeForEditor(scriptText).TrimEnd('\n');
        if (normalized.Length == 0)
            return true;

        string[] lines = normalized.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string encoded = "|" + lines[i].TrimEnd().Replace("~", "~~", StringComparison.Ordinal).Replace(";", "~,", StringComparison.Ordinal);
            int byteCount = Encoding.UTF8.GetByteCount(encoded);
            if (byteCount > MaxEncodedLineUtf8Bytes)
            {
                error = $"Line {i + 1} of the script is too long ({byteCount} bytes; maximum is {MaxEncodedLineUtf8Bytes}). Nothing was changed.";
                encodedLines.Clear();
                return false;
            }
            encodedLines.Add(encoded);
        }

        return true;
    }

    public static bool WriteToMap(Map map, string scriptText, out string error)
    {
        if (map?.LoadedINI == null)
        {
            error = "No map is loaded.";
            return false;
        }

        return WriteToIni(map.LoadedINI, scriptText, out error);
    }

    public static bool WriteToIni(IniFile ini, string scriptText, out string error)
    {
        if (ini == null)
        {
            error = "No INI file is available.";
            return false;
        }

        if (!TryEncodeLines(scriptText, out var encodedLines, out error))
            return false;

        ini.RemoveSection(SectionName);
        if (encodedLines.Count == 0)
            return true;

        var section = new IniSection(SectionName);
        for (int i = 0; i < encodedLines.Count; i++)
            section.AddKey((i + 1).ToString(CultureInfo.InvariantCulture), encodedLines[i]);

        ini.AddSection(section);
        return true;
    }

    public static string NormalizeForEditor(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
    }

    public static string NormalizeForFile(string text)
    {
        string normalized = NormalizeForEditor(text).TrimEnd('\n');
        if (normalized.Length == 0)
            return string.Empty;

        return normalized.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
    }

    public static string ComputeContentHash(string scriptText)
    {
        string canonical = NormalizeForEditor(scriptText).TrimEnd('\n');
        byte[] bytes = Encoding.UTF8.GetBytes(canonical);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
