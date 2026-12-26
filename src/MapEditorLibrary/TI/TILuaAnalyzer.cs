using MapEditorLibrary.Models;
using System.Globalization;
using System.Text;

namespace MapEditorLibrary.TI;

public enum TILuaDiagnosticSeverity
{
    Error,
    Warning,
    Hint
}

public sealed class TILuaDiagnostic
{
    public TILuaDiagnosticSeverity Severity { get; init; }
    public int Line { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed class TILuaFunctionSummary
{
    public string Name { get; init; } = string.Empty;
    public int Line { get; init; }
    public int ParameterCount { get; init; }
    public List<string> CalledBy { get; } = new();
}

public sealed class TILuaAnalysisResult
{
    public bool CheckerAvailable { get; init; }
    public bool HasSyntaxError { get; init; }
    public List<TILuaDiagnostic> Diagnostics { get; } = new();
    public List<TILuaFunctionSummary> Functions { get; } = new();
}

public enum TILuaTokenKind
{
    Identifier,
    Keyword,
    Number,
    String,
    Comment,
    Symbol
}

public readonly struct TILuaToken
{
    public TILuaTokenKind Kind { get; init; }
    public int Line { get; init; }
    public int Column { get; init; }
    public int StartOffset { get; init; }
    public int Length { get; init; }
    public string Text { get; init; }
    public string StringValue { get; init; }
}

/// <summary>
/// Lua 5.4 lexical scanner used for syntax-aware diagnostics, completion, and call-graph analysis.
/// </summary>
public static class TILuaLexer
{
    public static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for",
        "function", "goto", "if", "in", "local", "nil", "not", "or",
        "repeat", "return", "then", "true", "until", "while"
    };

    public static List<TILuaToken> Tokenize(string source, bool includeComments = false)
    {
        var tokens = new List<TILuaToken>();
        if (string.IsNullOrEmpty(source))
            return tokens;

        int len = source.Length;
        int i = 0;
        int line = 1;
        int lineStart = 0;

        while (i < len)
        {
            char c = source[i];

            if (c == '\r')
            {
                if (i + 1 < len && source[i + 1] == '\n') i++;
                i++;
                line++;
                lineStart = i;
                continue;
            }
            if (c == '\n')
            {
                i++;
                line++;
                lineStart = i;
                continue;
            }
            if (c == ' ' || c == '\t' || c == '\f' || c == '\v')
            {
                i++;
                continue;
            }

            int start = i;
            int tokLine = line;
            int tokCol = i - lineStart + 1;

            // Comments: -- or --[=[ ... ]=]
            if (c == '-' && i + 1 < len && source[i + 1] == '-')
            {
                i += 2;
                if (i < len && source[i] == '[' && TryReadLongBracket(source, ref i, ref line, ref lineStart, out _))
                {
                    if (includeComments)
                    {
                        tokens.Add(new TILuaToken
                        {
                            Kind = TILuaTokenKind.Comment,
                            Line = tokLine,
                            Column = tokCol,
                            StartOffset = start,
                            Length = i - start,
                            Text = source[start..i]
                        });
                    }
                    continue;
                }

                while (i < len && source[i] != '\n' && source[i] != '\r')
                    i++;

                if (includeComments)
                {
                    tokens.Add(new TILuaToken
                    {
                        Kind = TILuaTokenKind.Comment,
                        Line = tokLine,
                        Column = tokCol,
                        StartOffset = start,
                        Length = i - start,
                        Text = source[start..i]
                    });
                }
                continue;
            }

            // Long string [=[ ... ]=]
            if (c == '[' && i + 1 < len && (source[i + 1] == '[' || source[i + 1] == '='))
            {
                int probe = i;
                int probeLine = line;
                int probeLineStart = lineStart;
                if (TryReadLongBracket(source, ref probe, ref probeLine, ref probeLineStart, out string content))
                {
                    i = probe;
                    line = probeLine;
                    lineStart = probeLineStart;
                    tokens.Add(new TILuaToken
                    {
                        Kind = TILuaTokenKind.String,
                        Line = tokLine,
                        Column = tokCol,
                        StartOffset = start,
                        Length = i - start,
                        Text = source[start..i],
                        StringValue = content
                    });
                    continue;
                }
            }

            // Quoted string "..." or '...'
            if (c == '"' || c == '\'')
            {
                char quote = c;
                i++;
                var sb = new StringBuilder();
                while (i < len && source[i] != quote && source[i] != '\n' && source[i] != '\r')
                {
                    if (source[i] == '\\' && i + 1 < len)
                    {
                        i++;
                        char esc = source[i];
                        switch (esc)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case '\\': sb.Append('\\'); break;
                            case '"': sb.Append('"'); break;
                            case '\'': sb.Append('\''); break;
                            case '\r':
                                if (i + 1 < len && source[i + 1] == '\n') i++;
                                line++;
                                lineStart = i + 1;
                                sb.Append('\n');
                                break;
                            case '\n':
                                line++;
                                lineStart = i + 1;
                                sb.Append('\n');
                                break;
                            default: sb.Append(esc); break;
                        }
                        i++;
                        continue;
                    }
                    sb.Append(source[i]);
                    i++;
                }
                if (i < len && source[i] == quote)
                    i++;

                tokens.Add(new TILuaToken
                {
                    Kind = TILuaTokenKind.String,
                    Line = tokLine,
                    Column = tokCol,
                    StartOffset = start,
                    Length = i - start,
                    Text = source[start..i],
                    StringValue = sb.ToString()
                });
                continue;
            }

            // Numbers
            if (IsAsciiDigit(c) || (c == '.' && i + 1 < len && IsAsciiDigit(source[i + 1])))
            {
                if (c == '0' && i + 1 < len && (source[i + 1] == 'x' || source[i + 1] == 'X'))
                {
                    i += 2;
                    while (i < len && (IsHexDigit(source[i]) || source[i] == '.'))
                        i++;
                    if (i < len && (source[i] == 'p' || source[i] == 'P'))
                    {
                        i++;
                        if (i < len && (source[i] == '+' || source[i] == '-')) i++;
                        while (i < len && IsAsciiDigit(source[i])) i++;
                    }
                }
                else
                {
                    while (i < len && IsAsciiDigit(source[i])) i++;
                    if (i < len && source[i] == '.' && (i + 1 >= len || source[i + 1] != '.'))
                    {
                        i++;
                        while (i < len && IsAsciiDigit(source[i])) i++;
                    }
                    if (i < len && (source[i] == 'e' || source[i] == 'E'))
                    {
                        i++;
                        if (i < len && (source[i] == '+' || source[i] == '-')) i++;
                        while (i < len && IsAsciiDigit(source[i])) i++;
                    }
                }

                tokens.Add(new TILuaToken
                {
                    Kind = TILuaTokenKind.Number,
                    Line = tokLine,
                    Column = tokCol,
                    StartOffset = start,
                    Length = i - start,
                    Text = source[start..i]
                });
                continue;
            }

            // Identifier / keyword
            if (IsIdentStart(c))
            {
                i++;
                while (i < len && IsIdentPart(source[i]))
                    i++;
                string ident = source[start..i];
                tokens.Add(new TILuaToken
                {
                    Kind = Keywords.Contains(ident) ? TILuaTokenKind.Keyword : TILuaTokenKind.Identifier,
                    Line = tokLine,
                    Column = tokCol,
                    StartOffset = start,
                    Length = i - start,
                    Text = ident
                });
                continue;
            }

            // Multi-char operators
            string sym;
            if (c == '.' && i + 2 < len && source[i + 1] == '.' && source[i + 2] == '.')
            {
                sym = "..."; i += 3;
            }
            else if (i + 1 < len && (
                (c == '.' && source[i + 1] == '.') ||
                (c == '=' && source[i + 1] == '=') ||
                (c == '~' && source[i + 1] == '=') ||
                (c == '<' && (source[i + 1] == '=' || source[i + 1] == '<')) ||
                (c == '>' && (source[i + 1] == '=' || source[i + 1] == '>')) ||
                (c == '/' && source[i + 1] == '/') ||
                (c == ':' && source[i + 1] == ':')))
            {
                sym = source[i..(i + 2)];
                i += 2;
            }
            else
            {
                sym = source[i..(i + 1)];
                i++;
            }

            tokens.Add(new TILuaToken
            {
                Kind = TILuaTokenKind.Symbol,
                Line = tokLine,
                Column = tokCol,
                StartOffset = start,
                Length = i - start,
                Text = sym
            });
        }

        return tokens;
    }

