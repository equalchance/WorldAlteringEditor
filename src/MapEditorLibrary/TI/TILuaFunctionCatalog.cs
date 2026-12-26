using Rampastring.Tools;

namespace MapEditorLibrary.TI;

public enum TILuaEntryKind
{
    Function,
    Method,
    Field,
    Callback
}

public enum TILuaArgCompletionKind
{
    None,
    Team,
    Trigger,
    Function,
    Tag,
    Type,
    Speech,
    Sound,
    Theme,
    House,
    Waypoint,
    LocalVariable,
    GlobalVariable
}

public sealed class TILuaArgumentSpec
{
    public string RawText { get; init; } = string.Empty;
    public TILuaArgCompletionKind CompletionKind { get; init; }
    public bool ExpectsQuotedString { get; init; }
    public bool IsVariadic { get; init; }
    public bool IsTableFilter { get; init; }
}

public sealed class TILuaFunctionEntry
{
    public string Name { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Example { get; init; } = string.Empty;
    public bool IsCallback { get; init; }
    public bool IsField { get; init; }

    public TILuaEntryKind Kind { get; init; }
    public string ShortName { get; init; } = string.Empty;
    public string OwnerPrefix { get; init; } = string.Empty;
    public IReadOnlyList<TILuaArgumentSpec> ParsedArguments { get; init; } = Array.Empty<TILuaArgumentSpec>();

    public string Signature
    {
        get
        {
            if (Kind == TILuaEntryKind.Field)
                return Name;

            string args = Arguments?.Trim() ?? string.Empty;
            if (args.StartsWith("{", StringComparison.Ordinal))
                return $"{Name} {args}";

            return $"{Name}({args})";
        }
    }

    public string BuildInsertSnippet()
    {
        if (Kind == TILuaEntryKind.Field)
            return Name;

        if (Kind == TILuaEntryKind.Callback)
        {
            string args = Arguments?.Trim() ?? string.Empty;
            return $"function {Name}({args})\n  \nend";
        }

        string rawArgs = Arguments?.Trim() ?? string.Empty;
        if (rawArgs.StartsWith("{", StringComparison.Ordinal))
            return $"{Name} {{ }}";

        if (Kind == TILuaEntryKind.Method)
            return $":{ShortName}({rawArgs})";

        return $"{Name}({rawArgs})";
    }
}

/// <summary>
/// Loads Lua API reference entries from Config/LuaFunctions.ini
/// (falling back to Config/Default/LuaFunctions.ini), preserving file order.
/// Missing file yields an empty catalog without error.
/// </summary>
public sealed class TILuaFunctionCatalog
{
    public const string ConfigFileName = "LuaFunctions.ini";

    public IReadOnlyList<TILuaFunctionEntry> Entries { get; }
    public IReadOnlyList<string> Groups { get; }
    public IReadOnlyDictionary<string, TILuaFunctionEntry> GlobalsByName { get; }
    public IReadOnlyDictionary<string, TILuaFunctionEntry> MethodsByShortName { get; }
    public IReadOnlyDictionary<string, TILuaFunctionEntry> CallbacksByName { get; }
    public IReadOnlyDictionary<string, TILuaFunctionEntry> CallbacksByLowerName { get; }

    public bool IsEmpty => Entries.Count == 0;

    public TILuaFunctionCatalog(IEnumerable<TILuaFunctionEntry> entries)
    {
        var list = entries?.ToList() ?? new List<TILuaFunctionEntry>();
        Entries = list;

        var groups = new List<string>();
        var seenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var globals = new Dictionary<string, TILuaFunctionEntry>(StringComparer.Ordinal);
        var methods = new Dictionary<string, TILuaFunctionEntry>(StringComparer.Ordinal);
        var callbacks = new Dictionary<string, TILuaFunctionEntry>(StringComparer.Ordinal);
        var callbacksLower = new Dictionary<string, TILuaFunctionEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in list)
        {
            string grp = string.IsNullOrWhiteSpace(entry.Group) ? "General" : entry.Group;
            if (seenGroups.Add(grp))
                groups.Add(grp);

            switch (entry.Kind)
            {
                case TILuaEntryKind.Function:
                    globals.TryAdd(entry.Name, entry);
                    break;
                case TILuaEntryKind.Method:
                    methods.TryAdd(entry.ShortName, entry);
                    break;
                case TILuaEntryKind.Callback:
                    callbacks.TryAdd(entry.Name, entry);
                    callbacksLower.TryAdd(entry.Name, entry);
                    break;
            }
        }

        Groups = groups;
        GlobalsByName = globals;
        MethodsByShortName = methods;
        CallbacksByName = callbacks;
        CallbacksByLowerName = callbacksLower;
    }

    public static TILuaFunctionCatalog Empty { get; } = new(Array.Empty<TILuaFunctionEntry>());

