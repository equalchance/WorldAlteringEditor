using MapEditorLibrary.Models;

namespace MapEditorLibrary.TI;

public enum TILuaHighlightKind
{
    Plain,
    Keyword,
    String,
    Number,
    Comment,
    GameFunction,
    OwnFunction
}

public readonly struct TILuaHighlightSpan
{
    public int StartCol { get; init; }
    public int Length { get; init; }
    public TILuaHighlightKind Kind { get; init; }
}

/// <summary>
/// Per-line multiline state at the start of a line (long string or long comment bracket level).
/// </summary>
public readonly struct TILuaLineState : IEquatable<TILuaLineState>
{
    public int BlockLevel { get; init; } // -1 = normal code, >= 0 = inside [=[...]=] with BlockLevel '=' signs
    public bool IsComment { get; init; }

    public static TILuaLineState Normal => new() { BlockLevel = -1, IsComment = false };

    public bool Equals(TILuaLineState other) => BlockLevel == other.BlockLevel && IsComment == other.IsComment;
    public override bool Equals(object obj) => obj is TILuaLineState other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(BlockLevel, IsComment);
}

/// <summary>
/// Fast, line-incremental Lua 5.4 syntax highlighter so 5,000+ line scripts stay fluid.
/// </summary>
public sealed class TILuaSyntaxHighlighter
{
    private readonly List<TILuaLineState> lineStartStates = new();
    private int validStateCount;

    public HashSet<string> GameFunctions { get; } = new(StringComparer.Ordinal);
    public HashSet<string> OwnFunctions { get; } = new(StringComparer.Ordinal);

    public TILuaSyntaxHighlighter()
    {
        foreach (string b in TILuaAnalyzer.AllowedLuaBuiltins)
            GameFunctions.Add(b);
    }

    public void LoadCatalog(TILuaFunctionCatalog catalog)
    {
        GameFunctions.Clear();
        foreach (string b in TILuaAnalyzer.AllowedLuaBuiltins)
            GameFunctions.Add(b);

        if (catalog == null)
            return;

        foreach (string g in catalog.GlobalsByName.Keys)
            GameFunctions.Add(g);
        foreach (string cb in catalog.CallbacksByName.Keys)
            GameFunctions.Add(cb);
        foreach (string m in catalog.MethodsByShortName.Keys)
            GameFunctions.Add(m);
    }

    public void SetOwnFunctions(IEnumerable<string> names)
    {
        OwnFunctions.Clear();
        if (names == null)
            return;
        foreach (string n in names)
        {
            if (!string.IsNullOrEmpty(n))
                OwnFunctions.Add(n);
        }
    }

    public void InvalidateFromLine(int lineIndex)
    {
        if (lineIndex < 0) lineIndex = 0;
        if (lineIndex < validStateCount)
            validStateCount = lineIndex;
    }

    public void EnsureStatesUpTo(IReadOnlyList<string> lines, int targetLineInclusive)
    {
        int count = lines.Count;
        if (count == 0)
        {
            lineStartStates.Clear();
            validStateCount = 0;
            return;
        }

        if (lineStartStates.Count > count)
            lineStartStates.RemoveRange(count, lineStartStates.Count - count);
        while (lineStartStates.Count < count)
            lineStartStates.Add(TILuaLineState.Normal);

        int limit = Math.Min(count - 1, Math.Max(0, targetLineInclusive));
        if (validStateCount <= 0)
        {
            lineStartStates[0] = TILuaLineState.Normal;
            validStateCount = 1;
        }

        for (int i = validStateCount - 1; i < limit; i++)
        {
            var nextState = ComputeNextLineState(lines[i], lineStartStates[i]);
            lineStartStates[i + 1] = nextState;
            validStateCount = i + 2;
        }
    }

    public List<TILuaHighlightSpan> HighlightLine(IReadOnlyList<string> lines, int lineIndex)
    {
        var spans = new List<TILuaHighlightSpan>();
        if (lineIndex < 0 || lineIndex >= lines.Count)
            return spans;

        EnsureStatesUpTo(lines, lineIndex);
        string line = lines[lineIndex];
        if (string.IsNullOrEmpty(line))
            return spans;

        TokenizeLine(line, lineStartStates[lineIndex], spans);
        return spans;
    }

