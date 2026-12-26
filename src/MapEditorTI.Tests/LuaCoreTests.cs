using MapEditorLibrary;
using MapEditorLibrary.CCEngine;
using MapEditorLibrary.GameMath;
using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rampastring.Tools;

namespace MapEditorTI.Tests;

[TestClass]
public class LuaCoreTests
{
    private static TILuaFunctionCatalog LoadDefaultCatalog()
    {
        string path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "LuaFunctions.ini"));
        return TILuaFunctionCatalog.LoadFromFile(path);
    }

    private static Map CreateTestMap()
    {
        var map = new Map();
        var rules = new Rules();
        rules.UnitTypes.Add(new UnitType("2TNK") { Name = "Medium Tank", Index = 0 });
        rules.InfantryTypes.Add(new InfantryType("E1") { Name = "Light Infantry", Index = 0 });
        rules.BuildingTypes.Add(new BuildingType("GAPOWR") { Name = "GDI Power Plant", Index = 0 });
        typeof(Map).GetProperty(nameof(Map.Rules))!.SetValue(map, rules);

        var nod = new HouseType("Nod") { Index = 1 };
        var gdi = new HouseType("GDI") { Index = 0 };
        map.HouseTypes.AddRange(new[] { gdi, nod });
        map.Houses.AddRange(new[] { new House("GDI", gdi), new House("Nod", nod) });

        map.TeamTypes.Add(new TeamType("01000201") { Name = "Hidden Tanks", HouseType = nod });
        var trig = new Trigger("01000010") { Name = "Open Gates", HouseType = nod };
        map.AddTrigger(trig);
        map.AddTag(new Tag { ID = "02000010", Name = "Convoy", Trigger = trig });
        map.LocalVariables.Add(new LocalVariable(0) { Name = "Base Destroyed" });
        map.Waypoints.Add(new Waypoint { Identifier = 12, Position = new Point2D(20, 20) });
        map.Waypoints.Add(new Waypoint { Identifier = 14, Position = new Point2D(25, 25) });
        map.Waypoints.Add(new Waypoint { Identifier = 41, Position = new Point2D(30, 30) }); // AP

        return map;
    }

    [TestMethod]
    public void ScriptStorage_RoundTripsSpecialCharactersAndUnicode()
    {
        var ini = new IniFile();
        string original =
            "  local s = \"a;b ~ c; ~~; äöü é 中文\"\n" +
            "function Start()\n" +
            "  Message(s) -- comment; with ~ and ;\n" +
            "end";

        Assert.IsTrue(TILuaScriptStorage.WriteToIni(ini, original, out string error), error);
        Assert.IsTrue(TILuaScriptStorage.HasScript(ini));

        var sec = ini.GetSection(TILuaScriptStorage.SectionName);
        Assert.IsNotNull(sec);
        Assert.AreEqual(4, sec.Keys.Count);
        Assert.IsTrue(sec.GetStringValue("1", "").StartsWith("|  local", StringComparison.Ordinal));
        Assert.IsFalse(sec.GetStringValue("1", "").Contains(';'));

        string decoded = TILuaScriptStorage.ReadFromIni(ini);
        Assert.AreEqual(original, decoded);
    }

    [TestMethod]
    public void ScriptStorage_RejectsOverlongLineWithoutMutatingIni()
    {
        var ini = new IniFile();
        Assert.IsTrue(TILuaScriptStorage.WriteToIni(ini, "function Start() end", out _));
        string tooLong = "local x = \"" + new string('a', 2005) + "\"";

        Assert.IsFalse(TILuaScriptStorage.WriteToIni(ini, tooLong, out string error));
        StringAssert.Contains(error, "Line 1");
        Assert.AreEqual("function Start() end", TILuaScriptStorage.ReadFromIni(ini));
    }

    [TestMethod]
    public void ScriptStorage_EmptyScriptRemovesSection()
    {
        var ini = new IniFile();
        Assert.IsTrue(TILuaScriptStorage.WriteToIni(ini, "function Start() end", out _));
        Assert.IsTrue(TILuaScriptStorage.HasScript(ini));

        Assert.IsTrue(TILuaScriptStorage.WriteToIni(ini, "", out _));
        Assert.IsFalse(TILuaScriptStorage.HasScript(ini));
        Assert.IsNull(ini.GetSection(TILuaScriptStorage.SectionName));
    }

    [TestMethod]
    public void FunctionCatalog_LoadsDefaultInOrderWithGroupsMethodsFieldsCallbacks()
    {
        var catalog = LoadDefaultCatalog();
        Assert.IsFalse(catalog.IsEmpty);
        Assert.AreEqual("Start", catalog.Entries[0].Name);
        Assert.IsTrue(catalog.Entries[0].IsCallback);
        Assert.IsTrue(catalog.GlobalsByName.ContainsKey("SendTeam"));
        Assert.IsTrue(catalog.MethodsByShortName.ContainsKey("Move"));
        Assert.IsTrue(catalog.Entries.Any(e => e.Name == "unit.Health" && e.IsField));

        var sendTeam = catalog.GlobalsByName["SendTeam"];
        Assert.AreEqual(TILuaArgCompletionKind.Team, sendTeam.ParsedArguments[0].CompletionKind);
        Assert.AreEqual(TILuaArgCompletionKind.Waypoint, sendTeam.ParsedArguments[1].CompletionKind);
    }

    [TestMethod]
    public void TemplateCatalog_ParsesDefaultTemplates()
    {
        string dir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "LuaTemplates"));
        var templates = TILuaTemplateCatalog.LoadFromDirectory(dir);
        Assert.IsTrue(templates.Count >= 3);
        Assert.IsFalse(string.IsNullOrWhiteSpace(templates[0].Title));
        Assert.IsFalse(string.IsNullOrWhiteSpace(templates[0].WhatItShows));
        Assert.IsFalse(string.IsNullOrWhiteSpace(templates[0].ChangeNotes));
        Assert.IsTrue(templates[0].DefinedFunctions.Contains("Warn"));
        Assert.IsTrue(templates.Any(t => t.DefinedFunctions.Contains("Start")));
    }

    [TestMethod]
    public void Analyzer_Nod16LuaPatternHasZeroFalseAlarms()
    {
        var catalog = LoadDefaultCatalog();
        var map = CreateTestMap();

        // Add trigger calling InvasionNW via action 708
        var trig = new Trigger("01000099") { Name = "Begin NodNW Invasion" };
        var act708 = new TriggerAction { ActionIndex = 708 };
        act708.Parameters[1] = "InvasionNW";
        trig.Actions.Add(act708);
        map.AddTrigger(trig);

        string script = @"
local Waves = {
  NW = {
    { ""Infantry"", 100, ""AP"" },
  },
}
local BaseDestroyed = { NW = ""Base Destroyed"" }

function InvasionNW() Begin(""NW"") end

function Begin(side)
  for number, wave in ipairs(Waves[side]) do
    Send(side, wave)
    Plan(side, number)
  end
end

function Send(side, wave)
  SendTeam(""Nod AI Attack "" .. side .. "" "" .. wave[1], wave[3])
end

function Plan(side, number)
  local seconds = Waves[side][number][2]
  After(Random(seconds // 2, seconds * 3 // 2), ""NextWave"", side, number)
end

function NextWave(side, number)
  if GetLocal(BaseDestroyed[side]) == 0 then
    Send(side, Waves[side][number])
    Plan(side, number)
  end
end
";
        var res = TILuaAnalyzer.Analyze(script, map, catalog);
        Assert.IsTrue(res.CheckerAvailable, "LuaCheck.dll should be available for tests.");
        Assert.IsFalse(res.HasSyntaxError);
        Assert.AreEqual(0, res.Diagnostics.Count,
            "Unexpected diagnostics: " + string.Join("; ", res.Diagnostics.Select(d => $"L{d.Line}[{d.Code}] {d.Message}")));

        var inv = res.Functions.First(f => f.Name == "InvasionNW");
        Assert.IsTrue(inv.CalledBy.Any(c => c.Contains("Begin NodNW Invasion")));
        var nextWave = res.Functions.First(f => f.Name == "NextWave");
        Assert.IsTrue(nextWave.CalledBy.Contains("Lua: Plan"));
    }

    [TestMethod]
    public void Analyzer_DetectsAllRequiredMistakesAndHints()
    {
        var catalog = LoadDefaultCatalog();
        var map = CreateTestMap();

        var trig = new Trigger("01000088") { Name = "Broken Call" };
        var act708 = new TriggerAction { ActionIndex = 708 };
        act708.Parameters[1] = "MissingFn";
        trig.Actions.Add(act708);
        map.AddTrigger(trig);

        string script = @"
local wave = 0

function start()
  Mesage(""hi"")
  local r = math.random(1, 5)
  local s = string.gsub(""abc"", ""a"", ""b"")
  After(30, ""Relif"")
  After(30, Relief)
  SendTeam(""Missing Team"", 99)
  FireTrigger(""No Such Trigger"")
  Create(""BADUNIT"", ""Nod"", 14)
  GetLocal(""No Var"")
  local tanks = Units { Tag = ""BadTag"", Type = ""2TNK"" }
  for _, u in ipairs(tanks) do
    u:Mve(12)
  end
  wave = wave + 1
  count = 5
end

function Relief()
  state.wave = 1
end
";
        var res = TILuaAnalyzer.Analyze(script, map, catalog);
        Assert.IsTrue(res.CheckerAvailable);
        Assert.IsFalse(res.HasSyntaxError);

        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "callback_case" && d.Message.Contains("Start")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "unknown_global" && d.Message.Contains("Mesage") && d.Message.Contains("Message")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "restricted_stdlib" && d.Message.Contains("math.random") && d.Message.Contains("Random")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "restricted_stdlib" && d.Message.Contains("string.gsub")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_callback_function" && d.Message.Contains("Relif") && d.Message.Contains("Relief")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "unquoted_function_name" && d.Message.Contains("\"Relief\"")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_team" && d.Message.Contains("Missing Team")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_waypoint" && d.Message.Contains("99")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_trigger" && d.Message.Contains("No Such Trigger")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_type" && d.Message.Contains("BADUNIT")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_local_var" && d.Message.Contains("No Var")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_tag" && d.Message.Contains("BadTag")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "unknown_method" && d.Message.Contains("Mve") && d.Message.Contains("Move")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "local_not_saved" && d.Severity == TILuaDiagnosticSeverity.Hint && d.Message.Contains("state.wave")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "global_not_saved" && d.Severity == TILuaDiagnosticSeverity.Hint && d.Message.Contains("state.count")));
        Assert.IsTrue(res.Diagnostics.Any(d => d.Code == "missing_trigger_lua_function" && d.Message.Contains("MissingFn")));
    }

    [TestMethod]
    public void Analyzer_ReportsSyntaxErrorWithLineNumber()
    {
        var res = TILuaAnalyzer.Analyze("function Start()\n  if true then\n    Message(\"hi\")\n", null, LoadDefaultCatalog());
        Assert.IsTrue(res.CheckerAvailable);
        Assert.IsTrue(res.HasSyntaxError);
        Assert.AreEqual(1, res.Diagnostics.Count);
        Assert.AreEqual(TILuaDiagnosticSeverity.Error, res.Diagnostics[0].Severity);
        Assert.IsTrue(res.Diagnostics[0].Line >= 1);
    }

    [TestMethod]
    public void SyntaxHighlighter_Handles5000LinesAndMultilineBlocksAndUnicodeQuickly()
    {
        var hl = new TILuaSyntaxHighlighter();
        hl.LoadCatalog(LoadDefaultCatalog());
        hl.SetOwnFunctions(new[] { "InvasionNW" });

        var lines = new List<string>(5000);
        lines.Add("--[[ block comment");
        lines.Add("still comment");
        lines.Add("]] local greeting = \"äöü é 中文\"");
        for (int i = 3; i < 5000; i++)
            lines.Add($"function Fn{i}() SendTeam(\"Hidden Tanks\", 14) InvasionNW() end -- line {i}");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var spans0 = hl.HighlightLine(lines, 1);
        Assert.IsTrue(spans0.All(s => s.Kind == TILuaHighlightKind.Comment));

        var spansEnd = hl.HighlightLine(lines, 4999);
        sw.Stop();

        Assert.IsTrue(spansEnd.Any(s => s.Kind == TILuaHighlightKind.Keyword));
        Assert.IsTrue(spansEnd.Any(s => s.Kind == TILuaHighlightKind.GameFunction));
        Assert.IsTrue(spansEnd.Any(s => s.Kind == TILuaHighlightKind.OwnFunction));
        Assert.IsTrue(spansEnd.Any(s => s.Kind == TILuaHighlightKind.Comment));
        Assert.IsTrue(sw.ElapsedMilliseconds < 500, $"Highlighting 5,000 lines took too long: {sw.ElapsedMilliseconds} ms");
    }

    [TestMethod]
    public void CompletionProvider_SuggestsMapEntitiesInsideQuotesAndMethodsAfterColon()
    {
        var catalog = LoadDefaultCatalog();
        var map = CreateTestMap();
        var ownFns = new[] { "Relief", "Ambush" };

        // Quoted Team completion in SendTeam("Hid|
        var ctxTeam = TILuaCompletionProvider.AnalyzeCaretContext(new[] { "SendTeam(\"Hid" }, 0, 13);
        Assert.IsTrue(ctxTeam.IsInsideString);
        Assert.AreEqual("SendTeam", ctxTeam.FunctionName);
        var teamItems = TILuaCompletionProvider.GetCompletions(ctxTeam, map, catalog, ownFns);
        Assert.IsTrue(teamItems.Any(i => i.InsertText == "Hidden Tanks"));

        // Quoted Function completion in After(30, "Rel|
        var ctxFn = TILuaCompletionProvider.AnalyzeCaretContext(new[] { "After(30, \"Rel" }, 0, 14);
        var fnItems = TILuaCompletionProvider.GetCompletions(ctxFn, map, catalog, ownFns);
        Assert.IsTrue(fnItems.Any(i => i.InsertText == "Relief"));

        // Quoted Trigger completion in FireTrigger("Open|
        var ctxTrig = TILuaCompletionProvider.AnalyzeCaretContext(new[] { "FireTrigger(\"Open" }, 0, 17);
        var trigItems = TILuaCompletionProvider.GetCompletions(ctxTrig, map, catalog, ownFns);
        Assert.IsTrue(trigItems.Any(i => i.InsertText == "Open Gates"));

        // Table filter completion in Units { Type = "2T|
        var ctxType = TILuaCompletionProvider.AnalyzeCaretContext(new[] { "Units { Type = \"2T" }, 0, 18);
        var typeItems = TILuaCompletionProvider.GetCompletions(ctxType, map, catalog, ownFns);
        Assert.IsTrue(typeItems.Any(i => i.InsertText == "2TNK"));

        // Method completion after ':' in tank:Mo|
        var ctxMethod = TILuaCompletionProvider.AnalyzeCaretContext(new[] { "tank:Mo" }, 0, 7);
        Assert.IsTrue(ctxMethod.IsAfterColon);
        var methodItems = TILuaCompletionProvider.GetCompletions(ctxMethod, map, catalog, ownFns);
        Assert.IsTrue(methodItems.Any(i => i.InsertText == "Move"));

        // Stdlib completion after 'math.'
        var ctxMath = TILuaCompletionProvider.AnalyzeCaretContext(new[] { "math.fl" }, 0, 7);
        var mathItems = TILuaCompletionProvider.GetCompletions(ctxMath, map, catalog, ownFns);
        Assert.IsTrue(mathItems.Any(i => i.InsertText == "floor"));
        Assert.IsFalse(mathItems.Any(i => i.InsertText == "random"));
    }
}
