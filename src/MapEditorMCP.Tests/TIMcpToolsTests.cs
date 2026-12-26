using MapEditorLibrary;
using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Extensions;
using MapEditorLibrary.GameMath;
using MapEditorLibrary.Models;
using MapEditorLibrary.Models.Enums;
using MapEditorLibrary.TI;
using MapEditorMCP.Http;
using MapEditorMCP.Scripting;
using MapEditorMCP.TI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Rampastring.Tools;
using System.Text.Json;

namespace MapEditorMCP.Tests;

[TestClass]
public sealed class TIMcpToolsTests
{
    private sealed class FakeBridge : ITILuaEditorBridge
    {
        public bool HasUnappliedLuaChanges { get; set; }
        public string LastNotifiedScript { get; private set; }
        public string LastNotifiedSummary { get; private set; }
        public int OrgNotifyCount { get; private set; }

        public void NotifyLuaScriptChanged(string newScript, string changeSummary)
        {
            LastNotifiedScript = newScript;
            LastNotifiedSummary = changeSummary;
        }

        public void NotifyTriggerOrganizationChanged() => OrgNotifyCount++;
    }

    private static string DefaultLuaFunctionsPath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "LuaFunctions.ini"));

    private static string DefaultLuaTemplatesDir => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "LuaTemplates"));

    private static string DefaultSentencesPath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "TriggerSentences.ini"));

    private static (Map Map, FakeBridge Bridge, TIMcpFacade Facade) CreateFixture(string guideDir = null)
    {
        var map = new Map();
        typeof(Map).GetProperty(nameof(Map.LoadedINI))!.SetValue(map, new IniFileEx());

        var cfg = new EditorConfig();
        void AddEv(int id, string name, string desc, params (int idx, TriggerParamType type)[] ps)
        {
            var e = new TriggerEventType(id) { Name = name, Description = desc };
            for (int i = 0; i < e.Parameters.Length; i++)
                e.Parameters[i] = new TriggerEventParam(TriggerParamType.Unused, null);
            foreach (var (idx, type) in ps)
                e.Parameters[idx] = new TriggerEventParam(type, null);
            cfg.TriggerEventTypes[id] = e;
        }
        void AddAct(int id, string name, string desc, params (int idx, TriggerParamType type)[] ps)
        {
            var a = new TriggerActionType(id) { Name = name, Description = desc };
            for (int i = 0; i < a.Parameters.Length; i++)
                a.Parameters[i] = new TriggerActionParam(TriggerParamType.Unused, null);
            foreach (var (idx, type) in ps)
                a.Parameters[idx] = new TriggerActionParam(type, null);
            cfg.TriggerActionTypes[id] = a;
        }

        AddEv(1, "Entered By", "Unit enters", (1, TriggerParamType.HouseType));
        AddEv(13, "Elapsed Time", "Seconds pass", (1, TriggerParamType.Number));
        AddEv(30, "Low Power", "Low power", (1, TriggerParamType.HouseType));
        AddEv(705, "OR (TI)", "Put it between two events: the trigger fires when the events above it are true, or those below it.");
        AddEv(706, "NOT (TI)", "Turns the next event around. Example: NOT, Low Power.");

        AddAct(56, "Local Set", "Set local", (1, TriggerParamType.LocalVariable));
        AddAct(80, "Reinforcement At Waypoint", "Send team", (1, TriggerParamType.TeamType), (6, TriggerParamType.WaypointZZ));
        AddAct(708, "Run Lua Function (TI)", "Calls a function of the map's Lua script by its name.", (1, TriggerParamType.String));
        typeof(Map).GetProperty(nameof(Map.EditorConfig))!.SetValue(map, cfg);

        var rules = new Rules();
        rules.UnitTypes.Add(new UnitType("2TNK") { Name = "Medium Tank", Index = 0 });
        typeof(Map).GetProperty(nameof(Map.Rules))!.SetValue(map, rules);

        var gdi = new HouseType("GDI") { Index = 0 };
        var nod = new HouseType("Nod") { Index = 1 };
        map.HouseTypes.AddRange(new[] { gdi, nod });
        map.Houses.AddRange(new[] { new House("GDI", gdi), new House("Nod", nod) });
        map.TeamTypes.Add(new TeamType("01000201") { Name = "Hidden Tanks", HouseType = nod });
        map.Waypoints.Add(new Waypoint { Identifier = 14, Position = new Point2D(20, 20) });
        map.LocalVariables.Add(new LocalVariable(0) { Name = "Base Destroyed" });

        var bridge = new FakeBridge();
        var catalog = TILuaFunctionCatalog.LoadFromFile(DefaultLuaFunctionsPath);
        var templates = TILuaTemplateCatalog.LoadFromDirectory(DefaultLuaTemplatesDir);
        var sentenceCfg = TriggerSentenceConfig.LoadFromIni(new IniFile(DefaultSentencesPath));
        var facade = new TIMcpFacade(
            map,
            bridge,
            catalogProvider: () => catalog,
            templateProvider: () => templates,
            sentenceFormatterProvider: () => new TriggerSentenceFormatter(sentenceCfg),
            mappingGuideDirectoryProvider: guideDir != null ? () => guideDir : null);

        return (map, bridge, facade);
    }

    [TestMethod]
    public void MissingWaveAndReinforcementWaypointsStayForManualRepair()
    {
        var (map, _, facade) = CreateFixture();
        var trigger = new Trigger("W1") { Name = "Arrival" };
        map.Triggers.Add(trigger);
        var wave = new TriggerAction { ActionIndex = 706 };
        wave.Parameters[6] = "ZZ";
        trigger.Actions.Add(wave);
        var reinforcement = new TriggerAction { ActionIndex = 80 };
        reinforcement.Parameters[6] = "ZZ";
        trigger.Actions.Add(reinforcement);
        Assert.AreEqual(2, facade.GetMapProblems().Length);
        wave.Parameters[4] = "1";
        Assert.AreEqual(1, facade.GetMapProblems().Length);
        wave.Parameters[4] = "2";
        Assert.AreSame(trigger, TIMapProblems.List(map).Single().MissionTrigger);
        map.Waypoints.Add(new Waypoint { Identifier = 701 });
        Assert.AreEqual(0, facade.GetMapProblems().Length);
    }

    [TestMethod]
    public void RepairsKeepNamedReferencesAndOriginalPositionsUntilAccepted()
    {
        var (map, _, facade) = CreateFixture();
        var unit = new Unit(map.Rules.UnitTypes[0]) { Position = new Point2D(291, 319) };
        map.Units.Add(unit);
        var preview = new Point2D(286, 314);
        TIMapProblems.PreviewMove(unit, preview, "SABER");
        unit.Position = preview;
        var empty = new AITriggerType("01");
        var named = new AITriggerType("02");
        map.AITriggerTypes.AddRange(new[] { empty, named });
        TIMapProblems.MissingTeam(empty, "<none>", "<none>");
        TIMapProblems.MissingTeam(named, "missing", "<none>");
        map.LoadedINI.SetStringValue("AITriggerTypesEnable", "01", "yes");
        Assert.AreEqual(3, facade.GetMapProblems().Length);
        Assert.AreEqual(new Point2D(291, 319), TIMapProblems.SavedPosition(unit));
        TIMapProblems.RemoveEmpty(map, map.AITriggerTypes);
        Assert.AreEqual("missing", TIMapProblems.PrimaryId(map.AITriggerTypes.Single()));
        Assert.AreEqual("", map.LoadedINI.GetStringValue("AITriggerTypesEnable", "01", ""));
        TIMapProblems.AcceptMove(unit);
        Assert.AreEqual(preview, TIMapProblems.SavedPosition(unit));
        Assert.AreEqual(1, facade.GetMapProblems().Length);
    }

    [TestMethod]
    public void ReloadGuardKeepsAppliedScriptsAndNotesEvenAfterAutosave()
    {
        var (map, _, facade) = CreateFixture();
        Assert.IsFalse(map.HasLocalScriptEdits);
        var result = facade.SetLuaScript("function Start() end", facade.GetLuaScript().ContentHash);
        Assert.IsTrue(map.HasLocalScriptEdits);
        facade.SetLuaScript("", result.ContentHash);
        Assert.IsFalse(map.HasLocalScriptEdits);
        map.TIMetadata.AddFolder("Protect this folder");
        map.TIMetadata.WriteToIni(map, map.LoadedINI);
        Assert.IsTrue(map.HasLocalScriptEdits);
    }

    [TestMethod]
    public void LuaScriptTools_ReadSetEditCheck_WorkAndGuardConflictsAndErrors()
    {
        var (map, bridge, facade) = CreateFixture();

        var initial = facade.GetLuaScript();
        Assert.IsFalse(initial.HasScript);
        Assert.AreEqual(string.Empty, initial.Text);
        Assert.IsTrue(initial.CheckerAvailable);

        // Wrong hash rejected
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.SetLuaScript("function Start() end", "wronghash"));

        // Syntax error rejected without storing
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.SetLuaScript("function Start( end", initial.ContentHash));
        Assert.IsFalse(TILuaScriptStorage.HasScript(map));

        // Unapplied UI changes refused without storing
        bridge.HasUnappliedLuaChanges = true;
        var uiEx = Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.SetLuaScript("function Start() end", initial.ContentHash));
        StringAssert.Contains(uiEx.Message, "unapplied");
        Assert.IsFalse(TILuaScriptStorage.HasScript(map));
        bridge.HasUnappliedLuaChanges = false;

        // Valid script with a persistence hint succeeds and returns the hint
        string script1 = "function Start()\n  count = 1\n  SendTeam(\"Hidden Tanks\", 14)\nend";
        var setRes = facade.SetLuaScript(script1.Replace("count = 1", "count = 1   "), initial.ContentHash);
        Assert.IsTrue(setRes.Applied);
        Assert.AreEqual(facade.GetLuaScript().ContentHash, setRes.ContentHash);
        Assert.IsTrue(setRes.Problems.Any(p => p.Severity == "hint" && p.Code == "global_not_saved"));
        Assert.AreEqual(script1, bridge.LastNotifiedScript);

        // Edit with 0 occurrences fails atomically
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.EditLuaScript(new List<TILuaScriptEdit> { new() { OldText = "NOT_THERE", NewText = "X" } }, setRes.ContentHash));

        // Edit with >1 occurrences fails atomically
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.EditLuaScript(new List<TILuaScriptEdit> { new() { OldText = "n", NewText = "m" } }, setRes.ContentHash));

        // Edit introducing syntax error fails atomically without mutating map
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.EditLuaScript(new List<TILuaScriptEdit> { new() { OldText = "end", NewText = "" } }, setRes.ContentHash));
        Assert.AreEqual(script1, TILuaScriptStorage.ReadFromMap(map));

        // Valid edit fixes the hint and updates hash
        var editRes = facade.EditLuaScript(
            new List<TILuaScriptEdit> { new() { OldText = "count = 1", NewText = "state.count = 1" } },
            setRes.ContentHash);
        Assert.IsTrue(editRes.Applied);
        Assert.AreNotEqual(setRes.ContentHash, editRes.ContentHash);
        Assert.AreEqual(0, editRes.Problems.Count);

        // check_lua_script checks without modifying stored script
        var checkRes = facade.CheckLuaScript("function Start()\n  Mesage(\"bad\")\nend");
        Assert.IsTrue(checkRes.IsValid);
        Assert.IsTrue(checkRes.Problems.Any(p => p.Code == "unknown_global"));
        Assert.IsTrue(TILuaScriptStorage.ReadFromMap(map).Contains("state.count = 1"));
    }

    [TestMethod]
    public void LuaFunctionsAndExamples_FilterAndRejectBadExampleNames()
    {
        var (_, _, facade) = CreateFixture();

        var funcs = facade.GetLuaFunctions("SendTeam");
        Assert.IsTrue(funcs.CatalogLoaded);
        Assert.IsTrue(funcs.Functions.Any(f => f.Name == "SendTeam"));

        var list = facade.GetLuaExamples();
        Assert.IsTrue(list.Examples.Count >= 3);
        Assert.IsNull(list.Selected);

        var detail = facade.GetLuaExamples(list.Examples[0].FileName);
        Assert.IsNotNull(detail.Selected);
        Assert.IsFalse(string.IsNullOrWhiteSpace(detail.Selected.Text));

        Assert.ThrowsExactly<MapFacadeValidationException>(() => facade.GetLuaExamples("../secret.lua"));
        Assert.ThrowsExactly<MapFacadeValidationException>(() => facade.GetLuaExamples("nonexistent.lua"));
    }

    [TestMethod]
    public void MissionOverview_Paginates300TriggersFiltersAndListsLuaCallers()
    {
        var (map, _, facade) = CreateFixture();
        var nod = map.HouseTypes[1];

        for (int i = 0; i < 300; i++)
        {
            var t = new Trigger($"0100{i:D4}")
            {
                Name = i == 5 ? "Begin Invasion" : $"Mission Trigger {i:D3}",
                HouseType = nod,
                Disabled = i % 2 == 0,
                Hard = i % 3 != 0
            };
            var ev = new TriggerCondition { ConditionIndex = 13 };
            ev.Parameters[1] = (i + 1).ToString();
            t.Conditions.Add(ev);

            if (i == 5)
            {
                var a708 = new TriggerAction { ActionIndex = 708 };
                a708.Parameters[1] = "InvasionStart";
                t.Actions.Add(a708);
            }
            map.AddTrigger(t);
            map.AddTag(new Tag { ID = $"0200{i:D4}", Name = t.Name, Trigger = t, Repeating = i % 3 });

            if (i < 50)
                map.TIMetadata.SetFolder(t, "Attack Waves");
            if (i == 5)
                map.TIMetadata.SetNote(t, "Starts Lua invasion waves");
        }

        string hash = facade.GetLuaScript().ContentHash;
        facade.SetLuaScript(
            "function Start()\n  After(10, \"Helper\")\nend\n\nfunction InvasionStart()\n  Helper()\nend\n\nfunction Helper()\nend",
            hash);

        // Page 1 of 300 triggers (pageSize=40 -> 8 pages)
        var page1 = facade.GetMissionOverview(page: 1, pageSize: 40);
        Assert.AreEqual(300, page1.TotalTriggers);
        Assert.AreEqual(300, page1.MatchedTriggers);
        Assert.AreEqual(40, page1.Triggers.Count);
        Assert.AreEqual(8, page1.TotalPages);

        // Lua call graph present
        var invFn = page1.LuaFunctions.First(f => f.Name == "InvasionStart");
        Assert.IsTrue(invFn.CalledBy.Any(c => c.Contains("Begin Invasion")));
        var helperFn = page1.LuaFunctions.First(f => f.Name == "Helper");
        Assert.IsTrue(helperFn.CalledBy.Contains("Lua: Start"));
        Assert.IsTrue(helperFn.CalledBy.Contains("Lua: InvasionStart"));

        // Folder filter
        var waves = facade.GetMissionOverview(folder: "Attack Waves", page: 1, pageSize: 100);
        Assert.AreEqual(50, waves.MatchedTriggers);
        Assert.IsTrue(waves.Triggers.All(t => t.Folder == "Attack Waves"));

        // Ungrouped filter
        var ungrouped = facade.GetMissionOverview(folder: "(Ungrouped)", page: 1, pageSize: 50);
        Assert.AreEqual(250, ungrouped.MatchedTriggers);

        // Text filter matches note/name/sentence
        var noteSearch = facade.GetMissionOverview(filter: "InvasionStart");
        Assert.AreEqual(1, noteSearch.MatchedTriggers);
        Assert.AreEqual("01000005", noteSearch.Triggers[0].Id);
        Assert.AreEqual("Starts Lua invasion waves", noteSearch.Triggers[0].Note);
        StringAssert.Contains(noteSearch.Triggers[0].Sentence, "run Lua function 'InvasionStart'");

        // Invalid page/pageSize
        Assert.ThrowsExactly<MapFacadeValidationException>(() => facade.GetMissionOverview(page: 0));
        Assert.ThrowsExactly<MapFacadeValidationException>(() => facade.GetMissionOverview(pageSize: 500));
    }

    [TestMethod]
    public void TriggerOrganization_GetAndSetFoldersNotesAndValidation()
    {
        var (map, bridge, facade) = CreateFixture();
        var t1 = new Trigger("01000001") { Name = "T1" };
        var t2 = new Trigger("01000002") { Name = "T2" };
        map.AddTrigger(t1);
        map.AddTrigger(t2);

        var org0 = facade.GetTriggerOrganization();
        Assert.AreEqual(0, org0.Folders.Count);

        var org1 = facade.SetTriggerOrganization(new TITriggerOrganizationUpdateRequest
        {
            ExpectedContentHash = org0.ContentHash,
            AddFolders = new List<string> { "Intro", "Waves" },
            Assignments = new List<TITriggerOrgAssignment>
            {
                new() { TriggerId = "01000001", Folder = "Intro", Note = "Opens mission" },
                new() { TriggerId = "01000002", Folder = "Waves", Note = "First wave" }
            }
        });

        Assert.AreEqual(2, org1.Folders.Count);
        Assert.AreEqual("Intro", map.TIMetadata.GetFolder(t1));
        Assert.AreEqual("Opens mission", map.TIMetadata.GetNote(t1));
        Assert.AreEqual(1, bridge.OrgNotifyCount);

        // Stale hash fails
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.SetTriggerOrganization(new TITriggerOrganizationUpdateRequest
            {
                ExpectedContentHash = org0.ContentHash,
                AddFolders = new List<string> { "ShouldNotAdd" }
            }));

        // Unknown trigger ID fails without mutating
        Assert.ThrowsExactly<MapFacadeValidationException>(() =>
            facade.SetTriggerOrganization(new TITriggerOrganizationUpdateRequest
            {
                ExpectedContentHash = org1.ContentHash,
                AddFolders = new List<string> { "AtomicCheck" },
                Assignments = new List<TITriggerOrgAssignment>
                {
                    new() { TriggerId = "99999999", Folder = "Intro" }
                }
            }));
        Assert.IsFalse(map.TIMetadata.Folders.Contains("AtomicCheck"));

        // Rename folder + clear note
        var org2 = facade.SetTriggerOrganization(new TITriggerOrganizationUpdateRequest
        {
            ExpectedContentHash = org1.ContentHash,
            RenameFolders = new List<TITriggerOrgFolderRename> { new() { OldName = "Waves", NewName = "Enemy Waves" } },
            Assignments = new List<TITriggerOrgAssignment> { new() { TriggerId = "01000001", Note = "" } }
        });
        Assert.AreEqual("Enemy Waves", map.TIMetadata.GetFolder(t2));
        Assert.AreEqual(string.Empty, map.TIMetadata.GetNote(t1));
    }

    [TestMethod]
    public void MappingGuide_ListsReadsHeadingsAndBlocksTraversal()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ti-wae-guide-test-" + Guid.NewGuid().ToString("N"));
        string guideDir = Path.Combine(tempRoot, "Mapping Guide");
        Directory.CreateDirectory(guideDir);
        File.WriteAllText(Path.Combine(tempRoot, "secret.md"), "# Secret\nDo not read.");
        File.WriteAllText(Path.Combine(guideDir, "not-markdown.txt"), "Not markdown");
        File.WriteAllText(Path.Combine(guideDir, "01_triggers.md"),
            "# Triggers Guide\n\nIntro text.\n\n## OR and NOT\nUse event 705 and 706.\n\n### Details\nMore details.\n\n## Attack Waves\nUse action 706.\n");

        try
        {
            var (_, _, facade) = CreateFixture(guideDir);

            // List files
            var list = facade.GetMappingGuide();
            Assert.IsTrue(list.GuideDirectoryFound);
            Assert.AreEqual(1, list.Files.Count);
            Assert.AreEqual("01_triggers.md", list.Files[0].FileName);
            CollectionAssert.Contains(list.Files[0].Headings, "OR and NOT");

            // Read whole file
            var full = facade.GetMappingGuide("01_triggers.md");
            StringAssert.Contains(full.Content, "Attack Waves");

            // Read single heading (includes child ### Details, stops before sibling ## Attack Waves)
            var sec = facade.GetMappingGuide("01_triggers.md", "OR and NOT");
            StringAssert.Contains(sec.Content, "Use event 705 and 706.");
            StringAssert.Contains(sec.Content, "More details.");
            Assert.IsFalse(sec.Content.Contains("Use action 706."));

            // Missing heading
            Assert.ThrowsExactly<MapFacadeValidationException>(() => facade.GetMappingGuide("01_triggers.md", "No Such Section"));

            // Traversal and non-md attempts must all be rejected
            string[] badPaths =
            {
                "../secret.md",
                "..\\secret.md",
                Path.Combine(tempRoot, "secret.md"),
                "sub/01_triggers.md",
                "not-markdown.txt",
                "C:\\Windows\\win.ini"
            };
            foreach (string bad in badPaths)
                Assert.ThrowsExactly<MapFacadeValidationException>(() => facade.GetMappingGuide(bad), $"Expected rejection for: {bad}");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ApplyScriptingChanges_CreatesOrAndNotTrigger_AndExposesClearDefinitions()
    {
        var (map, _, _) = CreateFixture();
        var scriptingFacade = new ScriptingFacade(map);

        // Verify definitions include clear descriptions for 705 and 706
        var defs = scriptingFacade.GetScriptingDefinitions();
        var evOr = defs.TriggerEvents.FirstOrDefault(e => e.Id == 705);
        var evNot = defs.TriggerEvents.FirstOrDefault(e => e.Id == 706);
        Assert.IsNotNull(evOr);
        Assert.IsNotNull(evNot);
        StringAssert.Contains(evOr.Description, "between two events");
        StringAssert.Contains(evNot.Description, "next event");

        // Create a trigger using 705 (OR) and 706 (NOT) via apply_scripting_changes
        var changeResult = scriptingFacade.ApplyScriptingChanges(new ScriptingChangeSetRequest
        {
            Creates = new ScriptingCreateOperations
            {
                Triggers = new List<TriggerCreate>
                {
                    new()
                    {
                        TemporaryKey = "t_or_not",
                        Value = new TriggerDataInput
                        {
                            Name = "MCP OR/NOT Trigger",
                            HouseType = "Nod",
                            Events = new List<TriggerEventInput>
                            {
                                new() { EventId = 1, Parameters = new List<ScriptingParameterValueInput> { new() { Index = 1, Value = "0" } } },
                                new() { EventId = 705 },
                                new() { EventId = 706 },
                                new() { EventId = 30, Parameters = new List<ScriptingParameterValueInput> { new() { Index = 1, Value = "1" } } }
                            },
                            Actions = new List<TriggerActionInput>
                            {
                                new() { ActionId = 708, Parameters = new List<ScriptingParameterValueInput> { new() { Index = 1, Value = "OnTrigger" } } }
                            }
                        }
                    }
                },
                Tags = new List<TagCreate>
                {
                    new()
                    {
                        TemporaryKey = "tag_or_not",
                        Value = new TagDataInput
                        {
                            Name = "MCP OR/NOT Trigger (tag)",
                            Repeating = 0,
                            Trigger = new ScriptingElementReference { Kind = ScriptingElementKind.Trigger, TemporaryKey = "t_or_not" }
                        }
                    }
                }
            }
        });

        Assert.IsTrue(changeResult.IsValid, string.Join("; ", changeResult.Diagnostics.Select(d => d.Message)));
        Assert.IsTrue(changeResult.Applied);

        var created = map.Triggers.Single(t => t.Name == "MCP OR/NOT Trigger");
        var groups = TIConditionGroups.Parse(created.Conditions);
        Assert.AreEqual(2, groups.Groups.Count);
        Assert.AreEqual(1, groups.Groups[0].Items[0].Condition.ConditionIndex);
        Assert.IsFalse(groups.Groups[0].Items[0].IsNegated);
        Assert.AreEqual(30, groups.Groups[1].Items[0].Condition.ConditionIndex);
        Assert.IsTrue(groups.Groups[1].Items[0].IsNegated);
    }

    [TestMethod]
    public async Task LoopbackHttpServer_ExposesAndCallsTIMcpTools()
    {
        var (_, _, facade) = CreateFixture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(facade);
        // Directly test tools that don't require a MonoGame WindowManager pump (get_mapping_guide)
        services.AddSingleton(new GameThreadDispatcher(null, CancellationToken.None));
        services.AddMcpServer().WithTools<TIMcpTools>();

        using var provider = services.BuildServiceProvider();
        int boundPort = 0;
        await using var server = new LoopbackHttpServer(0, port =>
        {
            boundPort = port;
            var endpoint = new McpHttpEndpoint(provider, NullLoggerFactory.Instance, port, "/mcp");
            return endpoint.HandleRequestAsync;
        }, cancelRequestOnReadEof: true);
        await server.StartAsync();

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://127.0.0.1:{boundPort}/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            EnableStandaloneGetStream = false
        });
        await using McpClient client = await McpClient.CreateAsync(transport);
        IList<McpClientTool> tools = await client.ListToolsAsync();

        string[] expectedTools =
        {
            "get_lua_script", "set_lua_script", "edit_lua_script", "check_lua_script",
            "get_lua_functions", "get_lua_examples", "get_mission_overview",
            "get_trigger_organization", "set_trigger_organization", "get_mapping_guide"
        };
        foreach (string toolName in expectedTools)
            Assert.IsTrue(tools.Any(t => t.Name == toolName), $"Missing MCP tool: {toolName}");

        var guideCall = await client.CallToolAsync("get_mapping_guide", new Dictionary<string, object>());
        Assert.IsFalse(guideCall.IsError == true);
    }
}