    private static bool TryReadLongBracket(string source, ref int i, ref int line, ref int lineStart, out string content)
    {
        content = string.Empty;
        int len = source.Length;
        if (i >= len || source[i] != '[')
            return false;

        int eq = 0;
        int pos = i + 1;
        while (pos < len && source[pos] == '=')
        {
            eq++;
            pos++;
        }

        if (pos >= len || source[pos] != '[')
            return false;

        pos++; // past opening [
        int bodyStart = pos;
        if (bodyStart < len && (source[bodyStart] == '\n' || source[bodyStart] == '\r'))
        {
            if (source[bodyStart] == '\r' && bodyStart + 1 < len && source[bodyStart + 1] == '\n')
                bodyStart += 2;
            else
                bodyStart++;
            line++;
            lineStart = bodyStart;
            pos = bodyStart;
        }

        while (pos < len)
        {
            if (source[pos] == '\r')
            {
                if (pos + 1 < len && source[pos + 1] == '\n') pos++;
                pos++;
                line++;
                lineStart = pos;
                continue;
            }
            if (source[pos] == '\n')
            {
                pos++;
                line++;
                lineStart = pos;
                continue;
            }
            if (source[pos] == ']')
            {
                int closeEq = 0;
                int p2 = pos + 1;
                while (p2 < len && source[p2] == '=')
                {
                    closeEq++;
                    p2++;
                }
                if (closeEq == eq && p2 < len && source[p2] == ']')
                {
                    content = source[bodyStart..pos];
                    i = p2 + 1;
                    return true;
                }
            }
            pos++;
        }

        content = source[bodyStart..len];
        i = len;
        return true;
    }

    public static bool IsIdentStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';
    public static bool IsIdentPart(char c) => IsIdentStart(c) || (c >= '0' && c <= '9');
    private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';
    private static bool IsHexDigit(char c) => IsAsciiDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
}

/// <summary>
/// Analyzes a TI map Lua script using LuaCheck.dll plus token-level static analysis,
/// producing beginner-friendly diagnostics with zero false alarms on valid scripts.
/// </summary>
public static class TILuaAnalyzer
{
    public static readonly HashSet<string> AllowedLuaBuiltins = new(StringComparer.Ordinal)
    {
        "assert", "error", "ipairs", "pairs", "pcall", "print", "select",
        "setmetatable", "tonumber", "tostring", "type",
        "math", "string", "table", "_G", "_VERSION", "state"
    };

    public static readonly HashSet<string> AllowedMathMembers = new(StringComparer.Ordinal)
    {
        "abs", "ceil", "floor", "fmod", "huge", "max", "maxinteger",
        "min", "mininteger", "modf", "sqrt", "tointeger", "type"
    };

    public static readonly HashSet<string> AllowedStringMembers = new(StringComparer.Ordinal)
    {
        "byte", "char", "find", "format", "len", "lower", "rep", "reverse", "sub", "upper"
    };

    public static readonly HashSet<string> AllowedTableMembers = new(StringComparer.Ordinal)
    {
        "concat", "insert", "move", "pack", "remove", "sort", "unpack"
    };

    private static readonly string[] DefaultCallbacks = { "Start", "EverySecond", "Killed" };

