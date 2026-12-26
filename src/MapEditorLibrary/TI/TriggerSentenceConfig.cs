using Rampastring.Tools;
using System.Globalization;

namespace MapEditorLibrary.TI;

/// <summary>
/// Loads natural-language sentence templates for trigger events and actions from
/// Config/TriggerSentences.ini (falling back to Config/Default/TriggerSentences.ini).
/// </summary>
public sealed class TriggerSentenceConfig
{
    public const string ConfigFileName = "TriggerSentences.ini";

    public Dictionary<int, string> EventTemplates { get; } = new();
    public Dictionary<int, string> NegatedEventTemplates { get; } = new();
    public Dictionary<int, string> ActionTemplates { get; } = new();

    public static TriggerSentenceConfig LoadFromConfigDir()
    {
        string customPath = Path.Combine(Environment.CurrentDirectory, "Config", ConfigFileName);
        string defaultPath = Path.Combine(Environment.CurrentDirectory, "Config", "Default", ConfigFileName);

        var config = new TriggerSentenceConfig();

        foreach (string path in new[] { defaultPath, customPath })
        {
            try
            {
                if (File.Exists(path))
                    config.MergeFromIni(new IniFile(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                Logger.Log($"Cannot read {path}: {ex.Message}");
            }
        }

        return config;
    }

    public static TriggerSentenceConfig LoadFromIni(IniFile iniFile)
    {
        var config = new TriggerSentenceConfig();
        if (iniFile != null)
            config.MergeFromIni(iniFile);
        return config;
    }

    public void MergeFromIni(IniFile iniFile)
    {
        if (iniFile == null)
            return;

        ReadSection(iniFile, "Events", EventTemplates);
        ReadSection(iniFile, "EventsNot", NegatedEventTemplates);
        ReadSection(iniFile, "Actions", ActionTemplates);
    }

    private static void ReadSection(IniFile iniFile, string sectionName, Dictionary<int, string> target)
    {
        var section = iniFile.GetSection(sectionName);
        if (section == null)
            return;

        foreach (var kvp in section.Keys)
        {
            if (int.TryParse(kvp.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
                !string.IsNullOrWhiteSpace(kvp.Value))
            {
                int limit = sectionName == "Actions" ? Models.TriggerAction.PARAM_COUNT : Models.TriggerCondition.MAX_PARAM_COUNT;
                var matches = System.Text.RegularExpressions.Regex.Matches(kvp.Value, @"\{P([^}]*)\}");
                if (matches.Any(m => !int.TryParse(m.Groups[1].Value, out int n) || n < 1 || n > limit))
                {
                    Logger.Log($"Skipping invalid parameter in {sectionName} {id}");
                    continue;
                }
                target[id] = kvp.Value.Trim();
            }
        }
    }
}