    private TILuaLineState ComputeNextLineState(string line, TILuaLineState startState)
    {
        return TokenizeLine(line ?? string.Empty, startState, null);
    }

    private TILuaLineState TokenizeLine(string line, TILuaLineState state, List<TILuaHighlightSpan> spans)
    {
        int len = line.Length;
        int i = 0;

        void Emit(int start, int length, TILuaHighlightKind kind)
        {
            if (spans != null && length > 0)
                spans.Add(new TILuaHighlightSpan { StartCol = start, Length = length, Kind = kind });
        }

        while (i < len)
        {
            if (state.BlockLevel >= 0)
            {
                int start = i;
                int closePos = FindLongBracketClose(line, i, state.BlockLevel);
                var kind = state.IsComment ? TILuaHighlightKind.Comment : TILuaHighlightKind.String;
                if (closePos < 0)
                {
                    Emit(start, len - start, kind);
                    return state;
                }
                int after = closePos + 2 + state.BlockLevel;
                Emit(start, after - start, kind);
                i = after;
                state = TILuaLineState.Normal;
                continue;
            }

            char c = line[i];

            // Whitespace
            if (c == ' ' || c == '\t')
            {
                int start = i;
                while (i < len && (line[i] == ' ' || line[i] == '\t')) i++;
                Emit(start, i - start, TILuaHighlightKind.Plain);
                continue;
            }

            // Comment
            if (c == '-' && i + 1 < len && line[i + 1] == '-')
            {
                int start = i;
                if (i + 2 < len && line[i + 2] == '[' && TryMatchOpenLongBracket(line, i + 2, out int eq, out int afterOpen))
                {
                    int closePos = FindLongBracketClose(line, afterOpen, eq);
                    if (closePos < 0)
                    {
                        Emit(start, len - start, TILuaHighlightKind.Comment);
                        return new TILuaLineState { BlockLevel = eq, IsComment = true };
                    }
                    int after = closePos + 2 + eq;
                    Emit(start, after - start, TILuaHighlightKind.Comment);
                    i = after;
                    continue;
                }

                Emit(start, len - start, TILuaHighlightKind.Comment);
                return TILuaLineState.Normal;
            }

            // Long string
            if (c == '[' && TryMatchOpenLongBracket(line, i, out int strEq, out int strAfterOpen))
            {
                int start = i;
                int closePos = FindLongBracketClose(line, strAfterOpen, strEq);
                if (closePos < 0)
                {
                    Emit(start, len - start, TILuaHighlightKind.String);
                    return new TILuaLineState { BlockLevel = strEq, IsComment = false };
                }
                int after = closePos + 2 + strEq;
                Emit(start, after - start, TILuaHighlightKind.String);
                i = after;
                continue;
            }

            // Short quoted string
            if (c == '"' || c == '\'')
            {
                int start = i;
                char q = c;
                i++;
                while (i < len)
                {
                    if (line[i] == '\\' && i + 1 < len) { i += 2; continue; }
                    if (line[i] == q) { i++; break; }
                    i++;
                }
                Emit(start, i - start, TILuaHighlightKind.String);
                continue;
            }

            // Number
            if ((c >= '0' && c <= '9') || (c == '.' && i + 1 < len && line[i + 1] >= '0' && line[i + 1] <= '9'))
            {
                int start = i;
                if (c == '0' && i + 1 < len && (line[i + 1] == 'x' || line[i + 1] == 'X'))
                {
                    i += 2;
                    while (i < len && (IsHex(line[i]) || line[i] == '.')) i++;
                }
                else
                {
                    while (i < len && line[i] >= '0' && line[i] <= '9') i++;
                    if (i < len && line[i] == '.' && (i + 1 >= len || line[i + 1] != '.'))
                    {
                        i++;
                        while (i < len && line[i] >= '0' && line[i] <= '9') i++;
                    }
                    if (i < len && (line[i] == 'e' || line[i] == 'E'))
                    {
                        i++;
                        if (i < len && (line[i] == '+' || line[i] == '-')) i++;
                        while (i < len && line[i] >= '0' && line[i] <= '9') i++;
                    }
                }
                Emit(start, i - start, TILuaHighlightKind.Number);
                continue;
            }

            // Identifier / keyword / function
            if (TILuaLexer.IsIdentStart(c))
            {
                int start = i;
                i++;
                while (i < len && TILuaLexer.IsIdentPart(line[i])) i++;
                string word = line[start..i];
                var kind = TILuaHighlightKind.Plain;
                if (TILuaLexer.Keywords.Contains(word))
                    kind = TILuaHighlightKind.Keyword;
                else if (OwnFunctions.Contains(word))
                    kind = TILuaHighlightKind.OwnFunction;
                else if (GameFunctions.Contains(word))
                    kind = TILuaHighlightKind.GameFunction;
                Emit(start, i - start, kind);
                continue;
            }

            // Any other char (including UTF-8 / punctuation)
            {
                int start = i;
                i++;
                while (i < len && !IsTokenBoundary(line[i]))
                    i++;
                Emit(start, i - start, TILuaHighlightKind.Plain);
            }
        }

        return state;
    }

