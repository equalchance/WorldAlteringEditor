using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Models;
using MapEditorLibrary.Models.Enums;
using MapEditorLibrary.TI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rampastring.Tools;

namespace MapEditorTI.Tests;

[TestClass]
public class MetadataAndSearchTests
{
    private static Map CreateTestMap(int triggerCount = 3)
    {
        var map = new Map();
        var cfg = new EditorConfig();
        AddEv(cfg, 1, "Entered By", (1, TriggerParamType.HouseType));
        AddEv(cfg, 36, "Local Is Set", (1, TriggerParamType.LocalVariable));
        AddEv(cfg, 705, "OR (TI)");
        AddEv(cfg, 706, "NOT (TI)");
        AddAct(cfg, 63, "Apply 100 Damage at", (1, TriggerParamType.Waypoint));
        AddAct(cfg, 80, "Reinforcement At Waypoint", (1, TriggerParamType.TeamType), (6, TriggerParamType.WaypointZZ));
        typeof(Map).GetProperty(nameof(Map.EditorConfig))!.SetValue(map, cfg);
        typeof(Map).GetProperty(nameof(Map.Rules))!.SetValue(map, new Rules());

        var gdi = new HouseType("GDI") { Index = 0 };
        var nod = new HouseType("Nod") { Index = 1 };
        map.HouseTypes.AddRange(new[] { gdi, nod });
        map.Houses.AddRange(new[] { new House("GDI", gdi), new House("Nod", nod) });
        map.LocalVariables.Add(new LocalVariable(5) { Name = "Bridge Blown" });
        map.TeamTypes.Add(new TeamType("01000201") { Name = "Cyborg Assault", HouseType = nod });

        for (int i = 0; i < triggerCount; i++)
        {
            var t = new Trigger($"0100000{i}") { Name = $"Trigger {i}", HouseType = nod };
            map.AddTrigger(t);
            map.AddTag(new Tag { ID = $"0200000{i}", Trigger = t, Name = $"Trigger {i} (tag)" });
        }

        return map;
    }

    private static void AddEv(EditorConfig cfg, int id, string name, params (int idx, TriggerParamType type)[] ps)
    {
        var t = new TriggerEventType(id) { Name = name };
        for (int i = 0; i < t.Parameters.Length; i++)
            t.Parameters[i] = new TriggerEventParam(TriggerParamType.Unused, null);
        foreach (var (idx, type) in ps)
            t.Parameters[idx] = new TriggerEventParam(type, null);
        cfg.TriggerEventTypes[id] = t;
    }

    private static void AddAct(EditorConfig cfg, int id, string name, params (int idx, TriggerParamType type)[] ps)
    {
        var t = new TriggerActionType(id) { Name = name };
        for (int i = 0; i < t.Parameters.Length; i++)
            t.Parameters[i] = new TriggerActionParam(TriggerParamType.Unused, null);
        foreach (var (idx, type) in ps)
            t.Parameters[idx] = new TriggerActionParam(type, null);
        cfg.TriggerActionTypes[id] = t;
    }

    [TestMethod]
    public void InvalidEventsNeverInsertHalfAList()
    {
        var map = CreateTestMap();
        var trigger = map.Triggers[0];
        int before = trigger.Conditions.Count;
        foreach (var bad in new[] { "2,1,0,60", "1,1,0", "1,1,0,60,1", "-1" })
        {
            Assert.ThrowsExactly<MapEditorLibrary.Misc.INIConfigException>(() => trigger.ParseConditions(bad, map.EditorConfig));
            Assert.AreEqual(before, trigger.Conditions.Count);
        }
    }

    [TestMethod]
    public void NotesPreserveUnknownEntriesAndPunctuation()
    {
        var map = CreateTestMap();
        var ini = new IniFile();
        const string name = TITriggerMetadataStore.IniSectionName;
        ini.SetStringValue(name, "Future", "1");
        ini.SetStringValue(name, "Note.missing", "leave me");
        ini.SetStringValue(name, "FolderList.bad", "x");
        map.TIMetadata.ReadFromIni(map, ini);
        map.TIMetadata.WriteToIni(map, ini);
        Assert.AreEqual(3, ini.GetSection(name).Keys.Count);
        map.TIMetadata.SetNote(map.Triggers[0], @"a;b\s");
        map.TIMetadata.WriteToIni(map, ini);
        map.TIMetadata.ReadFromIni(map, ini);
        Assert.AreEqual(@"a;b\s", map.TIMetadata.GetNote(map.Triggers[0]));
        Assert.AreEqual("1", ini.GetStringValue(name, "Future", ""));
        Assert.AreEqual("leave me", ini.GetStringValue(name, "Note.missing", ""));
        Assert.AreEqual("x", ini.GetStringValue(name, "FolderList.bad", ""));
    }

    [TestMethod]
    public void EmptyMetadata_WritesNoSection_SoOldMapsStayIdentical()
    {
        var map = CreateTestMap();
        var ini = new IniFile();
        map.TIMetadata.WriteToIni(map, ini);
        Assert.IsFalse(ini.SectionExists(TITriggerMetadataStore.IniSectionName));
    }

