using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using System.Security.Cryptography;
using System.Text;

namespace MapEditorMCP.TI;

/// <summary>
/// Implements TI-specific MCP operations for Lua scripts, mission overviews,
/// trigger organization (folders/notes), and the local Mapping Guide reader.
/// </summary>
internal sealed class TIMcpFacade
{
    public const string MappingGuideRelativePath = "../Mapping Guide";
    private const int DefaultOverviewPageSize = 40;
    private const int MaxOverviewPageSize = 100;

    private readonly Map map;
    private readonly ITILuaEditorBridge bridge;
    private readonly Func<TILuaFunctionCatalog> catalogProvider;
    private readonly Func<List<TILuaTemplate>> templateProvider;
    private readonly Func<TriggerSentenceFormatter> sentenceFormatterProvider;
    private readonly Func<string> mappingGuideDirectoryProvider;

    public TIMcpFacade(
        Map map,
        ITILuaEditorBridge bridge = null,
        Func<TILuaFunctionCatalog> catalogProvider = null,
        Func<List<TILuaTemplate>> templateProvider = null,
        Func<TriggerSentenceFormatter> sentenceFormatterProvider = null,
        Func<string> mappingGuideDirectoryProvider = null)
    {
        this.map = map ?? throw new ArgumentNullException(nameof(map));
        this.bridge = bridge;
        this.catalogProvider = catalogProvider ?? TILuaFunctionCatalog.LoadFromConfigDir;
        this.templateProvider = templateProvider ?? TILuaTemplateCatalog.LoadFromConfigDir;
        this.sentenceFormatterProvider = sentenceFormatterProvider ?? (() => new TriggerSentenceFormatter(TriggerSentenceConfig.LoadFromConfigDir()));
        this.mappingGuideDirectoryProvider = mappingGuideDirectoryProvider ?? DefaultGuideDirectory;
    }

    private static string DefaultGuideDirectory()
    {
        var editor = new DirectoryInfo(Environment.CurrentDirectory);
        if (editor.Parent?.Name == "Map Editors" && editor.Parent.Parent?.Name == "Modding Tools" &&
            editor.Parent.Parent.Parent is DirectoryInfo root)
            return Path.Combine(root.FullName, "Mapping");
        return Path.GetFullPath(Path.Combine(editor.FullName, MappingGuideRelativePath));
    }

    public string[] GetMapProblems() => TIMapProblems.List(map).Select(p => p.Text).ToArray();

    public TILuaScriptResult GetLuaScript()
    {
        bool hasScript = TILuaScriptStorage.HasScript(map);
        string text = TILuaScriptStorage.ReadFromMap(map);
        string hash = TILuaScriptStorage.ComputeContentHash(text);
        var analysis = TILuaAnalyzer.Analyze(text, map, catalogProvider());

        return new TILuaScriptResult
        {
            HasScript = hasScript,
            Text = text,
            ContentHash = hash,
            LineCount = CountLines(text),
            CheckerAvailable = analysis.CheckerAvailable,
            HasSyntaxError = analysis.HasSyntaxError,
            Problems = MapDiagnostics(analysis.Diagnostics),
            Functions = MapFunctions(analysis.Functions)
        };
    }

    public TILuaCheckScriptResult CheckLuaScript(string text)
    {
        string normalized = TILuaScriptStorage.NormalizeForEditor(text ?? string.Empty);
        var analysis = TILuaAnalyzer.Analyze(normalized, map, catalogProvider());
        bool lineLengthOk = TILuaScriptStorage.TryEncodeLines(normalized, out _, out _);

        return new TILuaCheckScriptResult
        {
            IsValid = !analysis.HasSyntaxError && lineLengthOk,
            CheckerAvailable = analysis.CheckerAvailable,
            HasSyntaxError = analysis.HasSyntaxError,
            Problems = MapDiagnostics(analysis.Diagnostics),
            Functions = MapFunctions(analysis.Functions)
        };
    }