    private static bool IsTokenBoundary(char c)
    {
        return c == ' ' || c == '\t' || c == '-' || c == '"' || c == '\'' || c == '[' ||
               (c >= '0' && c <= '9') || TILuaLexer.IsIdentStart(c);
    }

    private static bool IsHex(char c)
        => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool TryMatchOpenLongBracket(string line, int pos, out int eqCount, out int afterOpen)
    {
        eqCount = 0;
        afterOpen = pos;
        if (pos >= line.Length || line[pos] != '[')
            return false;

        int p = pos + 1;
        while (p < line.Length && line[p] == '=')
        {
            eqCount++;
            p++;
        }
        if (p < line.Length && line[p] == '[')
        {
            afterOpen = p + 1;
            return true;
        }
        return false;
    }

    private static int FindLongBracketClose(string line, int start, int eqCount)
    {
        for (int i = start; i < line.Length; i++)
        {
            if (line[i] != ']')
                continue;

            int p = i + 1;
            int eq = 0;
            while (eq < eqCount && p < line.Length && line[p] == '=')
            {
                eq++;
                p++;
            }
            if (eq == eqCount && p < line.Length && line[p] == ']')
                return i;
        }
        return -1;
    }
}

public sealed class TILuaCompletionItem
{
    public string InsertText { get; init; } = string.Empty;
    public string DisplayText { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string KindLabel { get; init; } = string.Empty;
}

public sealed class TILuaCallContext
{
    public string FunctionName { get; init; } = string.Empty;
    public int ArgumentIndex { get; init; }
    public bool IsInsideString { get; init; }
    public string StringPrefix { get; init; } = string.Empty;
    public int ReplaceStartCol { get; init; }
    public int ReplaceEndCol { get; init; }
    public string TableFieldName { get; init; } = string.Empty;
    public bool IsAfterColon { get; init; }
    public string DotOwnerName { get; init; } = string.Empty;
    public string IdentifierPrefix { get; init; } = string.Empty;
}

/// <summary>
/// Inspects text around the caret to drive live call-signature hints and context-aware autocomplete
/// (functions, own functions, methods, fields, and quoted map names).
/// </summary>
public static class TILuaCompletionProvider
{
    public static TILuaCallContext AnalyzeCaretContext(IReadOnlyList<string> lines, int caretLine, int caretCol)
    {
        if (lines == null || caretLine < 0 || caretLine >= lines.Count)
            return new TILuaCallContext();

        string line = lines[caretLine] ?? string.Empty;
        caretCol = Math.Clamp(caretCol, 0, line.Length);

        // 1. Check if caret is inside a string literal on this line
        bool inStr = false;
        char strQuote = '\0';
        int strContentStart = 0;
        for (int i = 0; i < caretCol; i++)
        {
            char c = line[i];
            if (!inStr)
            {
                if (c == '-' && i + 1 < caretCol && line[i + 1] == '-')
                    return new TILuaCallContext(); // inside line comment
                if (c == '"' || c == '\'')
                {
                    inStr = true;
                    strQuote = c;
                    strContentStart = i + 1;
                }
            }
            else
            {
                if (c == '\\') { i++; continue; }
                if (c == strQuote)
                    inStr = false;
            }
        }

        // Find enclosing call on this line (or up to 8 lines above for multiline calls).
        // When caret is inside a string literal, start scanning immediately before its opening quote.
        int callScanCol = inStr ? Math.Max(0, strContentStart - 1) : caretCol;
        var (callFunc, argIndex, tableField) = FindEnclosingCall(lines, caretLine, callScanCol);

        if (inStr)
        {
            int strEnd = caretCol;
            while (strEnd < line.Length && line[strEnd] != strQuote)
            {
                if (line[strEnd] == '\\' && strEnd + 1 < line.Length) strEnd += 2;
                else strEnd++;
            }

            return new TILuaCallContext
            {
                FunctionName = callFunc,
                ArgumentIndex = argIndex,
                TableFieldName = tableField,
                IsInsideString = true,
                StringPrefix = line[strContentStart..caretCol],
                ReplaceStartCol = strContentStart,
                ReplaceEndCol = caretCol
            };
        }

        // 2. Identifier prefix at caret
        int idStart = caretCol;
        while (idStart > 0 && TILuaLexer.IsIdentPart(line[idStart - 1]))
            idStart--;
        string prefix = line[idStart..caretCol];

        bool afterColon = idStart > 0 && line[idStart - 1] == ':';
        string dotOwner = string.Empty;
        if (!afterColon && idStart > 0 && line[idStart - 1] == '.')
        {
            int ownerEnd = idStart - 1;
            int ownerStart = ownerEnd;
            while (ownerStart > 0 && TILuaLexer.IsIdentPart(line[ownerStart - 1]))
                ownerStart--;
            dotOwner = line[ownerStart..ownerEnd];
        }

        return new TILuaCallContext
        {
            FunctionName = callFunc,
            ArgumentIndex = argIndex,
            TableFieldName = tableField,
            IsInsideString = false,
            IsAfterColon = afterColon,
            DotOwnerName = dotOwner,
            IdentifierPrefix = prefix,
            ReplaceStartCol = idStart,
            ReplaceEndCol = caretCol
        };
    }