    [TestMethod]
    public void FoldersAndNotes_RoundTripThroughIni_AndSurviveOfficialMapWriter()
    {
        var map = CreateTestMap();
        map.TIMetadata.AddFolder("Attack Waves");
        map.TIMetadata.AddFolder("Empty Folder");
        map.TIMetadata.SetFolder(map.Triggers[0], "Attack Waves");
        map.TIMetadata.SetNote(map.Triggers[0], "Sends first wave after intro");
        map.TIMetadata.SetNote(map.Triggers[1], "Uses path C:\\test");

        var ini = new IniFile();
        map.TIMetadata.WriteToIni(map, ini);
        Assert.IsTrue(ini.SectionExists(TITriggerMetadataStore.IniSectionName));

        // Simulate official WAE writing triggers (removes Triggers/Events/Actions/EditorTriggerInfo only)
        MapEditorLibrary.Initialization.MapWriter.WriteTriggers(map, ini);
        Assert.IsTrue(ini.SectionExists(TITriggerMetadataStore.IniSectionName),
            "Official MapWriter.WriteTriggers must keep [TIEditorTriggers] untouched");

        // Reload into a fresh metadata store
        var reloaded = new TITriggerMetadataStore();
        reloaded.ReadFromIni(map, ini);

        CollectionAssert.AreEqual(new[] { "Attack Waves", "Empty Folder" }, reloaded.Folders.ToArray());
        Assert.AreEqual("Attack Waves", reloaded.GetFolder(map.Triggers[0]));
        Assert.IsNull(reloaded.GetFolder(map.Triggers[1]));
        Assert.AreEqual("Sends first wave after intro", reloaded.GetNote(map.Triggers[0]));
        Assert.AreEqual("Uses path C:\\test", reloaded.GetNote(map.Triggers[1]));
    }

    [TestMethod]
    public void RenameDeleteCloneAndIdRegen_KeepMetadataConsistent()
    {
        var map = CreateTestMap();
        map.TIMetadata.SetFolder(map.Triggers[0], "Waves");
        map.TIMetadata.SetNote(map.Triggers[0], "Wave note");

        Assert.IsTrue(map.TIMetadata.RenameFolder("Waves", "Nod Waves"));
        Assert.AreEqual("Nod Waves", map.TIMetadata.GetFolder(map.Triggers[0]));

        // Clone metadata
        map.TIMetadata.CopyMetadata(map.Triggers[0], map.Triggers[2]);
        Assert.AreEqual("Nod Waves", map.TIMetadata.GetFolder(map.Triggers[2]));
        Assert.AreEqual("Wave note", map.TIMetadata.GetNote(map.Triggers[2]));

        // Delete folder keeps triggers, clears assignment
        Assert.IsTrue(map.TIMetadata.RemoveFolder("Nod Waves"));
        Assert.AreEqual(0, map.TIMetadata.Folders.Count);
        Assert.IsNull(map.TIMetadata.GetFolder(map.Triggers[0]));
        Assert.AreEqual("Wave note", map.TIMetadata.GetNote(map.Triggers[0]));

        // Regenerate ID on trigger[0] -> writes under new ID
        map.Triggers[0].SetInternalID("01999999");
        var ini = new IniFile();
        map.TIMetadata.WriteToIni(map, ini);
        Assert.AreEqual("Wave note", ini.GetStringValue(TITriggerMetadataStore.IniSectionName, "Note.01999999", null));
        Assert.IsNull(ini.GetStringValue(TITriggerMetadataStore.IniSectionName, "Note.01000000", null));
    }

    [TestMethod]
    public void Search_MatchesNameSentenceNoteFolderTeamVariableWaypointHouse()
    {
        var map = CreateTestMap();
        var t = map.Triggers[0];
        t.Name = "Bridge Detonator";
        var ev = new TriggerCondition { ConditionIndex = 36 }; ev.Parameters[1] = "5"; // Bridge Blown
        t.Conditions.Add(ev);
        var act1 = new TriggerAction { ActionIndex = 63 }; act1.Parameters[1] = "50"; // AY
        var act2 = new TriggerAction { ActionIndex = 80 }; act2.Parameters[1] = "01000201"; act2.Parameters[6] = "AY";
        t.Actions.AddRange(new[] { act1, act2 });

        map.TIMetadata.SetFolder(t, "Bridge Traps");
        map.TIMetadata.SetNote(t, "Watch for subterranean APCs");

        var sentencePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "TriggerSentences.ini"));
        var formatter = new TriggerSentenceFormatter(TriggerSentenceConfig.LoadFromIni(new IniFile(sentencePath)));
        string blob = TITriggerSearch.BuildSearchText(map, t, formatter);

        Assert.IsTrue(TITriggerSearch.Matches(blob, "detonator"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "Bridge Blown"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "Cyborg Assault"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "01000201"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "AY"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "50"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "Nod"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "100 damage"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "subterranean"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "Bridge Traps"));
        Assert.IsTrue(TITriggerSearch.Matches(blob, "Nod AY"));
        Assert.IsFalse(TITriggerSearch.Matches(blob, "GDI"));
    }

    [TestMethod]
    public void Stress_400Triggers_SearchAndSentenceStayFast()
    {
        var map = CreateTestMap(400);
        var sentencePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "TriggerSentences.ini"));
        var formatter = new TriggerSentenceFormatter(TriggerSentenceConfig.LoadFromIni(new IniFile(sentencePath)));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var attachIndex = TriggerAttachmentSummary.BuildMapIndex(map);
        int matched = 0;
        foreach (var t in map.Triggers)
        {
            attachIndex.TryGetValue(t, out var att);
            string blob = TITriggerSearch.BuildSearchText(map, t, formatter, att);
            if (TITriggerSearch.Matches(blob, "Trigger 399"))
                matched++;
        }
        sw.Stop();

        Assert.AreEqual(1, matched);
        Assert.IsTrue(sw.ElapsedMilliseconds < 1000, $"400-trigger search took {sw.ElapsedMilliseconds} ms");
    }
}