    public static TILuaFunctionCatalog LoadFromConfigDir()
    {
        string customPath = Path.Combine(Environment.CurrentDirectory, "Config", ConfigFileName);
        if (File.Exists(customPath))
            return LoadFromFile(customPath);

        string defaultPath = Path.Combine(Environment.CurrentDirectory, "Config", "Default", ConfigFileName);
        if (File.Exists(defaultPath))
            return LoadFromFile(defaultPath);

        string baseDefault = Path.Combine(AppContext.BaseDirectory, "Config", "Default", ConfigFileName);
        if (File.Exists(baseDefault))
            return LoadFromFile(baseDefault);

        return Empty;
    }

    public static TILuaFunctionCatalog LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Empty;

        return LoadFromIni(new IniFile(path));
    }

    public static TILuaFunctionCatalog LoadFromIni(IniFile ini)
    {
        if (ini == null)
            return Empty;

        var list = new List<TILuaFunctionEntry>();
        foreach (string sectionName in ini.GetSections())
        {
            if (string.IsNullOrWhiteSpace(sectionName))
                continue;

            var section = ini.GetSection(sectionName);
            if (section == null)
                continue;

            string group = section.GetStringValue("Group", "General").Trim();
            string arguments = section.GetStringValue("Arguments", string.Empty).Trim();
            string description = section.GetStringValue("Description", string.Empty).Trim();
            string example = section.GetStringValue("Example", string.Empty).Trim();
            bool isCallback = section.GetBooleanValue("Callback", false);
            bool isField = section.GetBooleanValue("Field", false);

            TILuaEntryKind kind;
            string ownerPrefix = string.Empty;
            string shortName = sectionName;

            int colonIdx = sectionName.IndexOf(':');
            int dotIdx = sectionName.IndexOf('.');

            if (isCallback)
            {
                kind = TILuaEntryKind.Callback;
            }
            else if (isField || dotIdx > 0)
            {
                kind = TILuaEntryKind.Field;
                if (dotIdx > 0)
                {
                    ownerPrefix = sectionName[..dotIdx];
                    shortName = sectionName[(dotIdx + 1)..];
                }
            }
            else if (colonIdx > 0)
            {
                kind = TILuaEntryKind.Method;
                ownerPrefix = sectionName[..colonIdx];
                shortName = sectionName[(colonIdx + 1)..];
            }
            else
            {
                kind = TILuaEntryKind.Function;
            }

            list.Add(new TILuaFunctionEntry
            {
                Name = sectionName,
                Group = group,
                Arguments = arguments,
                Description = description,
                Example = example,
                IsCallback = isCallback,
                IsField = isField || kind == TILuaEntryKind.Field,
                Kind = kind,
                OwnerPrefix = ownerPrefix,
                ShortName = shortName,
                ParsedArguments = ParseArguments(sectionName, arguments)
            });
        }

        return new TILuaFunctionCatalog(list);
    }

    public static List<TILuaArgumentSpec> ParseArguments(string functionName, string arguments)
    {
        var specs = new List<TILuaArgumentSpec>();
        if (string.IsNullOrWhiteSpace(arguments))
            return specs;

        string trimmed = arguments.Trim();
        if (trimmed.StartsWith("{", StringComparison.Ordinal))
        {
            specs.Add(new TILuaArgumentSpec
            {
                RawText = trimmed,
                CompletionKind = TILuaArgCompletionKind.None,
                IsTableFilter = true
            });
            return specs;
        }

        foreach (string rawPart in trimmed.Split(','))
        {
            string part = rawPart.Trim();
            if (part.Length == 0)
                continue;

            if (part == "...")
            {
                specs.Add(new TILuaArgumentSpec { RawText = "...", IsVariadic = true });
                continue;
            }

            bool quoted = part.Length >= 2 && part[0] == '"' && part[^1] == '"';
            string word = quoted ? part[1..^1].Trim() : part;
            var kind = ClassifyArgument(functionName, word, quoted);

            specs.Add(new TILuaArgumentSpec
            {
                RawText = part,
                CompletionKind = kind,
                ExpectsQuotedString = quoted
            });
        }

        return specs;
    }

    private static TILuaArgCompletionKind ClassifyArgument(string functionName, string word, bool quoted)
    {
        string low = word.ToLowerInvariant();
        if (low == "team") return TILuaArgCompletionKind.Team;
        if (low == "trigger") return TILuaArgCompletionKind.Trigger;
        if (low == "function") return TILuaArgCompletionKind.Function;
        if (low == "tag") return TILuaArgCompletionKind.Tag;
        if (low == "type") return TILuaArgCompletionKind.Type;
        if (low == "speech") return TILuaArgCompletionKind.Speech;
        if (low == "sound") return TILuaArgCompletionKind.Sound;
        if (low == "theme") return TILuaArgCompletionKind.Theme;
        if (low == "house" || (low == "name" && string.Equals(functionName, "House", StringComparison.Ordinal)))
            return TILuaArgCompletionKind.House;
        if (low == "waypoint" || low == "place")
            return TILuaArgCompletionKind.Waypoint;
        if (low == "variable")
        {
            if (functionName.Contains("Global", StringComparison.OrdinalIgnoreCase))
                return TILuaArgCompletionKind.GlobalVariable;
            if (functionName.Contains("Local", StringComparison.OrdinalIgnoreCase))
                return TILuaArgCompletionKind.LocalVariable;
        }
        return TILuaArgCompletionKind.None;
    }
}