    private static (string FuncName, int ArgIndex, string TableField) FindEnclosingCall(IReadOnlyList<string> lines, int caretLine, int caretCol)
    {
        int startLine = Math.Max(0, caretLine - 8);
        int parenDepth = 0;
        int braceDepth = 0;
        int argIndex = 0;
        string tableField = string.Empty;

        // Scan backwards from caret
        for (int ln = caretLine; ln >= startLine; ln--)
        {
            string s = lines[ln] ?? string.Empty;
            int endIdx = ln == caretLine ? Math.Min(caretCol, s.Length) - 1 : s.Length - 1;

            // Strip line comment on earlier lines
            if (ln < caretLine)
            {
                int commentAt = FindLineCommentStart(s);
                if (commentAt >= 0 && commentAt <= endIdx)
                    endIdx = commentAt - 1;
            }

            bool inQuote = false;
            char qChar = '\0';
            for (int i = endIdx; i >= 0; i--)
            {
                char c = s[i];
                if (inQuote)
                {
                    if (c == qChar && (i == 0 || s[i - 1] != '\\'))
                        inQuote = false;
                    continue;
                }

                if (c == '"' || c == '\'')
                {
                    // Only treat as quote boundary if it's not the unclosed quote containing the caret
                    inQuote = true;
                    qChar = c;
                    continue;
                }

                if (c == ')') { parenDepth++; continue; }
                if (c == '}') { braceDepth++; continue; }

                if (c == ',' && parenDepth == 0 && braceDepth == 0)
                {
                    argIndex++;
                    continue;
                }

                if (c == '=' && parenDepth == 0 && braceDepth == 0 && string.IsNullOrEmpty(tableField))
                {
                    int k = i - 1;
                    while (k >= 0 && (s[k] == ' ' || s[k] == '\t')) k--;
                    int ke = k + 1;
                    while (k >= 0 && TILuaLexer.IsIdentPart(s[k])) k--;
                    if (ke > k + 1)
                        tableField = s[(k + 1)..ke];
                    continue;
                }

                if (c == '{')
                {
                    if (braceDepth > 0) { braceDepth--; continue; }
                    string fn = ReadIdentifierBefore(s, i - 1);
                    return (fn, 0, tableField);
                }

                if (c == '(')
                {
                    if (parenDepth > 0) { parenDepth--; continue; }
                    string fn = ReadIdentifierBefore(s, i - 1);
                    return (fn, argIndex, string.Empty);
                }
            }
        }

        return (string.Empty, 0, string.Empty);
    }