    public TILuaScriptWriteResult SetLuaScript(string text, string expectedContentHash)
    {
        EnsureNoUnappliedUiEdits();
        ValidateExpectedScriptHash(expectedContentHash);

        string normalized = TILuaScriptStorage.NormalizeForEditor(text ?? string.Empty);
        var analysis = ValidateBeforeStoring(normalized);

        if (!TILuaScriptStorage.WriteToMap(map, normalized, out string writeError))
            throw new MapFacadeValidationException(writeError);

        normalized = TILuaScriptStorage.ReadFromMap(map);
        string newHash = TILuaScriptStorage.ComputeContentHash(normalized);
        int lineCount = CountLines(normalized);
        string summary = lineCount == 0
            ? "Lua script cleared by AI tool."
            : $"Lua script replaced by AI tool ({lineCount} lines).";

        bridge?.NotifyLuaScriptChanged(normalized, summary);

        return new TILuaScriptWriteResult
        {
            Applied = true,
            ContentHash = newHash,
            LineCount = lineCount,
            Summary = summary,
            Problems = MapDiagnostics(analysis.Diagnostics),
            Functions = MapFunctions(analysis.Functions)
        };
    }

    public TILuaScriptWriteResult EditLuaScript(List<TILuaScriptEdit> edits, string expectedContentHash)
    {
        EnsureNoUnappliedUiEdits();
        ValidateExpectedScriptHash(expectedContentHash);

        if (edits == null || edits.Count == 0)
            throw new MapFacadeValidationException("At least one edit (oldText / newText) is required.");

        string working = TILuaScriptStorage.ReadFromMap(map);

        for (int i = 0; i < edits.Count; i++)
        {
            var edit = edits[i];
            if (edit == null)
                throw new MapFacadeValidationException($"Edit #{i + 1} is null.");

            string oldText = TILuaScriptStorage.NormalizeForEditor(edit.OldText ?? string.Empty);
            string newText = TILuaScriptStorage.NormalizeForEditor(edit.NewText ?? string.Empty);

            if (string.IsNullOrEmpty(oldText))
                throw new MapFacadeValidationException($"Edit #{i + 1}: oldText must not be empty.");

            int firstIdx = working.IndexOf(oldText, StringComparison.Ordinal);
            if (firstIdx < 0)
                throw new MapFacadeValidationException($"Edit #{i + 1}: oldText was not found in the script.");

            int secondIdx = working.IndexOf(oldText, firstIdx + 1, StringComparison.Ordinal);
            if (secondIdx >= 0)
                throw new MapFacadeValidationException($"Edit #{i + 1}: oldText occurs more than once in the script. Include more surrounding context so it matches once.");

            working = working[..firstIdx] + newText + working[(firstIdx + oldText.Length)..];
        }

        var analysis = ValidateBeforeStoring(working);

        if (!TILuaScriptStorage.WriteToMap(map, working, out string writeError))
            throw new MapFacadeValidationException(writeError);

        working = TILuaScriptStorage.ReadFromMap(map);
        string newHash = TILuaScriptStorage.ComputeContentHash(working);
        int lineCount = CountLines(working);
        string summary = $"Lua script updated by AI tool ({edits.Count} edit{(edits.Count == 1 ? "" : "s")}).";

        bridge?.NotifyLuaScriptChanged(working, summary);

        return new TILuaScriptWriteResult
        {
            Applied = true,
            ContentHash = newHash,
            LineCount = lineCount,
            Summary = summary,
            Problems = MapDiagnostics(analysis.Diagnostics),
            Functions = MapFunctions(analysis.Functions)
        };
    }

    public TILuaFunctionsResult GetLuaFunctions(string filter = null)
    {
        var catalog = catalogProvider();
        string q = filter?.Trim() ?? string.Empty;

        var list = catalog.Entries
            .Where(e => string.IsNullOrEmpty(q) ||
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Group.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Example.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(e => new TILuaFunctionInfoDto
            {
                Name = e.Name,
                Group = e.Group,
                Signature = e.Signature,
                Arguments = e.Arguments,
                Description = e.Description,
                Example = e.Example,
                IsCallback = e.IsCallback,
                IsField = e.IsField
            })
            .ToList();

        return new TILuaFunctionsResult
        {
            CatalogLoaded = !catalog.IsEmpty,
            Functions = list
        };
    }

    public TILuaExamplesResult GetLuaExamples(string name = null)
    {
        var templates = templateProvider();
        var summaries = templates.Select(t => new TILuaExampleSummaryDto
        {
            FileName = t.FileName,
            Title = t.Title,
            WhatItShows = t.WhatItShows,
            ChangeNotes = t.ChangeNotes,
            DefinedFunctions = t.DefinedFunctions.ToList()
        }).ToList();

        if (string.IsNullOrWhiteSpace(name))
        {
            return new TILuaExamplesResult { Examples = summaries };
        }

        string trimmed = name.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) || trimmed.Contains('/') || trimmed.Contains('\\'))
            throw new MapFacadeValidationException("Invalid example name.");