    public static List<string> ExtractTopLevelFunctionNames(string scriptText)
    {
        var check = TILuaCheckNative.Check(scriptText);
        if (check.IsAvailable && !check.HasSyntaxError)
            return check.Functions.Select(f => f.Text).Distinct(StringComparer.Ordinal).ToList();

        // Fallback when LuaCheck is unavailable or script has a syntax error
        var tokens = TILuaLexer.Tokenize(scriptText);
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Kind == TILuaTokenKind.Keyword && tokens[i].Text == "function")
            {
                bool isLocal = i > 0 && tokens[i - 1].Kind == TILuaTokenKind.Keyword && tokens[i - 1].Text == "local";
                if (!isLocal && tokens[i + 1].Kind == TILuaTokenKind.Identifier)
                {
                    bool isMember = i + 2 < tokens.Count && tokens[i + 2].Kind == TILuaTokenKind.Symbol &&
                        (tokens[i + 2].Text == "." || tokens[i + 2].Text == ":");
                    if (!isMember && seen.Add(tokens[i + 1].Text))
                        names.Add(tokens[i + 1].Text);
                }
            }
        }
        return names;
    }

    public static TILuaAnalysisResult Analyze(string scriptText, Map map, TILuaFunctionCatalog catalog)
    {
        catalog ??= TILuaFunctionCatalog.Empty;
        string text = TILuaScriptStorage.NormalizeForEditor(scriptText ?? string.Empty);

        var check = TILuaCheckNative.Check(text);
        var result = new TILuaAnalysisResult
        {
            CheckerAvailable = check.IsAvailable,
            HasSyntaxError = check.HasSyntaxError
        };

        // Always check map line length limit (2000 UTF-8 bytes per encoded line)
        CheckEncodedLineLengths(text, result);

        if (check.IsAvailable && check.HasSyntaxError && check.SyntaxError.HasValue)
        {
            var err = check.SyntaxError.Value;
            result.Diagnostics.Add(new TILuaDiagnostic
            {
                Severity = TILuaDiagnosticSeverity.Error,
                Line = Math.Max(1, err.Line),
                Code = "syntax",
                Message = FormatBeginnerSyntaxError(err.Text)
            });
            return result;
        }

        var tokens = TILuaLexer.Tokenize(text);

        // Collect defined global functions & globals
        var definedFunctions = new Dictionary<string, TILuaFunctionSummary>(StringComparer.Ordinal);
        var ownGlobals = new HashSet<string>(StringComparer.Ordinal);

        if (check.IsAvailable)
        {
            foreach (var fn in check.Functions)
            {
                ownGlobals.Add(fn.Text);
                if (!definedFunctions.ContainsKey(fn.Text))
                {
                    var summary = new TILuaFunctionSummary
                    {
                        Name = fn.Text,
                        Line = Math.Max(1, fn.Line),
                        ParameterCount = fn.Number
                    };
                    definedFunctions[fn.Text] = summary;
                    result.Functions.Add(summary);
                }
            }

            foreach (var assign in check.GlobalAssignments)
                ownGlobals.Add(assign.Text);
        }
        else
        {
            // Minimal fallback when DLL is missing
            foreach (string fnName in ExtractTopLevelFunctionNames(text))
            {
                ownGlobals.Add(fnName);
                var summary = new TILuaFunctionSummary { Name = fnName, Line = 1, ParameterCount = -1 };
                definedFunctions[fnName] = summary;
                result.Functions.Add(summary);
            }
        }

        // 1. Callback case hints + mark engine callbacks in call graph
        var callbackCanonicals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string cb in DefaultCallbacks)
            callbackCanonicals[cb] = cb;
        foreach (var cb in catalog.CallbacksByName.Keys)
            callbackCanonicals[cb] = cb;

        foreach (var fn in result.Functions)
        {
            if (callbackCanonicals.TryGetValue(fn.Name, out string canonical))
            {
                if (string.Equals(fn.Name, canonical, StringComparison.Ordinal))
                {
                    fn.CalledBy.Add("(engine callback)");
                }
                else
                {
                    result.Diagnostics.Add(new TILuaDiagnostic
                    {
                        Severity = TILuaDiagnosticSeverity.Hint,
                        Line = fn.Line,
                        Code = "callback_case",
                        Message = $"Did you mean '{canonical}'? Function names are case-sensitive."
                    });
                }
            }
        }

        // 2. Check Trigger Action 708 ("Run Lua Function") references
        CheckTrigger708Calls(map, definedFunctions, result);

        if (!check.IsAvailable)
            return result;

        // 3. Unknown globals / functions
        if (!catalog.IsEmpty)
            CheckUnknownGlobals(check, tokens, catalog, ownGlobals, result);

        // 4. Disallowed members of math / string / table
        CheckRestrictedLibraries(tokens, result);

        // 5. Unknown method calls
        if (catalog.MethodsByShortName.Count > 0)
            CheckUnknownMethods(check, tokens, catalog, result);

        // 6. Save/load hints: global assignment inside a function, and top-level local mutated inside a function
        CheckPersistenceHints(check, tokens, result);

        // 7. Call argument validation (quoted function names, unquoted function names, map entities) & call graph
        CheckCallArgumentsAndBuildCallGraph(tokens, map, catalog, definedFunctions, result);

        // Sort diagnostics by line then severity
        result.Diagnostics.Sort((a, b) =>
        {
            int c = a.Line.CompareTo(b.Line);
            if (c != 0) return c;
            c = a.Severity.CompareTo(b.Severity);
            return c != 0 ? c : string.Compare(a.Message, b.Message, StringComparison.Ordinal);
        });

        return result;
    }

    private static void CheckEncodedLineLengths(string normalizedText, TILuaAnalysisResult result)
    {
        if (string.IsNullOrEmpty(normalizedText))
            return;

        string[] lines = normalizedText.TrimEnd('\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string encoded = "|" + lines[i].TrimEnd().Replace("~", "~~", StringComparison.Ordinal).Replace(";", "~,", StringComparison.Ordinal);
            int bytes = Encoding.UTF8.GetByteCount(encoded);
            if (bytes > TILuaScriptStorage.MaxEncodedLineUtf8Bytes)
            {
                result.Diagnostics.Add(new TILuaDiagnostic
                {
                    Severity = TILuaDiagnosticSeverity.Error,
                    Line = i + 1,
                    Code = "line_too_long",
                    Message = $"This line is too long for a map file ({bytes} bytes; limit is {TILuaScriptStorage.MaxEncodedLineUtf8Bytes}). Split it across multiple lines."
                });
            }
        }
    }

    private static string FormatBeginnerSyntaxError(string luaMessage)
    {
        if (string.IsNullOrWhiteSpace(luaMessage))
            return "Syntax error in script.";

        return "Syntax error: " + luaMessage.Trim();
    }

    private static void CheckTrigger708Calls(Map map, Dictionary<string, TILuaFunctionSummary> definedFunctions, TILuaAnalysisResult result)
    {
        if (map == null)
            return;

        foreach (var trigger in map.Triggers)
        {
            foreach (var action in trigger.Actions)
            {
                if (action.ActionIndex != 708)
                    continue;

                string fnName = action.Parameters[1]?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(fnName))
                    continue;

                if (definedFunctions.TryGetValue(fnName, out var summary))
                {
                    string caller = string.IsNullOrWhiteSpace(trigger.Name)
                        ? $"Trigger {trigger.ID}"
                        : $"Trigger '{trigger.Name}' ({trigger.ID})";
                    if (!summary.CalledBy.Contains(caller))
                        summary.CalledBy.Add(caller);
                }
                else
                {
                    string suggestion = FindClosestMatch(fnName, definedFunctions.Keys);
                    string hint = suggestion != null ? $" Did you mean '{suggestion}'?" : string.Empty;
                    string trigLabel = string.IsNullOrWhiteSpace(trigger.Name) ? trigger.ID : $"'{trigger.Name}' ({trigger.ID})";
                    result.Diagnostics.Add(new TILuaDiagnostic
                    {
                        Severity = TILuaDiagnosticSeverity.Warning,
                        Line = 1,
                        Code = "missing_trigger_lua_function",
                        Message = $"Trigger {trigLabel} calls Lua function '{fnName}' (action 708), which is not in this script.{hint}"
                    });
                }
            }
        }
    }

    private static void CheckUnknownGlobals(
        TILuaCheckResult check,
        List<TILuaToken> tokens,
        TILuaFunctionCatalog catalog,
        HashSet<string> ownGlobals,
        TILuaAnalysisResult result)
    {
        // Build index of which identifiers are invoked as calls (followed by (, {, or string literal)
        var callLinesByName = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != TILuaTokenKind.Identifier)
                continue;

            bool isCall = i + 1 < tokens.Count && (
                (tokens[i + 1].Kind == TILuaTokenKind.Symbol && (tokens[i + 1].Text == "(" || tokens[i + 1].Text == "{")) ||
                tokens[i + 1].Kind == TILuaTokenKind.String);

            if (isCall)
            {
                if (!callLinesByName.TryGetValue(tokens[i].Text, out var lines))
                {
                    lines = new HashSet<int>();
                    callLinesByName[tokens[i].Text] = lines;
                }
                lines.Add(tokens[i].Line);
            }
        }

        var allKnownNames = new HashSet<string>(AllowedLuaBuiltins, StringComparer.Ordinal);
        foreach (string g in catalog.GlobalsByName.Keys) allKnownNames.Add(g);
        foreach (string c in catalog.CallbacksByName.Keys) allKnownNames.Add(c);
        foreach (string o in ownGlobals) allKnownNames.Add(o);

        var reported = new HashSet<(int Line, string Name)>();
        foreach (var read in check.GlobalReads)
        {
            if (allKnownNames.Contains(read.Text))
                continue;

            if (!reported.Add((read.Line, read.Text)))
                continue;

            bool calledLikeFunction = callLinesByName.TryGetValue(read.Text, out var lines) && lines.Contains(read.Line);
            string suggestion = FindClosestMatch(read.Text, allKnownNames);
            string kindWord = calledLikeFunction ? "function" : "name";
            string msg = suggestion != null
                ? $"There is no {kindWord} '{read.Text}'. Did you mean '{suggestion}'?"
                : $"There is no {kindWord} '{read.Text}'.";

            result.Diagnostics.Add(new TILuaDiagnostic
            {
                Severity = TILuaDiagnosticSeverity.Warning,
                Line = Math.Max(1, read.Line),
                Code = "unknown_global",
                Message = msg
            });
        }
    }

    private static void CheckRestrictedLibraries(List<TILuaToken> tokens, TILuaAnalysisResult result)
    {
        for (int i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i].Kind != TILuaTokenKind.Identifier)
                continue;

            // Make sure it's not a field of another object (e.g. foo.math.sin)
            if (i > 0 && tokens[i - 1].Kind == TILuaTokenKind.Symbol &&
                (tokens[i - 1].Text == "." || tokens[i - 1].Text == ":"))
                continue;

            if (tokens[i + 1].Kind != TILuaTokenKind.Symbol || tokens[i + 1].Text != ".")
                continue;

            if (tokens[i + 2].Kind != TILuaTokenKind.Identifier)
                continue;

            string lib = tokens[i].Text;
            string member = tokens[i + 2].Text;

            HashSet<string> allowed = lib switch
            {
                "math" => AllowedMathMembers,
                "string" => AllowedStringMembers,
                "table" => AllowedTableMembers,
                _ => null
            };

            if (allowed == null || allowed.Contains(member))
                continue;

            string msg;
            if (lib == "math" && member == "random")
            {
                msg = "The game does not have 'math.random'. Use Random(low, high) instead.";
            }
            else if (lib == "math" && member == "randomseed")
            {
                msg = "The game does not have 'math.randomseed'. Use Random(low, high) instead.";
            }
            else
            {
                string suggestion = FindClosestMatch(member, allowed);
                msg = suggestion != null
                    ? $"The game does not have '{lib}.{member}'. Did you mean '{lib}.{suggestion}'?"
                    : $"The game does not have '{lib}.{member}'.";
            }

            result.Diagnostics.Add(new TILuaDiagnostic
            {
                Severity = TILuaDiagnosticSeverity.Warning,
                Line = tokens[i].Line,
                Code = "restricted_stdlib",
                Message = msg
            });
        }
    }

    private static void CheckUnknownMethods(
        TILuaCheckResult check,
        List<TILuaToken> tokens,
        TILuaFunctionCatalog catalog,
        TILuaAnalysisResult result)
    {
        // Collect user-defined methods (function x:MethodName or MethodName = function) to avoid false alarms
        var userDefinedMethods = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i].Kind == TILuaTokenKind.Symbol && tokens[i].Text == ":" &&
                tokens[i + 1].Kind == TILuaTokenKind.Identifier &&
                i > 1 && tokens[i - 2].Kind == TILuaTokenKind.Keyword && tokens[i - 2].Text == "function")
            {
                userDefinedMethods.Add(tokens[i + 1].Text);
            }
            else if (tokens[i].Kind == TILuaTokenKind.Identifier &&
                tokens[i + 1].Kind == TILuaTokenKind.Symbol && tokens[i + 1].Text == "=" &&
                tokens[i + 2].Kind == TILuaTokenKind.Keyword && tokens[i + 2].Text == "function")
            {
                userDefinedMethods.Add(tokens[i].Text);
            }
        }

        // Also allow string library methods called with colon syntax (e.g. s:lower(), s:sub(1, 3))
        var allowedMethods = new HashSet<string>(catalog.MethodsByShortName.Keys, StringComparer.Ordinal);
        foreach (string sm in AllowedStringMembers)
            allowedMethods.Add(sm);
        foreach (string um in userDefinedMethods)
            allowedMethods.Add(um);

        var reported = new HashSet<(int Line, string Name)>();
        foreach (var call in check.MethodCalls)
        {
            if (allowedMethods.Contains(call.Text))
                continue;

            if (!reported.Add((call.Line, call.Text)))
                continue;

            string suggestion = FindClosestMatch(call.Text, catalog.MethodsByShortName.Keys);
            string msg = suggestion != null
                ? $"There is no method '{call.Text}'. Did you mean '{suggestion}'?"
                : $"There is no method '{call.Text}'.";

            result.Diagnostics.Add(new TILuaDiagnostic
            {
                Severity = TILuaDiagnosticSeverity.Warning,
                Line = Math.Max(1, call.Line),
                Code = "unknown_method",
                Message = msg
            });
        }
    }

    private static void CheckPersistenceHints(TILuaCheckResult check, List<TILuaToken> tokens, TILuaAnalysisResult result)
    {
        // 1. Global assigned inside a function (LuaCheck 'A' with Number == 0)
        var reportedGlobals = new HashSet<(int Line, string Name)>();
        foreach (var assign in check.GlobalAssignments)
        {
            if (assign.Number != 0 || assign.Text == "state")
                continue;

            if (!reportedGlobals.Add((assign.Line, assign.Text)))
                continue;

            result.Diagnostics.Add(new TILuaDiagnostic
            {
                Severity = TILuaDiagnosticSeverity.Hint,
                Line = Math.Max(1, assign.Line),
                Code = "global_not_saved",
                Message = $"'{assign.Text}' is forgotten when a saved game is loaded. Use state.{assign.Text}."
            });
        }

        // 2. Top-level local variable changed inside a function
        var topLevelLocals = new HashSet<string>(StringComparer.Ordinal);
        var scopeStack = new Stack<(string BlockKind, HashSet<string> Locals)>();
        int funcDepth = 0;
        var reportedLocals = new HashSet<(int Line, string Name)>();

        bool IsShadowedInFunction(string name)
        {
            foreach (var scope in scopeStack)
            {
                if (scope.Locals.Contains(name))
                    return true;
            }
            return false;
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.Kind == TILuaTokenKind.Keyword)
            {
                if (tok.Text == "function")
                {
                    var fnLocals = new HashSet<string>(StringComparer.Ordinal);
                    scopeStack.Push(("function", fnLocals));
                    funcDepth++;

                    // Parse function header to capture parameter names (and skip function name)
                    int p = i + 1;
                    bool isMethod = false;
                    while (p < tokens.Count && !(tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == "("))
                    {
                        if (tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == ":")
                            isMethod = true;
                        p++;
                    }
                    if (isMethod)
                        fnLocals.Add("self");

                    if (p < tokens.Count && tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == "(")
                    {
                        p++;
                        while (p < tokens.Count && !(tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == ")"))
                        {
                            if (tokens[p].Kind == TILuaTokenKind.Identifier)
                                fnLocals.Add(tokens[p].Text);
                            p++;
                        }
                        i = p;
                    }
                    continue;
                }

                if (tok.Text == "if" || tok.Text == "do" || tok.Text == "repeat")
                {
                    // Note: 'for ... do' and 'while ... do' push on 'for'/'while', so don't double-push on 'do'
                    if (tok.Text == "do" && scopeStack.Count > 0 &&
                        (scopeStack.Peek().BlockKind == "for_header" || scopeStack.Peek().BlockKind == "while_header"))
                    {
                        var top = scopeStack.Pop();
                        scopeStack.Push(("loop", top.Locals));
                    }
                    else
                    {
                        scopeStack.Push((tok.Text, new HashSet<string>(StringComparer.Ordinal)));
                    }
                    continue;
                }

                if (tok.Text == "while")
                {
                    scopeStack.Push(("while_header", new HashSet<string>(StringComparer.Ordinal)));
                    continue;
                }

                if (tok.Text == "for")
                {
                    var loopLocals = new HashSet<string>(StringComparer.Ordinal);
                    int p = i + 1;
                    while (p < tokens.Count)
                    {
                        if (tokens[p].Kind == TILuaTokenKind.Identifier)
                            loopLocals.Add(tokens[p].Text);
                        else if (tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == ",")
                        {
                            p++;
                            continue;
                        }
                        else
                        {
                            break;
                        }
                        p++;
                    }
                    scopeStack.Push(("for_header", loopLocals));
                    continue;
                }

                if (tok.Text == "end" || tok.Text == "until")
                {
                    if (scopeStack.Count > 0)
                    {
                        var popped = scopeStack.Pop();
                        if (popped.BlockKind == "function")
                            funcDepth = Math.Max(0, funcDepth - 1);
                    }
                    continue;
                }

                if (tok.Text == "local")
                {
                    if (i + 1 < tokens.Count && tokens[i + 1].Kind == TILuaTokenKind.Keyword && tokens[i + 1].Text == "function")
                    {
                        if (i + 2 < tokens.Count && tokens[i + 2].Kind == TILuaTokenKind.Identifier)
                        {
                            if (funcDepth == 0)
                                topLevelLocals.Add(tokens[i + 2].Text);
                            else if (scopeStack.Count > 0)
                                scopeStack.Peek().Locals.Add(tokens[i + 2].Text);
                        }
                        continue;
                    }

                    // local a, b, c [= ...]
                    int p = i + 1;
                    while (p < tokens.Count && tokens[p].Kind == TILuaTokenKind.Identifier)
                    {
                        string varName = tokens[p].Text;
                        if (funcDepth == 0)
                            topLevelLocals.Add(varName);
                        else if (scopeStack.Count > 0)
                            scopeStack.Peek().Locals.Add(varName);

                        p++;
                        // Skip Lua 5.4 attribute <const> / <close>
                        if (p + 2 < tokens.Count && tokens[p].Text == "<" && tokens[p + 2].Text == ">")
                            p += 3;

                        if (p < tokens.Count && tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == ",")
                            p++;
                        else
                            break;
                    }
                    // Advance past declaration names (keep '=' and RHS in loop so nested functions in RHS are seen)
                    i = p - 1;
                    continue;
                }
            }

            // Inside a function: detect assignment to a top-level local (x = ..., x.k = ..., x[k] = ...)
            if (funcDepth > 0 && tok.Kind == TILuaTokenKind.Identifier &&
                topLevelLocals.Contains(tok.Text) && !IsShadowedInFunction(tok.Text))
            {
                // Must start a statement or follow ',' in multi-assignment, and not follow '.' or ':'
                bool precededByMemberOp = i > 0 && tokens[i - 1].Kind == TILuaTokenKind.Symbol &&
                    (tokens[i - 1].Text == "." || tokens[i - 1].Text == ":");
                if (precededByMemberOp)
                    continue;

                // Ensure not inside a table constructor field `key = value`
                bool inTableField = i > 0 && tokens[i - 1].Kind == TILuaTokenKind.Symbol &&
                    (tokens[i - 1].Text == "{" || tokens[i - 1].Text == ";");
                if (inTableField && i + 1 < tokens.Count && tokens[i + 1].Kind == TILuaTokenKind.Symbol && tokens[i + 1].Text == "=")
                    continue;

                if (IsAssignmentTarget(tokens, i))
                {
                    if (reportedLocals.Add((tok.Line, tok.Text)))
                    {
                        result.Diagnostics.Add(new TILuaDiagnostic
                        {
                            Severity = TILuaDiagnosticSeverity.Hint,
                            Line = tok.Line,
                            Code = "local_not_saved",
                            Message = $"'{tok.Text}' is forgotten when a saved game is loaded. Use state.{tok.Text}."
                        });
                    }
                }
            }
        }
    }

    private static bool IsAssignmentTarget(List<TILuaToken> tokens, int identIndex)
    {
        // Walk optional suffix chain: .field or [expr]
        int p = identIndex + 1;
        while (p < tokens.Count)
        {
            if (tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == "." &&
                p + 1 < tokens.Count && tokens[p + 1].Kind == TILuaTokenKind.Identifier)
            {
                p += 2;
                continue;
            }
            if (tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == "[")
            {
                int depth = 1;
                p++;
                while (p < tokens.Count && depth > 0)
                {
                    if (tokens[p].Kind == TILuaTokenKind.Symbol)
                    {
                        if (tokens[p].Text == "[") depth++;
                        else if (tokens[p].Text == "]") depth--;
                    }
                    p++;
                }
                continue;
            }
            break;
        }

        if (p >= tokens.Count || tokens[p].Kind != TILuaTokenKind.Symbol)
            return false;

        if (tokens[p].Text == "=")
        {
            // Exclude table constructor key `{ name = val }` by checking enclosing delimiter balance before identIndex
            if (IsInsideTableConstructor(tokens, identIndex))
                return false;
            return true;
        }

        // Multi-assignment: a, b = ...
        if (tokens[p].Text == "," && !IsInsideTableConstructor(tokens, identIndex) && !IsInsideParens(tokens, identIndex))
        {
            // Look ahead on the same statement for '=' before any '(' or keyword
            int q = p + 1;
            while (q < tokens.Count && tokens[q].Line == tokens[identIndex].Line)
            {
                if (tokens[q].Kind == TILuaTokenKind.Symbol && tokens[q].Text == "=")
                    return true;
                if (tokens[q].Kind == TILuaTokenKind.Keyword)
                    break;
                q++;
            }
        }

        return false;
    }

    private static bool IsInsideTableConstructor(List<TILuaToken> tokens, int index)
    {
        int braceDepth = 0;
        int parenDepth = 0;
        for (int i = index - 1; i >= 0; i--)
        {
            if (tokens[i].Kind == TILuaTokenKind.Symbol)
            {
                string t = tokens[i].Text;
                if (t == "}") braceDepth++;
                else if (t == "{")
                {
                    if (braceDepth == 0) return true;
                    braceDepth--;
                }
                else if (t == ")") parenDepth++;
                else if (t == "(")
                {
                    if (parenDepth == 0) return false;
                    parenDepth--;
                }
            }
            else if (tokens[i].Kind == TILuaTokenKind.Keyword &&
                (tokens[i].Text == "function" || tokens[i].Text == "end" || tokens[i].Text == "then" || tokens[i].Text == "do"))
            {
                return false;
            }
        }
        return false;
    }

    private static bool IsInsideParens(List<TILuaToken> tokens, int index)
    {
        int parenDepth = 0;
        for (int i = index - 1; i >= 0; i--)
        {
            if (tokens[i].Kind == TILuaTokenKind.Symbol)
            {
                if (tokens[i].Text == ")") parenDepth++;
                else if (tokens[i].Text == "(")
                {
                    if (parenDepth == 0) return true;
                    parenDepth--;
                }
            }
            else if (tokens[i].Kind == TILuaTokenKind.Keyword &&
                (tokens[i].Text == "function" || tokens[i].Text == "end" || tokens[i].Text == "then" || tokens[i].Text == "do"))
            {
                return false;
            }
        }
        return false;
    }

    private static void CheckCallArgumentsAndBuildCallGraph(
        List<TILuaToken> tokens,
        Map map,
        TILuaFunctionCatalog catalog,
        Dictionary<string, TILuaFunctionSummary> definedFunctions,
        TILuaAnalysisResult result)
    {
        // Track enclosing function name & its local/param names
        var blockStack = new Stack<(string Kind, string FuncName, HashSet<string> Locals)>();

        string CurrentCallerName()
        {
            foreach (var b in blockStack)
            {
                if (!string.IsNullOrEmpty(b.FuncName))
                    return $"Lua: {b.FuncName}";
            }
            return "Lua: (top level)";
        }

        bool IsLocalOrParamInCurrentFunc(string name)
        {
            foreach (var b in blockStack)
            {
                if (b.Locals.Contains(name))
                    return true;
                if (b.Kind == "function")
                    break;
            }
            return false;
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];

            if (tok.Kind == TILuaTokenKind.Keyword)
            {
                if (tok.Text == "function")
                {
                    string fnName = null;
                    int p = i + 1;
                    if (p < tokens.Count && tokens[p].Kind == TILuaTokenKind.Identifier)
                        fnName = tokens[p].Text;

                    var locals = new HashSet<string>(StringComparer.Ordinal);
                    while (p < tokens.Count && !(tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == "("))
                        p++;
                    if (p < tokens.Count && tokens[p].Text == "(")
                    {
                        p++;
                        while (p < tokens.Count && !(tokens[p].Kind == TILuaTokenKind.Symbol && tokens[p].Text == ")"))
                        {
                            if (tokens[p].Kind == TILuaTokenKind.Identifier)
                                locals.Add(tokens[p].Text);
                            p++;
                        }
                    }

                    blockStack.Push(("function", fnName, locals));
                    i = Math.Min(p, tokens.Count - 1);
                    continue;
                }
                if (tok.Text == "if" || tok.Text == "repeat")
                {
                    blockStack.Push((tok.Text, null, new HashSet<string>(StringComparer.Ordinal)));
                    continue;
                }
                if (tok.Text == "for")
                {
                    var locals = new HashSet<string>(StringComparer.Ordinal);
                    int p = i + 1;
                    while (p < tokens.Count && tokens[p].Kind == TILuaTokenKind.Identifier)
                    {
                        locals.Add(tokens[p].Text);
                        p++;
                        if (p < tokens.Count && tokens[p].Text == ",") p++;
                        else break;
                    }
                    blockStack.Push(("for_header", null, locals));
                    continue;
                }
                if (tok.Text == "while")
                {
                    blockStack.Push(("while_header", null, new HashSet<string>(StringComparer.Ordinal)));
                    continue;
                }
                if (tok.Text == "do")
                {
                    if (blockStack.Count > 0 && (blockStack.Peek().Kind == "for_header" || blockStack.Peek().Kind == "while_header"))
                    {
                        var top = blockStack.Pop();
                        blockStack.Push(("loop", null, top.Locals));
                    }
                    else
                    {
                        blockStack.Push(("do", null, new HashSet<string>(StringComparer.Ordinal)));
                    }
                    continue;
                }
                if (tok.Text == "end" || tok.Text == "until")
                {
                    if (blockStack.Count > 0)
                        blockStack.Pop();
                    continue;
                }
                if (tok.Text == "local" && blockStack.Count > 0)
                {
                    int p = i + 1;
                    while (p < tokens.Count && tokens[p].Kind == TILuaTokenKind.Identifier)
                    {
                        blockStack.Peek().Locals.Add(tokens[p].Text);
                        p++;
                        if (p < tokens.Count && tokens[p].Text == ",") p++;
                        else break;
                    }
                    continue;
                }
            }

            if (tok.Kind != TILuaTokenKind.Identifier)
                continue;

            bool isMemberAccess = i > 0 && tokens[i - 1].Kind == TILuaTokenKind.Symbol &&
                (tokens[i - 1].Text == "." || tokens[i - 1].Text == ":");
            if (isMemberAccess)
                continue;

            if (i + 1 >= tokens.Count)
                continue;

            var next = tokens[i + 1];

            // Direct call to a user-defined function -> record in call graph
            if (definedFunctions.TryGetValue(tok.Text, out var calleeSummary) &&
                ((next.Kind == TILuaTokenKind.Symbol && (next.Text == "(" || next.Text == "{")) || next.Kind == TILuaTokenKind.String))
            {
                string caller = CurrentCallerName();
                if (!calleeSummary.CalledBy.Contains(caller))
                    calleeSummary.CalledBy.Add(caller);
            }

            // Table-style call: Units { House = "Nod", Type = "2TNK", Tag = "...", Near = 12 }
            if (next.Kind == TILuaTokenKind.Symbol && next.Text == "{")
            {
                if (tok.Text == "Units" || tok.Text == "Count" ||
                    (catalog.GlobalsByName.TryGetValue(tok.Text, out var tableEntry) &&
                     tableEntry.ParsedArguments.Any(a => a.IsTableFilter)))
                {
                    ValidateTableFilterCall(tokens, i + 1, map, result);
                }
                continue;
            }

            // Parenthesized call: Func(arg0, arg1, ...)
            if (next.Kind == TILuaTokenKind.Symbol && next.Text == "(")
            {
                var argSpecs = GetEffectiveArgSpecs(tok.Text, catalog);
                if (argSpecs == null || argSpecs.Count == 0)
                    continue;

                var args = ParseCallArguments(tokens, i + 1);
                for (int a = 0; a < args.Count && a < argSpecs.Count; a++)
                {
                    var spec = argSpecs[a];
                    if (spec.IsVariadic || spec.CompletionKind == TILuaArgCompletionKind.None)
                        continue;

                    var argTokens = args[a];
                    if (argTokens.Count != 1)
                        continue; // Calculated expression: never guess!

                    var argTok = argTokens[0];
                    ValidateSingleLiteralArgument(
                        argTok,
                        spec,
                        map,
                        definedFunctions,
                        IsLocalOrParamInCurrentFunc,
                        CurrentCallerName(),
                        result);
                }
            }
            // Single string call without parens: FireTrigger "MyTrig"
            else if (next.Kind == TILuaTokenKind.String)
            {
                var argSpecs = GetEffectiveArgSpecs(tok.Text, catalog);
                if (argSpecs != null && argSpecs.Count > 0 && argSpecs[0].CompletionKind != TILuaArgCompletionKind.None)
                {
                    ValidateSingleLiteralArgument(
                        next,
                        argSpecs[0],
                        map,
                        definedFunctions,
                        IsLocalOrParamInCurrentFunc,
                        CurrentCallerName(),
                        result);
                }
            }
        }
    }

    private static IReadOnlyList<TILuaArgumentSpec> GetEffectiveArgSpecs(string funcName, TILuaFunctionCatalog catalog)
    {
        if (catalog.GlobalsByName.TryGetValue(funcName, out var entry) && entry.ParsedArguments.Count > 0)
            return entry.ParsedArguments;

        // Built-in fallback specs for core engine functions even if LuaFunctions.ini is custom/minimal
        return funcName switch
        {
            "After" or "Every" => TILuaFunctionCatalog.ParseArguments(funcName, "seconds, \"Function\", ..."),
            "Cancel" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Function\""),
            "WhenNear" => TILuaFunctionCatalog.ParseArguments(funcName, "place, cells, house, \"Function\", ..."),
            "WhenDead" => TILuaFunctionCatalog.ParseArguments(funcName, "units, \"Function\", ..."),
            "SendTeam" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Team\", waypoint"),
            "FireTrigger" or "EnableTrigger" or "DisableTrigger" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Trigger\""),
            "Create" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Type\", house, place, count"),
            "GetLocal" => TILuaFunctionCatalog.ParseArguments(funcName, "variable"),
            "SetLocal" => TILuaFunctionCatalog.ParseArguments(funcName, "variable, value"),
            "GetGlobal" => TILuaFunctionCatalog.ParseArguments(funcName, "variable"),
            "SetGlobal" => TILuaFunctionCatalog.ParseArguments(funcName, "variable, value"),
            "Speak" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Speech\""),
            "Sound" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Sound\", waypoint"),
            "Music" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Theme\""),
            "House" => TILuaFunctionCatalog.ParseArguments(funcName, "\"Name\""),
            "Reveal" => TILuaFunctionCatalog.ParseArguments(funcName, "place, cells"),
            "RadarPing" or "Flare" => TILuaFunctionCatalog.ParseArguments(funcName, "waypoint"),
            "Camera" => TILuaFunctionCatalog.ParseArguments(funcName, "waypoint, speed"),
            _ => null
        };
    }

    private static List<List<TILuaToken>> ParseCallArguments(List<TILuaToken> tokens, int openParenIndex)
    {
        var args = new List<List<TILuaToken>>();
        var current = new List<TILuaToken>();
        int parenDepth = 0;
        int braceDepth = 0;
        int bracketDepth = 0;

        for (int i = openParenIndex + 1; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.Kind == TILuaTokenKind.Symbol)
            {
                if (tok.Text == "(") { parenDepth++; current.Add(tok); continue; }
                if (tok.Text == ")")
                {
                    if (parenDepth == 0)
                    {
                        if (current.Count > 0 || args.Count > 0)
                            args.Add(current);
                        break;
                    }
                    parenDepth--;
                    current.Add(tok);
                    continue;
                }
                if (tok.Text == "{") { braceDepth++; current.Add(tok); continue; }
                if (tok.Text == "}") { braceDepth = Math.Max(0, braceDepth - 1); current.Add(tok); continue; }
                if (tok.Text == "[") { bracketDepth++; current.Add(tok); continue; }
                if (tok.Text == "]") { bracketDepth = Math.Max(0, bracketDepth - 1); current.Add(tok); continue; }
                if (tok.Text == "," && parenDepth == 0 && braceDepth == 0 && bracketDepth == 0)
                {
                    args.Add(current);
                    current = new List<TILuaToken>();
                    continue;
                }
            }
            current.Add(tok);
        }

        return args;
    }

    private static void ValidateTableFilterCall(List<TILuaToken> tokens, int openBraceIndex, Map map, TILuaAnalysisResult result)
    {
        if (map == null)
            return;

        int depth = 1;
        for (int i = openBraceIndex + 1; i < tokens.Count && depth > 0; i++)
        {
            if (tokens[i].Kind == TILuaTokenKind.Symbol)
            {
                if (tokens[i].Text == "{") { depth++; continue; }
                if (tokens[i].Text == "}") { depth--; continue; }
            }

            if (depth != 1)
                continue;

            if (tokens[i].Kind == TILuaTokenKind.Identifier &&
                i + 2 < tokens.Count &&
                tokens[i + 1].Kind == TILuaTokenKind.Symbol && tokens[i + 1].Text == "=")
            {
                // Make sure value is a single literal token before ',' or '}'
                bool singleTokenValue = i + 3 < tokens.Count &&
                    tokens[i + 3].Kind == TILuaTokenKind.Symbol &&
                    (tokens[i + 3].Text == "," || tokens[i + 3].Text == "}" || tokens[i + 3].Text == ";");
                if (!singleTokenValue)
                    continue;

                var valTok = tokens[i + 2];
                string key = tokens[i].Text;
                var kind = key switch
                {
                    "House" => TILuaArgCompletionKind.House,
                    "Type" => TILuaArgCompletionKind.Type,
                    "Tag" => TILuaArgCompletionKind.Tag,
                    "Near" => TILuaArgCompletionKind.Waypoint,
                    _ => TILuaArgCompletionKind.None
                };

                if (kind != TILuaArgCompletionKind.None)
                {
                    ValidateMapEntityLiteral(valTok, kind, map, result);
                }
            }
        }
    }

    private static void ValidateSingleLiteralArgument(
        TILuaToken argTok,
        TILuaArgumentSpec spec,
        Map map,
        Dictionary<string, TILuaFunctionSummary> definedFunctions,
        Func<string, bool> isLocalOrParam,
        string callerName,
        TILuaAnalysisResult result)
    {
        if (spec.CompletionKind == TILuaArgCompletionKind.Function)
        {
            if (argTok.Kind == TILuaTokenKind.String)
            {
                string fnName = argTok.StringValue;
                if (definedFunctions.TryGetValue(fnName, out var summary))
                {
                    if (!summary.CalledBy.Contains(callerName))
                        summary.CalledBy.Add(callerName);
                }
                else
                {
                    string suggestion = FindClosestMatch(fnName, definedFunctions.Keys);
                    string msg = suggestion != null
                        ? $"There is no function '{fnName}' in this script. Did you mean '{suggestion}'?"
                        : $"There is no function '{fnName}' in this script.";
                    result.Diagnostics.Add(new TILuaDiagnostic
                    {
                        Severity = TILuaDiagnosticSeverity.Warning,
                        Line = argTok.Line,
                        Code = "missing_callback_function",
                        Message = msg
                    });
                }
            }
            else if (argTok.Kind == TILuaTokenKind.Identifier &&
                definedFunctions.ContainsKey(argTok.Text) &&
                !isLocalOrParam(argTok.Text))
            {
                result.Diagnostics.Add(new TILuaDiagnostic
                {
                    Severity = TILuaDiagnosticSeverity.Warning,
                    Line = argTok.Line,
                    Code = "unquoted_function_name",
                    Message = $"Put the function name in quotes: \"{argTok.Text}\"."
                });
            }
            return;
        }

        if (map != null)
            ValidateMapEntityLiteral(argTok, spec.CompletionKind, map, result);
    }

    private static void ValidateMapEntityLiteral(TILuaToken argTok, TILuaArgCompletionKind kind, Map map, TILuaAnalysisResult result)
    {
        switch (kind)
        {
            case TILuaArgCompletionKind.Team:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    string val = argTok.StringValue;
                    var allTeams = map.TeamTypes.Concat(map.Rules?.TeamTypes ?? Enumerable.Empty<TeamType>()).ToList();
                    bool found = allTeams.Any(t =>
                        string.Equals(t.Name, val, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.ININame, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, allTeams.Select(t => t.Name).Where(s => !string.IsNullOrEmpty(s)));
                        AddMapMissingDiag(result, argTok.Line, "missing_team", "team", val, sug);
                    }
                }
                break;

            case TILuaArgCompletionKind.Trigger:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    string val = argTok.StringValue;
                    bool found = map.Triggers.Any(t =>
                        string.Equals(t.Name, val, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.ID, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, map.Triggers.Select(t => t.Name).Where(s => !string.IsNullOrEmpty(s)));
                        AddMapMissingDiag(result, argTok.Line, "missing_trigger", "trigger", val, sug);
                    }
                }
                break;

            case TILuaArgCompletionKind.Tag:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    string val = argTok.StringValue;
                    bool found = map.Tags.Any(t =>
                        string.Equals(t.Name, val, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.ID, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, map.Tags.Select(t => t.Name).Where(s => !string.IsNullOrEmpty(s)));
                        AddMapMissingDiag(result, argTok.Line, "missing_tag", "tag", val, sug);
                    }
                }
                break;

            case TILuaArgCompletionKind.Type:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    var allTechnos = map.GetAllTechnoTypes();
                    if (allTechnos.Count == 0)
                        return;
                    string val = argTok.StringValue;
                    bool found = allTechnos.Any(t => string.Equals(t.ININame, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, allTechnos.Select(t => t.ININame));
                        AddMapMissingDiag(result, argTok.Line, "missing_type", "unit or building type", val, sug);
                    }
                }
                break;

            case TILuaArgCompletionKind.Waypoint:
                if (argTok.Kind == TILuaTokenKind.Number)
                {
                    if (int.TryParse(argTok.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wpNum))
                    {
                        if (!map.Waypoints.Exists(w => w.Identifier == wpNum))
                        {
                            result.Diagnostics.Add(new TILuaDiagnostic
                            {
                                Severity = TILuaDiagnosticSeverity.Warning,
                                Line = argTok.Line,
                                Code = "missing_waypoint",
                                Message = $"This map has no waypoint {wpNum}."
                            });
                        }
                    }
                }
                else if (argTok.Kind == TILuaTokenKind.String)
                {
                    string val = argTok.StringValue.Trim();
                    int wpNum = -1;
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                        wpNum = parsed;
                    else if (TriggerSentenceFormatter.TryParseAlphaWaypoint(val, out int alphaWp))
                        wpNum = alphaWp;

                    if (wpNum < 0 || !map.Waypoints.Exists(w => w.Identifier == wpNum))
                    {
                        result.Diagnostics.Add(new TILuaDiagnostic
                        {
                            Severity = TILuaDiagnosticSeverity.Warning,
                            Line = argTok.Line,
                            Code = "missing_waypoint",
                            Message = $"This map has no waypoint '{val}'."
                        });
                    }
                }
                break;

            case TILuaArgCompletionKind.LocalVariable:
                if (argTok.Kind == TILuaTokenKind.String)
                {
                    string val = argTok.StringValue;
                    bool found = map.LocalVariables.Any(v => string.Equals(v.Name, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, map.LocalVariables.Select(v => v.Name));
                        AddMapMissingDiag(result, argTok.Line, "missing_local_var", "local variable", val, sug);
                    }
                }
                else if (argTok.Kind == TILuaTokenKind.Number &&
                    int.TryParse(argTok.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                {
                    if (!map.LocalVariables.Exists(v => v.Index == idx))
                    {
                        result.Diagnostics.Add(new TILuaDiagnostic
                        {
                            Severity = TILuaDiagnosticSeverity.Warning,
                            Line = argTok.Line,
                            Code = "missing_local_var",
                            Message = $"This map has no local variable #{idx}."
                        });
                    }
                }
                break;

            case TILuaArgCompletionKind.GlobalVariable:
                if (map.Rules?.GlobalVariables == null || map.Rules.GlobalVariables.Count == 0)
                    return;
                if (argTok.Kind == TILuaTokenKind.String)
                {
                    string val = argTok.StringValue;
                    bool found = map.Rules.GlobalVariables.Any(v => string.Equals(v.Name, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, map.Rules.GlobalVariables.Select(v => v.Name));
                        AddMapMissingDiag(result, argTok.Line, "missing_global_var", "global variable", val, sug);
                    }
                }
                else if (argTok.Kind == TILuaTokenKind.Number &&
                    int.TryParse(argTok.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                {
                    if (!map.Rules.GlobalVariables.Exists(v => v.Index == idx))
                    {
                        result.Diagnostics.Add(new TILuaDiagnostic
                        {
                            Severity = TILuaDiagnosticSeverity.Warning,
                            Line = argTok.Line,
                            Code = "missing_global_var",
                            Message = $"There is no global variable #{idx}."
                        });
                    }
                }
                break;

            case TILuaArgCompletionKind.Speech:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    var speeches = map.EditorConfig?.Speeches?.List;
                    if (speeches == null || speeches.Count == 0)
                        return;
                    string val = argTok.StringValue;
                    bool found = speeches.Any(s => string.Equals(s.Name, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, speeches.Select(s => s.Name));
                        AddMapMissingDiag(result, argTok.Line, "missing_speech", "speech", val, sug);
                    }
                }
                break;

            case TILuaArgCompletionKind.Sound:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    var sounds = map.Rules?.Sounds?.List;
                    if (sounds == null || sounds.Count == 0)
                        return;
                    string val = argTok.StringValue;
                    bool found = sounds.Any(s => string.Equals(s.Name, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, sounds.Select(s => s.Name));
                        AddMapMissingDiag(result, argTok.Line, "missing_sound", "sound", val, sug);
                    }
                }
                break;

            case TILuaArgCompletionKind.Theme:
                if (argTok.Kind != TILuaTokenKind.String)
                    return;
                {
                    var themes = map.Rules?.Themes?.List;
                    if (themes == null || themes.Count == 0)
                        return;
                    string val = argTok.StringValue;
                    bool found = themes.Any(t =>
                        string.Equals(t.ININame, val, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.Name, val, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                    {
                        string sug = FindClosestMatch(val, themes.Select(t => t.ININame));
                        AddMapMissingDiag(result, argTok.Line, "missing_theme", "music theme", val, sug);
                    }
                }
                break;
        }
    }

    private static void AddMapMissingDiag(TILuaAnalysisResult result, int line, string code, string noun, string value, string suggestion)
    {
        string sugText = suggestion != null ? $" Did you mean '{suggestion}'?" : string.Empty;
        result.Diagnostics.Add(new TILuaDiagnostic
        {
            Severity = TILuaDiagnosticSeverity.Warning,
            Line = line,
            Code = code,
            Message = $"This map has no {noun} '{value}'.{sugText}"
        });
    }

    public static string FindClosestMatch(string input, IEnumerable<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(input) || candidates == null)
            return null;

        string best = null;
        int bestDist = int.MaxValue;
        int maxAllowed = Math.Max(2, input.Length / 3);

        foreach (string cand in candidates)
        {
            if (string.IsNullOrEmpty(cand))
                continue;

            if (string.Equals(input, cand, StringComparison.OrdinalIgnoreCase))
                return cand;

            int dist = LevenshteinDistance(input, cand);
            if (dist <= maxAllowed && dist < bestDist)
            {
                bestDist = dist;
                best = cand;
            }
        }

        return best;
    }

    private static int LevenshteinDistance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        int n = a.Length;
        int m = b.Length;
        if (Math.Abs(n - m) > 4)
            return 99;

        int[] prev = new int[m + 1];
        int[] curr = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }
}