    private static string ReadIdentifierBefore(string s, int index)
    {
        int i = index;
        while (i >= 0 && (s[i] == ' ' || s[i] == '\t')) i--;
        int end = i + 1;
        while (i >= 0 && TILuaLexer.IsIdentPart(s[i])) i--;
        return end > i + 1 ? s[(i + 1)..end] : string.Empty;
    }

    private static int FindLineCommentStart(string s)
    {
        bool inStr = false;
        char q = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!inStr)
            {
                if (c == '-' && i + 1 < s.Length && s[i + 1] == '-') return i;
                if (c == '"' || c == '\'') { inStr = true; q = c; }
            }
            else
            {
                if (c == '\\') { i++; continue; }
                if (c == q) inStr = false;
            }
        }
        return -1;
    }

    public static List<TILuaCompletionItem> GetCompletions(
        TILuaCallContext ctx,
        Map map,
        TILuaFunctionCatalog catalog,
        IReadOnlyList<string> ownFunctions)
    {
        var items = new List<TILuaCompletionItem>();
        catalog ??= TILuaFunctionCatalog.Empty;

        // 1. Inside quotes -> context-sensitive map entities!
        if (ctx.IsInsideString)
        {
            var argKind = ResolveQuotedCompletionKind(ctx, catalog);
            if (argKind != TILuaArgCompletionKind.None)
                AddMapEntityCompletions(items, argKind, ctx.StringPrefix, map, ownFunctions);
            return items;
        }

        // 2. After ':' -> unit methods
        if (ctx.IsAfterColon)
        {
            foreach (var entry in catalog.MethodsByShortName.Values)
            {
                if (MatchesPrefix(entry.ShortName, ctx.IdentifierPrefix))
                {
                    items.Add(new TILuaCompletionItem
                    {
                        InsertText = entry.ShortName,
                        DisplayText = entry.ShortName + "(" + entry.Arguments + ")",
                        Detail = entry.Description,
                        KindLabel = "method"
                    });
                }
            }
            return items;
        }

        // 3. After '.' -> math/string/table members, or unit/house fields
        if (!string.IsNullOrEmpty(ctx.DotOwnerName))
        {
            IEnumerable<string> stdMembers = ctx.DotOwnerName switch
            {
                "math" => TILuaAnalyzer.AllowedMathMembers.OrderBy(x => x),
                "string" => TILuaAnalyzer.AllowedStringMembers.OrderBy(x => x),
                "table" => TILuaAnalyzer.AllowedTableMembers.OrderBy(x => x),
                _ => null
            };

            if (stdMembers != null)
            {
                foreach (string m in stdMembers)
                {
                    if (MatchesPrefix(m, ctx.IdentifierPrefix))
                    {
                        items.Add(new TILuaCompletionItem
                        {
                            InsertText = m,
                            DisplayText = m,
                            Detail = $"{ctx.DotOwnerName}.{m}",
                            KindLabel = "lib"
                        });
                    }
                }
                return items;
            }

            // Suggest fields from LuaFunctions.ini (unit.* / house.*)
            foreach (var entry in catalog.Entries.Where(e => e.Kind == TILuaEntryKind.Field))
            {
                if (MatchesPrefix(entry.ShortName, ctx.IdentifierPrefix))
                {
                    items.Add(new TILuaCompletionItem
                    {
                        InsertText = entry.ShortName,
                        DisplayText = entry.ShortName,
                        Detail = $"{entry.Name} - {entry.Description}",
                        KindLabel = "field"
                    });
                }
            }
            return items;
        }

        // 4. General identifier completion: game functions, own functions, state, Lua builtins
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string pfx = ctx.IdentifierPrefix ?? string.Empty;

        if (MatchesPrefix("state", pfx) && seen.Add("state"))
        {
            items.Add(new TILuaCompletionItem
            {
                InsertText = "state",
                DisplayText = "state",
                Detail = "Table saved into savegames. Store changing values here.",
                KindLabel = "state"
            });
        }

        foreach (var entry in catalog.Entries)
        {
            if (entry.Kind != TILuaEntryKind.Function && entry.Kind != TILuaEntryKind.Callback)
                continue;
            if (!MatchesPrefix(entry.Name, pfx) || !seen.Add(entry.Name))
                continue;

            items.Add(new TILuaCompletionItem
            {
                InsertText = entry.Name,
                DisplayText = entry.Signature,
                Detail = entry.Description,
                KindLabel = entry.IsCallback ? "event" : "fn"
            });
        }

        if (ownFunctions != null)
        {
            foreach (string fn in ownFunctions)
            {
                if (!MatchesPrefix(fn, pfx) || !seen.Add(fn))
                    continue;
                items.Add(new TILuaCompletionItem
                {
                    InsertText = fn,
                    DisplayText = fn + "()",
                    Detail = "Function in this script",
                    KindLabel = "own"
                });
            }
        }

        foreach (string builtin in TILuaAnalyzer.AllowedLuaBuiltins.OrderBy(x => x))
        {
            if (!MatchesPrefix(builtin, pfx) || !seen.Add(builtin))
                continue;
            items.Add(new TILuaCompletionItem
            {
                InsertText = builtin,
                DisplayText = builtin,
                Detail = "Lua built-in",
                KindLabel = "lua"
            });
        }

        return items;
    }

    private static TILuaArgCompletionKind ResolveQuotedCompletionKind(TILuaCallContext ctx, TILuaFunctionCatalog catalog)
    {
        if (!string.IsNullOrEmpty(ctx.TableFieldName))
        {
            return ctx.TableFieldName.ToLowerInvariant() switch
            {
                "house" => TILuaArgCompletionKind.House,
                "type" => TILuaArgCompletionKind.Type,
                "tag" => TILuaArgCompletionKind.Tag,
                "near" => TILuaArgCompletionKind.Waypoint,
                _ => TILuaArgCompletionKind.None
            };
        }

        if (string.IsNullOrEmpty(ctx.FunctionName))
            return TILuaArgCompletionKind.None;

        if (catalog.GlobalsByName.TryGetValue(ctx.FunctionName, out var entry))
        {
            if (ctx.ArgumentIndex >= 0 && ctx.ArgumentIndex < entry.ParsedArguments.Count)
                return entry.ParsedArguments[ctx.ArgumentIndex].CompletionKind;
        }

        // Fallback for core functions if catalog is missing
        return (ctx.FunctionName, ctx.ArgumentIndex) switch
        {
            ("SendTeam", 0) => TILuaArgCompletionKind.Team,
            ("SendTeam", 1) => TILuaArgCompletionKind.Waypoint,
            ("FireTrigger" or "EnableTrigger" or "DisableTrigger", 0) => TILuaArgCompletionKind.Trigger,
            ("After" or "Every" or "WhenDead", 1) => TILuaArgCompletionKind.Function,
            ("Cancel", 0) => TILuaArgCompletionKind.Function,
            ("WhenNear", 0) => TILuaArgCompletionKind.Waypoint,
            ("WhenNear", 2) => TILuaArgCompletionKind.House,
            ("WhenNear", 3) => TILuaArgCompletionKind.Function,
            ("Create", 0) => TILuaArgCompletionKind.Type,
            ("Create", 1) => TILuaArgCompletionKind.House,
            ("Create", 2) => TILuaArgCompletionKind.Waypoint,
            ("Speak", 0) => TILuaArgCompletionKind.Speech,
            ("Sound", 0) => TILuaArgCompletionKind.Sound,
            ("Sound", 1) => TILuaArgCompletionKind.Waypoint,
            ("Music", 0) => TILuaArgCompletionKind.Theme,
            ("House", 0) => TILuaArgCompletionKind.House,
            ("GetLocal" or "SetLocal", 0) => TILuaArgCompletionKind.LocalVariable,
            ("GetGlobal" or "SetGlobal", 0) => TILuaArgCompletionKind.GlobalVariable,
            _ => TILuaArgCompletionKind.None
        };
    }

    private static void AddMapEntityCompletions(
        List<TILuaCompletionItem> items,
        TILuaArgCompletionKind kind,
        string prefix,
        Map map,
        IReadOnlyList<string> ownFunctions)
    {
        if (kind == TILuaArgCompletionKind.Function)
        {
            if (ownFunctions != null)
            {
                foreach (string fn in ownFunctions.Distinct(StringComparer.Ordinal))
                {
                    if (MatchesContainsOrPrefix(fn, prefix))
                    {
                        items.Add(new TILuaCompletionItem
                        {
                            InsertText = fn,
                            DisplayText = fn,
                            Detail = "Function in this script",
                            KindLabel = "fn"
                        });
                    }
                }
            }
            return;
        }

        if (map == null)
            return;

        switch (kind)
        {
            case TILuaArgCompletionKind.Team:
                foreach (var tt in map.TeamTypes)
                {
                    string name = string.IsNullOrWhiteSpace(tt.Name) ? tt.ININame : tt.Name;
                    if (MatchesContainsOrPrefix(name, prefix) || MatchesContainsOrPrefix(tt.ININame, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = name, DisplayText = name, Detail = tt.ININame, KindLabel = "team" });
                }
                break;

            case TILuaArgCompletionKind.Trigger:
                foreach (var tr in map.Triggers)
                {
                    string name = string.IsNullOrWhiteSpace(tr.Name) ? tr.ID : tr.Name;
                    if (MatchesContainsOrPrefix(name, prefix) || MatchesContainsOrPrefix(tr.ID, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = name, DisplayText = name, Detail = tr.ID, KindLabel = "trig" });
                }
                break;

            case TILuaArgCompletionKind.Tag:
                foreach (var tag in map.Tags)
                {
                    string name = string.IsNullOrWhiteSpace(tag.Name) ? tag.ID : tag.Name;
                    if (MatchesContainsOrPrefix(name, prefix) || MatchesContainsOrPrefix(tag.ID, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = name, DisplayText = name, Detail = tag.ID, KindLabel = "tag" });
                }
                break;

            case TILuaArgCompletionKind.Type:
                foreach (var t in map.GetAllTechnoTypes())
                {
                    string uiName = t.GetEditorDisplayName();
                    if (MatchesContainsOrPrefix(t.ININame, prefix) || MatchesContainsOrPrefix(uiName, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = t.ININame, DisplayText = $"{t.ININame} ({uiName})", Detail = uiName, KindLabel = "type" });
                }
                break;

            case TILuaArgCompletionKind.Speech:
                if (map.EditorConfig?.Speeches?.List != null)
                {
                    foreach (var s in map.EditorConfig.Speeches.List)
                    {
                        if (MatchesContainsOrPrefix(s.Name, prefix) || MatchesContainsOrPrefix(s.Text, prefix))
                            items.Add(new TILuaCompletionItem { InsertText = s.Name, DisplayText = s.Name, Detail = s.Text, KindLabel = "speech" });
                    }
                }
                break;

            case TILuaArgCompletionKind.Sound:
                if (map.Rules?.Sounds?.List != null)
                {
                    foreach (var s in map.Rules.Sounds.List)
                    {
                        if (MatchesContainsOrPrefix(s.Name, prefix))
                            items.Add(new TILuaCompletionItem { InsertText = s.Name, DisplayText = s.Name, Detail = "Sound", KindLabel = "sound" });
                    }
                }
                break;

            case TILuaArgCompletionKind.Theme:
                if (map.Rules?.Themes?.List != null)
                {
                    foreach (var th in map.Rules.Themes.List)
                    {
                        string id = string.IsNullOrWhiteSpace(th.ININame) ? th.Name : th.ININame;
                        if (MatchesContainsOrPrefix(id, prefix) || MatchesContainsOrPrefix(th.Name, prefix))
                            items.Add(new TILuaCompletionItem { InsertText = id, DisplayText = $"{id} ({th.Name})", Detail = th.Name, KindLabel = "theme" });
                    }
                }
                break;

            case TILuaArgCompletionKind.House:
                var houseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in map.GetHouses())
                {
                    if (houseNames.Add(h.ININame) && MatchesContainsOrPrefix(h.ININame, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = h.ININame, DisplayText = h.ININame, Detail = "Map house", KindLabel = "house" });
                }
                foreach (var ht in map.GetHouseTypes())
                {
                    if (houseNames.Add(ht.ININame) && MatchesContainsOrPrefix(ht.ININame, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = ht.ININame, DisplayText = ht.ININame, Detail = "HouseType", KindLabel = "house" });
                }
                if (MatchesContainsOrPrefix("AnyPlayer", prefix))
                    items.Add(new TILuaCompletionItem { InsertText = "AnyPlayer", DisplayText = "AnyPlayer", Detail = "Any human player", KindLabel = "house" });
                break;

            case TILuaArgCompletionKind.Waypoint:
                foreach (var wp in map.Waypoints.OrderBy(w => w.Identifier))
                {
                    string alpha = Helpers.WaypointNumberToAlphabeticalString(wp.Identifier);
                    string label = string.IsNullOrEmpty(alpha) ? wp.Identifier.ToString() : $"{alpha} ({wp.Identifier})";
                    if (MatchesContainsOrPrefix(alpha, prefix) || MatchesContainsOrPrefix(wp.Identifier.ToString(), prefix))
                        items.Add(new TILuaCompletionItem { InsertText = string.IsNullOrEmpty(alpha) ? wp.Identifier.ToString() : alpha, DisplayText = label, Detail = $"Cell ({wp.Position.X}, {wp.Position.Y})", KindLabel = "wp" });
                }
                break;

            case TILuaArgCompletionKind.LocalVariable:
                foreach (var lv in map.LocalVariables.OrderBy(v => v.Index))
                {
                    if (MatchesContainsOrPrefix(lv.Name, prefix))
                        items.Add(new TILuaCompletionItem { InsertText = lv.Name, DisplayText = lv.Name, Detail = $"Local #{lv.Index}", KindLabel = "local" });
                }
                break;

            case TILuaArgCompletionKind.GlobalVariable:
                if (map.Rules?.GlobalVariables != null)
                {
                    foreach (var gv in map.Rules.GlobalVariables.OrderBy(v => v.Index))
                    {
                        if (MatchesContainsOrPrefix(gv.Name, prefix))
                            items.Add(new TILuaCompletionItem { InsertText = gv.Name, DisplayText = gv.Name, Detail = $"Global #{gv.Index}", KindLabel = "global" });
                    }
                }
                break;
        }
    }

    private static bool MatchesPrefix(string candidate, string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return true;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesContainsOrPrefix(string candidate, string filter)
    {
        if (string.IsNullOrEmpty(filter))
            return true;
        if (string.IsNullOrEmpty(candidate))
            return false;
        return candidate.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