        var match = templates.FirstOrDefault(t =>
            string.Equals(t.FileName, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(t.FileName), trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Title, trimmed, StringComparison.OrdinalIgnoreCase));

        if (match == null)
            throw new MapFacadeValidationException($"Lua example '{name}' was not found.");

        return new TILuaExamplesResult
        {
            Examples = summaries,
            Selected = new TILuaExampleDetailDto
            {
                FileName = match.FileName,
                Title = match.Title,
                WhatItShows = match.WhatItShows,
                ChangeNotes = match.ChangeNotes,
                Text = match.RawText,
                InsertableCode = match.InsertableCode,
                DefinedFunctions = match.DefinedFunctions.ToList()
            }
        };
    }

    public TIMissionOverviewResult GetMissionOverview(string filter = null, string folder = null, int page = 1, int pageSize = DefaultOverviewPageSize)
    {
        if (page < 1)
            throw new MapFacadeValidationException("page must be 1 or greater.");
        if (pageSize < 1 || pageSize > MaxOverviewPageSize)
            throw new MapFacadeValidationException($"pageSize must be between 1 and {MaxOverviewPageSize}.");

        var formatter = sentenceFormatterProvider();
        var attIndex = TriggerAttachmentSummary.BuildMapIndex(map);
        var tagByTrigger = new Dictionary<Trigger, Tag>();
        foreach (var tag in map.Tags)
        {
            if (tag.Trigger != null)
                tagByTrigger.TryAdd(tag.Trigger, tag);
        }

        string folderFilter = folder?.Trim();
        string textFilter = filter?.Trim();

        var matched = new List<TIMissionTriggerOverviewDto>();
        foreach (var trigger in map.Triggers)
        {
            string trigFolder = map.TIMetadata.GetFolder(trigger);
            if (!string.IsNullOrEmpty(folderFilter))
            {
                bool wantUngrouped = string.Equals(folderFilter, "(Ungrouped)", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(folderFilter, "Ungrouped", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(folderFilter, "(None)", StringComparison.OrdinalIgnoreCase);
                if (wantUngrouped)
                {
                    if (!string.IsNullOrEmpty(trigFolder))
                        continue;
                }
                else if (!string.Equals(trigFolder, folderFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            attIndex.TryGetValue(trigger, out var att);
            if (!string.IsNullOrEmpty(textFilter))
            {
                string blob = TITriggerSearch.BuildSearchText(map, trigger, formatter, att);
                if (!TITriggerSearch.Matches(blob, textFilter))
                    continue;
            }

            tagByTrigger.TryGetValue(trigger, out var tag);
            string repeatType = tag == null
                ? "No tag"
                : tag.Repeating switch
                {
                    0 => "Once",
                    1 => "Once (all attached)",
                    2 => "Repeating",
                    _ => $"Type {tag.Repeating}"
                };

            var diffs = new List<string>(3);
            if (trigger.Easy) diffs.Add("Easy");
            if (trigger.Normal) diffs.Add("Medium");
            if (trigger.Hard) diffs.Add("Hard");
            string diffText = diffs.Count == 3 ? "All" : (diffs.Count == 0 ? "None" : string.Join("/", diffs));

            matched.Add(new TIMissionTriggerOverviewDto
            {
                Id = trigger.ID,
                Name = trigger.Name,
                Folder = trigFolder,
                Note = map.TIMetadata.GetNote(trigger),
                Enabled = !trigger.Disabled,
                RepeatType = repeatType,
                Difficulties = diffText,
                Attachments = att.Format(),
                Sentence = formatter.FormatTrigger(map, trigger, att)
            });
        }

        int totalPages = Math.Max(1, (matched.Count + pageSize - 1) / pageSize);
        var paged = matched.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        string scriptText = TILuaScriptStorage.ReadFromMap(map);
        var luaAnalysis = TILuaAnalyzer.Analyze(scriptText, map, catalogProvider());

        return new TIMissionOverviewResult
        {
            TotalTriggers = map.Triggers.Count,
            MatchedTriggers = matched.Count,
            Page = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            Folders = map.TIMetadata.Folders.ToList(),
            Triggers = paged,
            LuaFunctions = MapFunctions(luaAnalysis.Functions)
        };
    }

    public TITriggerOrganizationResult GetTriggerOrganization()
    {
        var triggers = map.Triggers.Select(t => new TITriggerOrgEntryDto
        {
            TriggerId = t.ID,
            TriggerName = t.Name,
            Folder = map.TIMetadata.GetFolder(t),
            Note = map.TIMetadata.GetNote(t)
        }).ToList();

        return new TITriggerOrganizationResult
        {
            ContentHash = ComputeTriggerOrgHash(),
            Folders = map.TIMetadata.Folders.ToList(),
            Triggers = triggers
        };
    }

    public TITriggerOrganizationResult SetTriggerOrganization(TITriggerOrganizationUpdateRequest request)
    {
        if (request == null)
            throw new MapFacadeValidationException("A trigger organization update request is required.");

        string currentHash = ComputeTriggerOrgHash();
        if (!string.IsNullOrWhiteSpace(request.ExpectedContentHash) &&
            !string.Equals(request.ExpectedContentHash.Trim(), currentHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new MapFacadeValidationException(
                $"Trigger organization changed (expected hash '{request.ExpectedContentHash}', current hash '{currentHash}'). Call get_trigger_organization again.");
        }

        // Validate all referenced triggers before mutating anything
        var triggerById = map.Triggers.ToDictionary(t => t.ID, StringComparer.OrdinalIgnoreCase);
        if (request.Assignments != null)
        {
            for (int i = 0; i < request.Assignments.Count; i++)
            {
                var a = request.Assignments[i];
                if (a == null || string.IsNullOrWhiteSpace(a.TriggerId))
                    throw new MapFacadeValidationException($"Assignment #{i + 1}: triggerId is required.");
                if (!triggerById.ContainsKey(a.TriggerId.Trim()))
                    throw new MapFacadeValidationException($"Assignment #{i + 1}: trigger '{a.TriggerId}' does not exist.");
            }
        }

        if (request.AddFolders != null)
        {
            foreach (string f in request.AddFolders)
            {
                if (!string.IsNullOrWhiteSpace(f))
                    map.TIMetadata.AddFolder(f);
            }
        }

        if (request.RenameFolders != null)
        {
            foreach (var r in request.RenameFolders)
            {
                if (r == null || string.IsNullOrWhiteSpace(r.OldName) || string.IsNullOrWhiteSpace(r.NewName))
                    throw new MapFacadeValidationException("Each folder rename requires both oldName and newName.");
                if (!map.TIMetadata.RenameFolder(r.OldName, r.NewName))
                    throw new MapFacadeValidationException($"Could not rename folder '{r.OldName}' to '{r.NewName}'.");
            }
        }

        if (request.RemoveFolders != null)
        {
            foreach (string f in request.RemoveFolders)
            {
                if (!string.IsNullOrWhiteSpace(f))
                    map.TIMetadata.RemoveFolder(f);
            }
        }

        if (request.Assignments != null)
        {
            foreach (var a in request.Assignments)
            {
                var trig = triggerById[a.TriggerId.Trim()];
                if (a.Folder != null)
                    map.TIMetadata.SetFolder(trig, a.Folder);
                if (a.Note != null)
                    map.TIMetadata.SetNote(trig, a.Note);
            }
        }

        bridge?.NotifyTriggerOrganizationChanged();
        return GetTriggerOrganization();
    }

    public TIMappingGuideResult GetMappingGuide(string file = null, string heading = null)
    {
        string guideDir = Path.GetFullPath(mappingGuideDirectoryProvider());
        if (!Directory.Exists(guideDir))
        {
            if (string.IsNullOrWhiteSpace(file))
                return new TIMappingGuideResult { GuideDirectoryFound = false };

            throw new MapFacadeValidationException("The Mapping Guide folder was not found beside the Editor folder.");
        }

        var mdFiles = Directory.EnumerateFiles(guideDir, "*.md", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (string.IsNullOrWhiteSpace(file))
        {
            var summaries = new List<TIMappingGuideFileDto>();
            foreach (string path in mdFiles)
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                var headings = ExtractMarkdownHeadings(text);
                summaries.Add(new TIMappingGuideFileDto
                {
                    FileName = Path.GetFileName(path),
                    Title = headings.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(path),
                    Headings = headings
                });
            }

            return new TIMappingGuideResult
            {
                GuideDirectoryFound = true,
                Files = summaries
            };
        }

        string safeFile = ValidateSafeGuideFileName(file);
        string resolved = Path.GetFullPath(Path.Combine(guideDir, safeFile));
        string resolvedDir = Path.GetDirectoryName(resolved);

        if (!string.Equals(resolvedDir, guideDir, StringComparison.OrdinalIgnoreCase))
            throw new MapFacadeValidationException("Access outside the Mapping Guide folder is not allowed.");

        if (!File.Exists(resolved))
            throw new MapFacadeValidationException($"Mapping guide file '{safeFile}' does not exist.");

        var fileInfo = new FileInfo(resolved);
        if (fileInfo.LinkTarget != null)
            throw new MapFacadeValidationException("Symbolic links cannot be read through get_mapping_guide.");

        string content = File.ReadAllText(resolved, Encoding.UTF8);
        if (!string.IsNullOrWhiteSpace(heading))
        {
            string section = ExtractMarkdownSection(content, heading.Trim());
            if (section == null)
                throw new MapFacadeValidationException($"Heading '{heading}' was not found in '{safeFile}'.");
            content = section;
        }

        return new TIMappingGuideResult
        {
            GuideDirectoryFound = true,
            FileName = safeFile,
            Heading = heading?.Trim(),
            Content = content
        };
    }

    private static string ValidateSafeGuideFileName(string file)
    {
        string trimmed = file.Trim();
        if (trimmed.Length == 0 ||
            trimmed.Contains('\0') ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains(':') ||
            Path.IsPathRooted(trimmed) ||
            !string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal))
        {
            throw new MapFacadeValidationException("Only plain .md file names inside the Mapping Guide folder are allowed (no paths or '..').");
        }

        if (!trimmed.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            throw new MapFacadeValidationException("Only .md files inside the Mapping Guide folder can be read.");

        return trimmed;
    }

    private static List<string> ExtractMarkdownHeadings(string markdown)
    {
        var headings = new List<string>();
        foreach (string rawLine in TILuaScriptStorage.NormalizeForEditor(markdown).Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('#'))
                continue;
            int hashes = 0;
            while (hashes < line.Length && line[hashes] == '#') hashes++;
            if (hashes >= 1 && hashes <= 6 && hashes < line.Length && line[hashes] == ' ')
                headings.Add(line[(hashes + 1)..].Trim());
        }
        return headings;
    }

    private static string ExtractMarkdownSection(string markdown, string targetHeading)
    {
        string[] lines = TILuaScriptStorage.NormalizeForEditor(markdown).Split('\n');

        int FindHeadingLine(bool exact)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (TryParseHeading(lines[i], out _, out string text))
                {
                    if (exact
                        ? string.Equals(text, targetHeading, StringComparison.OrdinalIgnoreCase)
                        : text.Contains(targetHeading, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        int startIdx = FindHeadingLine(exact: true);
        if (startIdx < 0)
            startIdx = FindHeadingLine(exact: false);
        if (startIdx < 0)
            return null;

        TryParseHeading(lines[startIdx], out int startLevel, out _);
        int endIdx = lines.Length;
        for (int i = startIdx + 1; i < lines.Length; i++)
        {
            if (TryParseHeading(lines[i], out int lvl, out _) && lvl <= startLevel)
            {
                endIdx = i;
                break;
            }
        }

        return string.Join("\n", lines[startIdx..endIdx]).TrimEnd();
    }

    private static bool TryParseHeading(string rawLine, out int level, out string headingText)
    {
        level = 0;
        headingText = string.Empty;
        string trimmed = rawLine.Trim();
        if (!trimmed.StartsWith('#'))
            return false;

        int hashes = 0;
        while (hashes < trimmed.Length && trimmed[hashes] == '#') hashes++;
        if (hashes < 1 || hashes > 6 || hashes >= trimmed.Length || trimmed[hashes] != ' ')
            return false;

        level = hashes;
        headingText = trimmed[(hashes + 1)..].Trim();
        return true;
    }

    private void EnsureNoUnappliedUiEdits()
    {
        if (bridge != null && bridge.HasUnappliedLuaChanges)
        {
            throw new MapFacadeValidationException(
                "The Lua Script window is open with unapplied changes. Ask the user to apply or discard their changes in the editor before modifying the script via MCP.");
        }
    }

    private void ValidateExpectedScriptHash(string expectedContentHash)
    {
        if (string.IsNullOrWhiteSpace(expectedContentHash))
            throw new MapFacadeValidationException("expectedContentHash is required. Call get_lua_script first to obtain the current contentHash.");

        string currentHash = TILuaScriptStorage.ComputeContentHash(TILuaScriptStorage.ReadFromMap(map));
        if (!string.Equals(expectedContentHash.Trim(), currentHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new MapFacadeValidationException(
                $"The map's Lua script changed (expected hash '{expectedContentHash}', current hash '{currentHash}'). Call get_lua_script again before editing.");
        }
    }

    private TILuaAnalysisResult ValidateBeforeStoring(string normalizedScript)
    {
        if (!TILuaScriptStorage.TryEncodeLines(normalizedScript, out _, out string encodeError))
            throw new MapFacadeValidationException(encodeError);

        var analysis = TILuaAnalyzer.Analyze(normalizedScript, map, catalogProvider());
        if (analysis.HasSyntaxError)
        {
            var err = analysis.Diagnostics.FirstOrDefault(d => d.Severity == TILuaDiagnosticSeverity.Error);
            string detail = err != null ? $"Line {err.Line}: {err.Message}" : "Syntax error in Lua script.";
            throw new MapFacadeValidationException($"Script was not stored because of a syntax error. {detail}");
        }

        return analysis;
    }

    private string ComputeTriggerOrgHash()
    {
        var sb = new StringBuilder();
        sb.Append("F:");
        foreach (string f in map.TIMetadata.Folders)
        {
            sb.Append(f).Append('\n');
        }
        sb.Append("T:");
        foreach (var t in map.Triggers.OrderBy(x => x.ID, StringComparer.Ordinal))
        {
            string f = map.TIMetadata.GetFolder(t) ?? string.Empty;
            string n = map.TIMetadata.GetNote(t) ?? string.Empty;
            if (f.Length > 0 || n.Length > 0)
                sb.Append(t.ID).Append('|').Append(f).Append('|').Append(n).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        string trimmed = text.TrimEnd('\n');
        if (trimmed.Length == 0)
            return 0;
        int count = 1;
        for (int i = 0; i < trimmed.Length; i++)
            if (trimmed[i] == '\n') count++;
        return count;
    }

    private static List<TILuaDiagnosticDto> MapDiagnostics(IEnumerable<TILuaDiagnostic> diagnostics)
    {
        return diagnostics.Select(d => new TILuaDiagnosticDto
        {
            Severity = d.Severity.ToString().ToLowerInvariant(),
            Line = d.Line,
            Code = d.Code,
            Message = d.Message
        }).ToList();
    }

    private static List<TILuaFunctionCallDto> MapFunctions(IEnumerable<TILuaFunctionSummary> functions)
    {
        return functions.Select(f => new TILuaFunctionCallDto
        {
            Name = f.Name,
            Line = f.Line,
            ParameterCount = f.ParameterCount,
            CalledBy = f.CalledBy.ToList()
        }).ToList();
    }
}
