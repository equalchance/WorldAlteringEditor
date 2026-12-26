using MapEditorLibrary;
using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Models;
using MapEditorLibrary.Models.Enums;
using MapEditorLibrary.TI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rampastring.Tools;

namespace MapEditorTI.Tests;

[TestClass]
public class SentenceFormatterTests
{
    private static (Map Map, TriggerSentenceFormatter Formatter) CreateFixture()
    {
        var map = new Map();
        var editorConfig = CreateEditorConfig();
        typeof(Map).GetProperty(nameof(Map.EditorConfig))!.SetValue(map, editorConfig);

        var rules = new Rules();
        rules.UnitTypes.Add(new UnitType("2TNK") { Name = "Medium Tank", Index = 0 });
        rules.BuildingTypes.Add(new BuildingType("GAPOWR") { Name = "GDI Power Plant", Index = 0 });
        rules.SuperWeaponTypes.Add(new SuperWeaponType("IonCannonSpecial") { Name = "Ion Cannon", Index = 0 });
        typeof(Map).GetProperty(nameof(Map.Rules))!.SetValue(map, rules);

        var nod = new HouseType("Nod") { Index = 1 };
        var nodNw = new HouseType("NodNW") { Index = 24 };
        var gdi = new HouseType("GDI") { Index = 0 };
        map.HouseTypes.AddRange(new[] { gdi, nod, nodNw });
        map.Houses.AddRange(new[] { new House("GDI", gdi), new House("Nod", nod), new House("NodNW", nodNw) });

        map.LocalVariables.Add(new LocalVariable(3) { Name = "Fortress Bridge Destroyed" });
        map.TeamTypes.Add(new TeamType("01000201") { Name = "Nod Attack Wave 1", HouseType = nod });

        var sentencePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "TSMapEditor", "Config", "Default", "TriggerSentences.ini"));
        var sentenceCfg = TriggerSentenceConfig.LoadFromIni(new IniFile(sentencePath));
        return (map, new TriggerSentenceFormatter(sentenceCfg));
    }

    private static EditorConfig CreateEditorConfig()
    {
        var cfg = new EditorConfig();

        void AddEv(int id, string name, params (int idx, TriggerParamType type, string label)[] ps)
        {
            var t = new TriggerEventType(id) { Name = name };
            for (int i = 0; i < t.Parameters.Length; i++)
                t.Parameters[i] = new TriggerEventParam(TriggerParamType.Unused, null);
            foreach (var (idx, type, label) in ps)
                t.Parameters[idx] = new TriggerEventParam(type, label);
            cfg.TriggerEventTypes[id] = t;
        }

        void AddAct(int id, string name, params (int idx, TriggerParamType type, string label)[] ps)
        {
            var t = new TriggerActionType(id) { Name = name };
            for (int i = 0; i < t.Parameters.Length; i++)
                t.Parameters[i] = new TriggerActionParam(TriggerParamType.Unused, null);
            foreach (var (idx, type, label) in ps)
                t.Parameters[idx] = new TriggerActionParam(type, label);
            cfg.TriggerActionTypes[id] = t;
        }

        AddEv(1, "Entered By", (1, TriggerParamType.HouseType, null));
        AddEv(13, "Elapsed Time", (1, TriggerParamType.Number, null));
        AddEv(30, "Low Power", (1, TriggerParamType.HouseType, null));
        AddEv(36, "Local Is Set", (1, TriggerParamType.LocalVariable, null));
        AddEv(700, "Unit Comes Near Attached Object (TI)", (1, TriggerParamType.HouseType, null), (2, TriggerParamType.Number, "Distance (cells)"));
        AddEv(701, "Entered By Type (TI)", (1, TriggerParamType.HouseType, null), (2, TriggerParamType.Techno, null));
        AddEv(702, "House Owns At Least (TI)", (1, TriggerParamType.Number, "Count"), (2, TriggerParamType.Techno, null));
        AddEv(703, "House Owns Fewer Than (TI)", (1, TriggerParamType.Number, "Count"), (2, TriggerParamType.Techno, null));
        AddEv(704, "Full Power (TI)", (1, TriggerParamType.HouseType, null));
        AddEv(705, "OR (TI)");
        AddEv(706, "NOT (TI)");
        AddEv(707, "Team Is Gone (TI)", (1, TriggerParamType.TeamType, null));
        AddEv(999, "Custom Future Event", (1, TriggerParamType.HouseType, "Owner"), (2, TriggerParamType.Number, "Amount"));

        AddAct(54, "Disable Trigger", (1, TriggerParamType.Trigger, null));
        AddAct(56, "Local Set", (1, TriggerParamType.LocalVariable, null));
        AddAct(63, "Apply 100 Damage at", (1, TriggerParamType.Waypoint, null));
        AddAct(80, "Reinforcement At Waypoint", (1, TriggerParamType.TeamType, null), (6, TriggerParamType.WaypointZZ, null));
        AddAct(700, "Fire Superweapon at Waypoint (TI)", (1, TriggerParamType.SuperWeapon, null), (2, TriggerParamType.HouseType, null), (6, TriggerParamType.WaypointZZ, null));
        AddAct(701, "Create Crate (TI)", (6, TriggerParamType.WaypointZZ, null));
        AddAct(702, "Set Tech Level (TI)", (1, TriggerParamType.Techno, null), (2, TriggerParamType.Number, "Tech Level"));
        AddAct(703, "Move Waypoint to Random Waypoint (TI)", (1, TriggerParamType.Number, "First waypoint"), (2, TriggerParamType.Number, "Last waypoint"), (6, TriggerParamType.WaypointZZ, null));
        AddAct(704, "AI Command (TI)", (1, TriggerParamType.Number, "Order"), (2, TriggerParamType.Number, "Number"), (3, TriggerParamType.HouseType, "House"), (4, TriggerParamType.Number, "Player"), (6, TriggerParamType.WaypointZZ, null));
        cfg.TriggerActionTypes[704].Parameters[1] = new TriggerActionParam(TriggerParamType.Number, "Order", new List<string> { "0 Switch off", "1 Switch on", "5 Attack waypoint", "6 Attack house", "10 Set level" });
        AddAct(705, "AI Personality (TI)", (1, TriggerParamType.Number, "Personality"), (2, TriggerParamType.Number, "Player"));
        cfg.TriggerActionTypes[705].Parameters[1] = new TriggerActionParam(TriggerParamType.Number, "Personality", new List<string> { "10 Kane's Fire" });
        AddAct(706, "Send Team Every N Seconds (TI)", (1, TriggerParamType.TeamType, null), (2, TriggerParamType.Number, "Seconds"), (3, TriggerParamType.Number, "When"), (4, TriggerParamType.Number, "How"), (5, TriggerParamType.Number, "Waves"), (6, TriggerParamType.WaypointZZ, null));
        AddAct(707, "Stop Sending Team (TI)", (1, TriggerParamType.TeamType, null), (2, TriggerParamType.Number, "Which"), (3, TriggerParamType.HouseType, "House"));
        AddAct(708, "Run Lua Function (TI)", (1, TriggerParamType.String, "Function"));
        AddAct(998, "Custom Future Action", (1, TriggerParamType.TeamType, "Squad"), (6, TriggerParamType.WaypointZZ, "Target"));

        return cfg;
    }

    [TestMethod]
    public void FortressBridgeExample_FormatsNaturallyWithResolvedNamesAndMetadata()
    {
        var (map, formatter) = CreateFixture();
        var trig = new Trigger("01000266")
        {
            Name = "Fortress Bridge",
            HouseType = map.HouseTypes[1],
            Disabled = true,
            Easy = true,
            Normal = true,
            Hard = false
        };
        var tag = new Tag { ID = "02000266", Name = "Fortress Bridge (tag)", Repeating = 0, Trigger = trig };
        map.AddTrigger(trig);
        map.AddTag(tag);
        map.CellTags.Add(new CellTag(new MapEditorLibrary.GameMath.Point2D(10, 10), tag));
        map.CellTags.Add(new CellTag(new MapEditorLibrary.GameMath.Point2D(11, 10), tag));

        var ev1 = new TriggerCondition { ConditionIndex = 1 }; ev1.Parameters[1] = "1"; // Nod
        var evOr = new TriggerCondition { ConditionIndex = 705 };
        var ev2 = new TriggerCondition { ConditionIndex = 1 }; ev2.Parameters[1] = "24"; // NodNW
        trig.Conditions.AddRange(new[] { ev1, evOr, ev2 });

        var a1 = new TriggerAction { ActionIndex = 63 }; a1.Parameters[1] = "50"; // AY
        var a2 = new TriggerAction { ActionIndex = 56 }; a2.Parameters[1] = "3";  // Fortress Bridge Destroyed
        var a3 = new TriggerAction { ActionIndex = 54 }; a3.Parameters[1] = trig.ID; // self
        trig.Actions.AddRange(new[] { a1, a2, a3 });

        string sentence = formatter.FormatTrigger(map, trig);

        StringAssert.Contains(sentence, "When a unit of Nod enters, or a unit of NodNW enters, then: ");
        StringAssert.Contains(sentence, "100 damage at waypoint AY (50)");
        StringAssert.Contains(sentence, "set local 'Fortress Bridge Destroyed'");
        StringAssert.Contains(sentence, "switch off this trigger.");
        StringAssert.Contains(sentence, "Off at start");
        StringAssert.Contains(sentence, "Once");
        StringAssert.Contains(sentence, "Easy/Medium only");
        StringAssert.Contains(sentence, "Attached: 2 cells");
    }

    [TestMethod]
    public void NegatedAndSpecialHouses_AndTechno_ResolveCleanly()
    {
        var (map, formatter) = CreateFixture();
        var trig = new Trigger("01000010") { Name = "Test", HouseType = map.HouseTypes[0] };
        map.AddTrigger(trig);
        map.AddTag(new Tag { ID = "02000010", Repeating = 2, Trigger = trig });

        var evNot = new TriggerCondition { ConditionIndex = 706 };
        var evLow = new TriggerCondition { ConditionIndex = 30 }; evLow.Parameters[1] = "1"; // Nod
        var evNear = new TriggerCondition { ConditionIndex = 700 }; evNear.Parameters[1] = "-4"; evNear.Parameters[2] = "5";
        trig.Conditions.AddRange(new[] { evNot, evLow, evNear });

        var actTech = new TriggerAction { ActionIndex = 702 }; actTech.Parameters[1] = "2TNK"; actTech.Parameters[2] = "3";
        trig.Actions.Add(actTech);

        string sentence = formatter.FormatTrigger(map, trig);
        StringAssert.Contains(sentence, "Nod does not have low power and a unit of any human player comes within 5 cells");
        StringAssert.Contains(sentence, "set tech level of Medium Tank to 3");
        StringAssert.Contains(sentence, "Repeating");
    }

    [TestMethod]
    public void FallbackAndMissingReferencesAndUnknownIds_NeverCrash()
    {
        var (map, formatter) = CreateFixture();
        var trig = new Trigger("01000099") { Name = "", HouseType = null };
        map.AddTrigger(trig);

        var customEv = new TriggerCondition { ConditionIndex = 999 };
        customEv.Parameters[1] = "1";
        customEv.Parameters[2] = "42";
        var unknownEv = new TriggerCondition { ConditionIndex = 12345 };
        trig.Conditions.AddRange(new[] { customEv, unknownEv });

        var customAct = new TriggerAction { ActionIndex = 998 };
        customAct.Parameters[1] = "01000201";
        customAct.Parameters[6] = "AY";
        var missingTeamAct = new TriggerAction { ActionIndex = 80 };
        missingTeamAct.Parameters[1] = "MISSING_TEAM";
        missingTeamAct.Parameters[6] = "???"; // invalid WaypointZZ
        var unknownAct = new TriggerAction { ActionIndex = 54321 };
        trig.Actions.AddRange(new[] { customAct, missingTeamAct, unknownAct });

        string sentence = formatter.FormatTrigger(map, trig);
        StringAssert.Contains(sentence, "Custom Future Event (Owner: Nod, Amount: 42)");
        StringAssert.Contains(sentence, "Unknown event #12345");
        StringAssert.Contains(sentence, "Custom Future Action (Squad: 'Nod Attack Wave 1', Target: AY (50))");
        StringAssert.Contains(sentence, "(missing team MISSING_TEAM)");
        StringAssert.Contains(sentence, "Unknown action #54321");
        StringAssert.Contains(sentence, "No tag");
    }

    [TestMethod]
    public void TriggerWithoutEventsOrActions_FormatsGracefully()
    {
        var (map, formatter) = CreateFixture();
        var trig = new Trigger("01000001") { Name = "Empty", HouseType = map.HouseTypes[0] };
        map.AddTrigger(trig);

        string sentence = formatter.FormatTrigger(map, trig);
        StringAssert.Contains(sentence, "No events required");
        StringAssert.Contains(sentence, "do nothing");
    }

    [TestMethod]
    public void TIActions700To708_AndEvents700To707_FormatAllOptionsClearly()
    {
        var (map, formatter) = CreateFixture();
        var trig = new Trigger("01000050") { Name = "TI Showcase", HouseType = map.HouseTypes[1] }; // Nod
        map.AddTrigger(trig);

        // Action 706: all When/How/Waves options
        var a706Rand = new TriggerAction { ActionIndex = 706 };
        a706Rand.Parameters[1] = "01000201";
        a706Rand.Parameters[2] = "120";
        a706Rand.Parameters[3] = "1"; // Random
        a706Rand.Parameters[4] = "0"; // At waypoint
        a706Rand.Parameters[5] = "0"; // Without end
        a706Rand.Parameters[6] = "AP";
        Assert.AreEqual(
            "send team 'Nod Attack Wave 1' every 60 to 180 seconds at waypoint AP (41), without end",
            formatter.FormatSingleAction(map, trig, a706Rand));
        Assert.AreEqual("Nod Attack Wave 1 @ AP", TriggerSentenceFormatter.FormatActionShortSummary(map, trig, a706Rand));

        var a706Edge = new TriggerAction { ActionIndex = 706 };
        a706Edge.Parameters[1] = "01000201";
        a706Edge.Parameters[2] = "90";
        a706Edge.Parameters[3] = "2"; // Same after last gone
        a706Edge.Parameters[4] = "1"; // From edge
        a706Edge.Parameters[5] = "3"; // 3 waves
        Assert.AreEqual(
            "send team 'Nod Attack Wave 1' every 90 seconds after the last one is gone from the edge of the map, 3 waves",
            formatter.FormatSingleAction(map, trig, a706Edge));

        var a706Base = new TriggerAction { ActionIndex = 706 };
        a706Base.Parameters[1] = "01000201";
        a706Base.Parameters[2] = "60";
        a706Base.Parameters[3] = "3"; // Random after last gone
        a706Base.Parameters[4] = "2"; // From base
        a706Base.Parameters[5] = "1"; // 1 wave
        Assert.AreEqual(
            "send team 'Nod Attack Wave 1' every 30 to 90 seconds after the last one is gone from the base, 1 wave",
            formatter.FormatSingleAction(map, trig, a706Base));

        // Action 707: Which 0, 1, 2
        var a707 = new TriggerAction { ActionIndex = 707 };
        a707.Parameters[1] = "01000201";
        a707.Parameters[2] = "0";
        Assert.AreEqual("stop sending team 'Nod Attack Wave 1'", formatter.FormatSingleAction(map, trig, a707));
        a707.Parameters[2] = "1";
        Assert.AreEqual("stop sending all teams of the house of 'Nod Attack Wave 1'", formatter.FormatSingleAction(map, trig, a707));
        a707.Parameters[2] = "2";
        a707.Parameters[3] = "0"; // GDI
        Assert.AreEqual("stop sending all teams of GDI", formatter.FormatSingleAction(map, trig, a707));

        // Action 704: AI Command orders + Player 1..8
        var a704 = new TriggerAction { ActionIndex = 704 };
        a704.Parameters[1] = "5"; // Attack waypoint
        a704.Parameters[2] = "50";
        a704.Parameters[4] = "0";
        a704.Parameters[6] = "AP";
        Assert.AreEqual("tell Nod AI to attack waypoint AP (41) with 50% of army", formatter.FormatSingleAction(map, trig, a704));

        a704.Parameters[1] = "10"; // Set level
        a704.Parameters[2] = "4"; // Brutal
        a704.Parameters[4] = "2"; // Player 2
        Assert.AreEqual("set player 2 AI level to Brutal", formatter.FormatSingleAction(map, trig, a704));

        // Action 705: Personality
        var a705 = new TriggerAction { ActionIndex = 705 };
        a705.Parameters[1] = "10";
        a705.Parameters[2] = "0";
        Assert.AreEqual("set AI personality of Nod to Kane's Fire", formatter.FormatSingleAction(map, trig, a705));

        // Action 708: Run Lua Function
        var a708 = new TriggerAction { ActionIndex = 708 };
        a708.Parameters[1] = "InvasionNW";
        Assert.AreEqual("run Lua function 'InvasionNW'", formatter.FormatSingleAction(map, trig, a708));
        Assert.AreEqual("InvasionNW", TriggerSentenceFormatter.FormatActionShortSummary(map, trig, a708));

        // Action 700, 701, 702 (locked), 703
        var a700 = new TriggerAction { ActionIndex = 700 };
        a700.Parameters[1] = "0";
        a700.Parameters[2] = "-1";
        a700.Parameters[6] = "AP";
        Assert.AreEqual("fire Ion Cannon (IonCannonSpecial) of Nod at waypoint AP (41)", formatter.FormatSingleAction(map, trig, a700));

        var a702Lock = new TriggerAction { ActionIndex = 702 };
        a702Lock.Parameters[1] = "2TNK";
        a702Lock.Parameters[2] = "11";
        Assert.AreEqual("set tech level of Medium Tank to 11 (locked)", formatter.FormatSingleAction(map, trig, a702Lock));

        var a703 = new TriggerAction { ActionIndex = 703 };
        a703.Parameters[1] = "0";
        a703.Parameters[2] = "3";
        a703.Parameters[6] = "AP";
        Assert.AreEqual("move waypoint AP (41) to random waypoint from A (0) to D (3)", formatter.FormatSingleAction(map, trig, a703));

        // Events 700 (dist=0), 701, 702, 703 (count=1), 704, 707
        var e700Zero = new TriggerCondition { ConditionIndex = 700 };
        e700Zero.Parameters[1] = "-4";
        e700Zero.Parameters[2] = "0";
        Assert.AreEqual("a unit of any human player comes near attached object", formatter.FormatSingleEvent(map, trig, e700Zero, false, false));

        var e703One = new TriggerCondition { ConditionIndex = 703 };
        e703One.Parameters[1] = "1";
        e703One.Parameters[2] = "GAPOWR";
        Assert.AreEqual("Nod owns no GDI Power Plant", formatter.FormatSingleEvent(map, trig, e703One, false, false));

        var e707 = new TriggerCondition { ConditionIndex = 707 };
        e707.Parameters[1] = "01000201";
        Assert.AreEqual("team 'Nod Attack Wave 1' is gone", formatter.FormatSingleEvent(map, trig, e707, false, false));
        Assert.AreEqual("team 'Nod Attack Wave 1' is active or has not appeared yet", formatter.FormatSingleEvent(map, trig, e707, true, false));
        Assert.AreEqual("Nod Attack Wave 1", TriggerSentenceFormatter.FormatEventShortSummary(map, trig, e707));
    }
}
