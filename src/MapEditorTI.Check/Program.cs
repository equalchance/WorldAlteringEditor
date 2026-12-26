using MapEditorLibrary;
using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Extensions;
using MapEditorLibrary.Initialization;
using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Rampastring.Tools;
using System.Diagnostics;
using System.Text;

namespace MapEditorTI.Check;

internal static class Program
{
    private static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        string mode = args[0];
        var opts = ParseArgs(args.Skip(1).ToArray());

        try
        {
            return mode switch
            {
                "save-maps" => RunSaveMaps(opts),
                "check-sentences" => RunCheckSentences(opts),
                "add-ti-metadata" => RunAddTiMetadata(opts),
                "lua-roundtrip" => RunLuaRoundtrip(opts),
                "stress" => RunStress(opts),
                _ => InvalidMode(mode)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FATAL: " + ex);
            return 2;
        }
    }

    private static int InvalidMode(string mode)
    {
        Console.Error.WriteLine($"Unknown mode: {mode}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("MapEditorTI.Check - Headless map and trigger checker");
        Console.WriteLine("  save-maps       --editor-dir <dir> --game-dir <dir> --maps-dir <dir> --out-dir <dir> [--limit <n>]");
        Console.WriteLine("  check-sentences --editor-dir <dir> --game-dir <dir> [--maps-dir <dir>]");
        Console.WriteLine("  add-ti-metadata --editor-dir <dir> --game-dir <dir> --in-map <path> --out-map <path>");
        Console.WriteLine("  lua-roundtrip   --editor-dir <dir> --game-dir <dir> --in-map <path> --script <path> --out-map <path>");
        Console.WriteLine("  stress          --editor-dir <dir> --game-dir <dir>");
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                dict[args[i]] = args[i + 1];
                i++;
            }
        }
        return dict;
    }

    private static string Require(Dictionary<string, string> opts, string key)
    {
        if (!opts.TryGetValue(key, out string val) || string.IsNullOrWhiteSpace(val))
            throw new ArgumentException($"Missing required option: {key}");
        return Path.GetFullPath(val);
    }

    private static (CCFileManager FileManager, GameConfigINIFiles GameConfig) InitEnvironment(string editorDir, string gameDir)
    {
        Environment.CurrentDirectory = editorDir;
        Logger.WriteToConsole = false;
        Logger.WriteLogFile = false;
        Constants.Init();

        var fm = new CCFileManager { GameDirectory = gameDir };
        fm.ReadConfig();
        var gameConfig = new GameConfigINIFiles(gameDir, fm);
        return (fm, gameConfig);
    }

    private static int RunSaveMaps(Dictionary<string, string> opts)
    {
        string editorDir = Require(opts, "--editor-dir");
        string gameDir = Require(opts, "--game-dir");
        string mapsDir = Require(opts, "--maps-dir");
        string outDir = Require(opts, "--out-dir");
        int limit = opts.TryGetValue("--limit", out var limStr) && int.TryParse(limStr, out int l) ? l : int.MaxValue;

        var sw = Stopwatch.StartNew();
        var (fm, gameConfig) = InitEnvironment(editorDir, gameDir);

        var mapFiles = Directory.EnumerateFiles(mapsDir, "*.*", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".map", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".mpr", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();

        int ok = 0;
        int failed = 0;

        foreach (string mapPath in mapFiles)
        {
            string rel = Path.GetRelativePath(mapsDir, mapPath);
            string destPath = Path.Combine(outDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            try
            {
                var map = new Map(fm);
                var ini = new IniFileEx(mapPath, fm);
                map.LoadExisting(gameConfig, ini);
                if (File.Exists(destPath))
                    throw new IOException("Expected a fresh output path: " + destPath);
                map.AutoSave(destPath);
                if (!File.Exists(destPath) || new FileInfo(destPath).Length == 0)
                    throw new IOException("No map written to " + destPath);
                ok++;
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"FAIL {rel}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        sw.Stop();
        Console.WriteLine($"SAVED {ok}/{mapFiles.Count} maps ({failed} failed) in {sw.Elapsed.TotalSeconds:F1}s");
        return failed == 0 && ok > 0 ? 0 : 1;
    }

    private static int RunCheckSentences(Dictionary<string, string> opts)
    {
        string editorDir = Require(opts, "--editor-dir");
        string gameDir = Require(opts, "--game-dir");
        opts.TryGetValue("--maps-dir", out string mapsDir);

        var (fm, gameConfig) = InitEnvironment(editorDir, gameDir);

        var dummyMap = new Map(fm);
        var baseIni = new IniFileEx();
        baseIni.SetStringValue("Map", "Size", "0,0,50,50");
        baseIni.SetStringValue("Map", "LocalSize", "2,2,46,46");
        baseIni.SetStringValue("Map", "Theater", "TEMPERATE");
        dummyMap.LoadExisting(gameConfig, baseIni);

        var sentenceConfig = TriggerSentenceConfig.LoadFromConfigDir();
        var formatter = new TriggerSentenceFormatter(sentenceConfig);

        int evTemplated = 0, evFallback = 0, evFailed = 0;
        var sampleTrigger = new Trigger("01000000")
        {
            Name = "Sample",
            HouseType = dummyMap.GetHouseTypes().FirstOrDefault()
        };
        dummyMap.AddTrigger(sampleTrigger);

        foreach (var evType in dummyMap.EditorConfig.TriggerEventTypes.Values.OrderBy(e => e.ID))
        {
            if (evType.ID == TIConditionGroups.OrEventId || evType.ID == TIConditionGroups.NotEventId)
            {
                evTemplated++;
                continue;
            }

            var cond = new TriggerCondition(evType);
            string text = formatter.FormatSingleEvent(dummyMap, sampleTrigger, cond, false, false);
            if (string.IsNullOrWhiteSpace(text))
            {
                evFailed++;
                Console.Error.WriteLine($"EMPTY EVENT SENTENCE: {evType.ID} {evType.Name}");
            }
            else if (sentenceConfig.EventTemplates.ContainsKey(evType.ID))
            {
                evTemplated++;
            }
            else
            {
                evFallback++;
            }
        }

        int actTemplated = 0, actFallback = 0, actFailed = 0;
        foreach (var actType in dummyMap.EditorConfig.TriggerActionTypes.Values.OrderBy(a => a.ID))
        {
            var act = new TriggerAction { ActionIndex = actType.ID };
            string text = formatter.FormatSingleAction(dummyMap, sampleTrigger, act);
            if (string.IsNullOrWhiteSpace(text))
            {
                actFailed++;
                Console.Error.WriteLine($"EMPTY ACTION SENTENCE: {actType.ID} {actType.Name}");
            }
            else if (sentenceConfig.ActionTemplates.ContainsKey(actType.ID))
            {
                actTemplated++;
            }
            else
            {
                actFallback++;
            }
        }

        Console.WriteLine($"EVENTS: {evTemplated} templated, {evFallback} fallback, {evFailed} empty (total {dummyMap.EditorConfig.TriggerEventTypes.Count})");
        Console.WriteLine($"ACTIONS: {actTemplated} templated, {actFallback} fallback, {actFailed} empty (total {dummyMap.EditorConfig.TriggerActionTypes.Count})");

        int mapTriggersChecked = 0;
        int mapTriggerErrors = 0;
        if (!string.IsNullOrWhiteSpace(mapsDir) && Directory.Exists(mapsDir))
        {
            var mapFiles = Directory.EnumerateFiles(mapsDir, "*.*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".map", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".mpr", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (string mapPath in mapFiles)
            {
                try
                {
                    var map = new Map(fm);
                    map.LoadExisting(gameConfig, new IniFileEx(mapPath, fm));
                    var attIndex = TriggerAttachmentSummary.BuildMapIndex(map);
                    foreach (var trig in map.Triggers)
                    {
                        attIndex.TryGetValue(trig, out var att);
                        string s = formatter.FormatTrigger(map, trig, att);
                        if (string.IsNullOrWhiteSpace(s))
                        {
                            mapTriggerErrors++;
                            Console.Error.WriteLine($"EMPTY SENTENCE in {Path.GetFileName(mapPath)} trigger {trig.ID}");
                        }
                        string blob = TITriggerSearch.BuildSearchText(map, trig, formatter, att);
                        if (string.IsNullOrWhiteSpace(blob))
                        {
                            mapTriggerErrors++;
                            Console.Error.WriteLine($"EMPTY SEARCH BLOB in {Path.GetFileName(mapPath)} trigger {trig.ID}");
                        }
                        mapTriggersChecked++;
                    }
                }
                catch (Exception ex)
                {
                    mapTriggerErrors++;
                    Console.Error.WriteLine($"MAP ERROR {Path.GetRelativePath(mapsDir, mapPath)}: {ex.Message}");
                }
            }
            Console.WriteLine($"MAP TRIGGERS CHECKED: {mapTriggersChecked} across {mapFiles.Count} maps ({mapTriggerErrors} errors)");
        }

        return (evFailed == 0 && actFailed == 0 && mapTriggerErrors == 0) ? 0 : 1;
    }

    private static int RunAddTiMetadata(Dictionary<string, string> opts)
    {
        string editorDir = Require(opts, "--editor-dir");
        string gameDir = Require(opts, "--game-dir");
        string inMap = Require(opts, "--in-map");
        string outMap = Require(opts, "--out-map");

        var (fm, gameConfig) = InitEnvironment(editorDir, gameDir);
        var map = new Map(fm);
        map.LoadExisting(gameConfig, new IniFileEx(inMap, fm));

        map.TIMetadata.AddFolder("Attack Waves");
        map.TIMetadata.AddFolder("Bridge & Objectives");
        if (map.Triggers.Count > 0)
        {
            map.TIMetadata.SetFolder(map.Triggers[0], "Attack Waves");
            map.TIMetadata.SetNote(map.Triggers[0], "Opening trigger note for round-trip verification");
        }
        if (map.Triggers.Count > 1)
        {
            map.TIMetadata.SetFolder(map.Triggers[1], "Bridge & Objectives");
            map.TIMetadata.SetNote(map.Triggers[1], "Second trigger note");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outMap)!);
        map.AutoSave(outMap);
        Console.WriteLine($"WROTE TI METADATA to {outMap} ({map.TIMetadata.Folders.Count} folders)");
        return 0;
    }

    private static int RunLuaRoundtrip(Dictionary<string, string> opts)
    {
        string editorDir = Require(opts, "--editor-dir");
        string gameDir = Require(opts, "--game-dir");
        string inMap = Require(opts, "--in-map");
        string scriptPath = Require(opts, "--script");
        string outMap = Require(opts, "--out-map");

        var (fm, gameConfig) = InitEnvironment(editorDir, gameDir);

        // 1. Verify an untouched map without [LuaScript] stays without [LuaScript]
        var untouchedMap = new Map(fm);
        untouchedMap.LoadExisting(gameConfig, new IniFileEx(inMap, fm));
        bool originallyHadScript = TILuaScriptStorage.HasScript(untouchedMap);

        string untouchedOut = Path.Combine(Path.GetDirectoryName(outMap)!, "untouched_" + Path.GetFileName(outMap));
        Directory.CreateDirectory(Path.GetDirectoryName(outMap)!);
        untouchedMap.AutoSave(untouchedOut);
        var untouchedReload = new Map(fm);
        untouchedReload.LoadExisting(gameConfig, new IniFileEx(untouchedOut, fm));
        if (TILuaScriptStorage.HasScript(untouchedReload) != originallyHadScript)
            throw new InvalidOperationException("Untouched map LuaScript presence changed after save/reload!");

        // 2. Write script (including semicolon, tilde, and UTF-8 test comment if not present), save, reload, compare
        string expectedScript = TILuaScriptStorage.NormalizeForEditor(File.ReadAllText(scriptPath, Encoding.UTF8)).TrimEnd('\n');
        var map = new Map(fm);
        map.LoadExisting(gameConfig, new IniFileEx(inMap, fm));
        if (!TILuaScriptStorage.WriteToMap(map, expectedScript, out string writeErr))
            throw new InvalidOperationException("WriteToMap failed: " + writeErr);

        map.AutoSave(outMap);

        var reloaded = new Map(fm);
        reloaded.LoadExisting(gameConfig, new IniFileEx(outMap, fm));
        string actualScript = TILuaScriptStorage.ReadFromMap(reloaded);

        string expectedTrimmed = string.Join("\n", expectedScript.Split('\n').Select(l => l.TrimEnd()));
        if (!string.Equals(expectedTrimmed, actualScript, StringComparison.Ordinal))
            throw new InvalidOperationException($"Lua script mismatch after save/reload!\nExpected len={expectedTrimmed.Length}, Actual len={actualScript.Length}");

        var catalog = TILuaFunctionCatalog.LoadFromConfigDir();
        var analysis = TILuaAnalyzer.Analyze(actualScript, reloaded, catalog);
        Console.WriteLine($"LUA ROUNDTRIP OK: {actualScript.Split('\n').Length} lines exact match, checker={analysis.CheckerAvailable}, syntaxErr={analysis.HasSyntaxError}, diagnostics={analysis.Diagnostics.Count}");
        return 0;
    }

    private static int RunStress(Dictionary<string, string> opts)
    {
        string editorDir = Require(opts, "--editor-dir");
        string gameDir = Require(opts, "--game-dir");

        var (fm, gameConfig) = InitEnvironment(editorDir, gameDir);
        var map = new Map(fm);
        var baseIni = new IniFileEx();
        baseIni.SetStringValue("Map", "Size", "0,0,50,50");
        baseIni.SetStringValue("Map", "LocalSize", "2,2,46,46");
        baseIni.SetStringValue("Map", "Theater", "TEMPERATE");
        map.LoadExisting(gameConfig, baseIni);

        var formatter = new TriggerSentenceFormatter(TriggerSentenceConfig.LoadFromConfigDir());
        var house = map.GetHouseTypes().FirstOrDefault();

        // 400 triggers including empty names, no events, unknown IDs, missing teams, odd 705/706, very long lists
        for (int i = 0; i < 400; i++)
        {
            var t = new Trigger($"0100{i:D4}")
            {
                Name = i % 10 == 0 ? "" : $"Stress Trigger {i}",
                HouseType = i % 13 == 0 ? null : house,
                Disabled = i % 2 == 0,
                Easy = i % 7 != 0,
                Normal = i % 5 != 0,
                Hard = i % 3 != 0
            };

            if (i % 4 == 1)
            {
                // Odd OR/NOT combinations
                t.Conditions.Add(TIConditionGroups.CreateOrCondition());
                t.Conditions.Add(TIConditionGroups.CreateNotCondition());
                t.Conditions.Add(TIConditionGroups.CreateNotCondition());
                t.Conditions.Add(new TriggerCondition { ConditionIndex = 13 });
                t.Conditions.Add(TIConditionGroups.CreateOrCondition());
                t.Conditions.Add(TIConditionGroups.CreateOrCondition());
                t.Conditions.Add(TIConditionGroups.CreateNotCondition());
            }
            else if (i % 4 == 2)
            {
                // Unknown event/action numbers & missing teams
                t.Conditions.Add(new TriggerCondition { ConditionIndex = 9999 });
                var act = new TriggerAction { ActionIndex = 80 };
                act.Parameters[1] = "NONEXISTENT_TEAM";
                act.Parameters[6] = "999INVALID";
                t.Actions.Add(act);
                t.Actions.Add(new TriggerAction { ActionIndex = 8888 });
            }
            else if (i % 4 == 3)
            {
                // Very long lists (25 events, 25 actions)
                for (int k = 0; k < 25; k++)
                {
                    if (k > 0 && k % 5 == 0)
                        t.Conditions.Add(TIConditionGroups.CreateOrCondition());
                    if (k % 3 == 0)
                        t.Conditions.Add(TIConditionGroups.CreateNotCondition());
                    t.Conditions.Add(new TriggerCondition { ConditionIndex = 13 });
                    t.Actions.Add(new TriggerAction { ActionIndex = 56 });
                }
            }

            map.AddTrigger(t);
            if (i % 3 != 0)
                map.AddTag(new Tag { ID = $"0200{i:D4}", Name = t.Name, Trigger = t, Repeating = i % 3 });
            if (i % 5 == 0)
                map.TIMetadata.SetFolder(t, $"Folder {i % 8}");
            if (i % 6 == 0)
                map.TIMetadata.SetNote(t, $"Note for stress trigger {i}");
        }

        var sw = Stopwatch.StartNew();
        var attIndex = TriggerAttachmentSummary.BuildMapIndex(map);
        int formatted = 0;
        int searched = 0;
        foreach (var t in map.Triggers)
        {
            var parsed = TIConditionGroups.Parse(t.Conditions);
            var flat = TIConditionGroups.Flatten(parsed);
            if (flat.Count != t.Conditions.Count)
                throw new InvalidOperationException($"Flatten mismatch on trigger {t.ID}");

            attIndex.TryGetValue(t, out var att);
            string sentence = formatter.FormatTrigger(map, t, att);
            if (string.IsNullOrWhiteSpace(sentence))
                throw new InvalidOperationException($"Empty sentence on trigger {t.ID}");
            formatted++;

            string blob = TITriggerSearch.BuildSearchText(map, t, formatter, att);
            if (TITriggerSearch.Matches(blob, "NONEXISTENT_TEAM"))
                searched++;
        }

        // Metadata round-trip on 400 triggers
        var ini = new IniFile();
        map.TIMetadata.WriteToIni(map, ini);
        var checkStore = new TITriggerMetadataStore();
        checkStore.ReadFromIni(map, ini);
        if (checkStore.Folders.Count != map.TIMetadata.Folders.Count)
            throw new InvalidOperationException("Folder count mismatch after round-trip");

        sw.Stop();
        Console.WriteLine($"STRESS OK: {formatted} triggers formatted/validated, {searched} matched missing-team search, {checkStore.Folders.Count} folders round-tripped in {sw.ElapsedMilliseconds} ms");
        return 0;
    }
}
