using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TSMapEditor.UI.Controls;
using TSMapEditor.UI.Windows;

namespace TSMapEditor.TI;

/// <summary>
/// Hidden-desktop UI test driver activated only when TI_UI_SHOT_SCRIPT is set.
/// Drives real editor windows on the MonoGame UI thread and captures exact GPU backbuffer PNGs.
/// </summary>
public sealed class TIUiTestRunner : XNAControl
{
    private static string pendingShotPath;
    private static bool shotDone;

    private readonly Map map;
    private readonly WindowController windowController;
    private readonly Queue<string> commands = new();
    private int waitFrames = 8;
    private bool waitingForShot;
    private string waitingForSignalFile;

    private TIUiTestRunner(WindowManager windowManager, Map map, WindowController windowController, IEnumerable<string> lines)
        : base(windowManager)
    {
        this.map = map;
        this.windowController = windowController;
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith("#", StringComparison.Ordinal))
                commands.Enqueue(trimmed);
        }

        Width = 0;
        Height = 0;
        InputPassthrough = true;
    }

    public static void AttachIfRequested(XNAControl parent, Map map, WindowController windowController)
    {
        string scriptPath = Environment.GetEnvironmentVariable("TI_UI_SHOT_SCRIPT");
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
            return;

        var lines = File.ReadAllLines(scriptPath);
        MapEditorLibrary.Initialization.MapLoader.MapLoadErrors.Clear();
        var runner = new TIUiTestRunner(parent.WindowManager, map, windowController, lines);
        parent.AddChild(runner);
        Logger.Log($"TIUiTestRunner: loaded {runner.commands.Count} commands from {scriptPath}");
    }

    public static void OnAfterDraw(GraphicsDevice graphicsDevice)
    {
        string path = pendingShotPath;
        if (string.IsNullOrEmpty(path) || graphicsDevice == null)
            return;

        pendingShotPath = null;
        try
        {
            var pp = graphicsDevice.PresentationParameters;
            int w = pp.BackBufferWidth;
            int h = pp.BackBufferHeight;
            var data = new Color[w * h];
            graphicsDevice.GetBackBufferData(data);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var tex = new Texture2D(graphicsDevice, w, h, false, SurfaceFormat.Color);
            tex.SetData(data);
            using var fs = File.Create(path);
            tex.SaveAsPng(fs, w, h);
            Logger.Log($"TIUiTestRunner: saved screenshot {path} ({w}x{h})");
        }
        catch (Exception ex)
        {
            Logger.Log($"TIUiTestRunner: failed to save screenshot {path}: {ex}");
        }
        finally
        {
            shotDone = true;
        }
    }

    public override void Update(GameTime gameTime)
    {
        base.Update(gameTime);

        if (waitingForShot)
        {
            if (!shotDone)
                return;
            waitingForShot = false;
            waitFrames = 2;
        }

        if (!string.IsNullOrEmpty(waitingForSignalFile))
        {
            WindowManager.PowerSaveManager?.RequestRedraw();
            if (!File.Exists(waitingForSignalFile))
                return;

            try { File.Delete(waitingForSignalFile); } catch { }
            waitingForSignalFile = null;
            waitFrames = 3;
            return;
        }

        if (waitFrames > 0)
        {
            waitFrames--;
            WindowManager.PowerSaveManager?.RequestRedraw();
            return;
        }

        if (commands.Count == 0)
        {
            WindowManager.Game.Exit();
            return;
        }

        string cmd = commands.Dequeue();
        ExecuteCommand(cmd);
        WindowManager.PowerSaveManager?.RequestRedraw();
    }

    private void ExecuteCommand(string line)
    {
        int sp = line.IndexOf(' ');
        string verb = (sp < 0 ? line : line[..sp]).Trim().ToLowerInvariant();
        string arg = sp < 0 ? string.Empty : line[(sp + 1)..].Trim();

        Logger.Log($"TIUiTestRunner: exec [{verb}] {arg}");

        var tw = windowController.TriggersWindow;

        switch (verb)
        {
            case "wait":
                waitFrames = int.TryParse(arg, out int f) ? f : 4;
                break;

            case "dismiss_popups":
            {
                foreach (var field in typeof(WindowManager).GetFields(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                {
                    if (field.GetValue(WindowManager) is IEnumerable<XNAControl> rootControls)
                    {
                        foreach (var child in rootControls.ToList())
                        {
                            if (child is DarkeningPanel dp && dp.Children.Any(c => c is EditorMessageBox))
                            {
                                dp.Disable();
                                dp.Visible = false;
                            }
                            else if (child is EditorMessageBox mb)
                            {
                                mb.Disable();
                                mb.Visible = false;
                            }
                        }
                    }
                }
                waitFrames = 3;
                break;
            }

            case "set_size":
            {
                var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                {
                    double scale = TSMapEditor.Settings.UserSettings.Instance.RenderScale;
                    if (scale <= 0.1) scale = 1.0;
                    WindowManager.InitGraphicsMode(w, h, false);
                    WindowManager.SetRenderResolution((int)(w / scale), (int)(h / scale));
                    windowController.TriggersWindow.RefreshLayout();
                }
                waitFrames = 5;
                break;
            }

            case "shot":
                shotDone = false;
                pendingShotPath = arg;
                waitingForShot = true;
                break;

            case "open_problems":
                windowController.MapProblemsWindow.Open();
                waitFrames = 5;
                break;
            case "close_problems":
                windowController.MapProblemsWindow.Hide();
                waitFrames = 3;
                break;
            case "open_about":
                windowController.AboutWindow.Open();
                waitFrames = 4;
                break;

            case "close_about":
                windowController.AboutWindow.Hide();
                waitFrames = 2;
                break;

            case "difficulty_open":
                windowController.DifficultyWindow.Open();
                waitFrames = 5;
                break;
            case "difficulty_test":
                windowController.DifficultyWindow.TestDifficulty();
                waitFrames = 3;
                break;
            case "difficulty_close":
                windowController.DifficultyWindow.Hide();
                waitFrames = 3;
                break;

            case "wave_open":
                tw.TestWaveOpen();
                waitFrames = 4;
                break;

            case "wave_add":
                tw.TestWaveAdd();
                waitFrames = 4;
                break;

            case "rescue_check":
                tw.TestRescue();
                map.AutoSave(arg);
                break;

            case "open_triggers":
                tw.Open();
                waitFrames = 4;
                break;

            case "close_triggers":
                tw.Hide();
                waitFrames = 2;
                break;

            case "select_trigger":
            {
                var trig = map.Triggers.Find(t => t.ID == arg)
                    ?? map.Triggers.Find(t => t.Name.Contains(arg, StringComparison.OrdinalIgnoreCase));
                if (trig != null)
                    tw.SelectTrigger(trig, reveal: true);
                waitFrames = 3;
                break;
            }

            case "filter":
            {
                var tbFilter = tw.FindChild<EditorSuggestionTextBox>("tbFilter");
                tbFilter.Text = string.IsNullOrEmpty(arg) ? tbFilter.Suggestion : arg;
                waitFrames = 3;
                break;
            }

            case "add_folder_and_assign":
            {
                // arg: FolderName|TriggerId1,TriggerId2
                var parts = arg.Split('|');
                string folder = parts[0].Trim();
                map.TIMetadata.AddFolder(folder);
                if (parts.Length > 1)
                {
                    foreach (string id in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var t = map.Triggers.Find(x => x.ID == id || x.Name.Contains(id, StringComparison.OrdinalIgnoreCase));
                        if (t != null)
                            map.TIMetadata.SetFolder(t, folder);
                    }
                }
                tw.Open();
                waitFrames = 3;
                break;
            }

            case "set_note":
            {
                // arg: TriggerId|Note text
                var parts = arg.Split('|', 2);
                var t = map.Triggers.Find(x => x.ID == parts[0].Trim());
                if (t != null && parts.Length == 2)
                {
                    map.TIMetadata.SetNote(t, parts[1].Trim());
                    tw.SelectTrigger(t, reveal: true);
                }
                waitFrames = 3;
                break;
            }

            case "toggle_not_event":
            {
                var lbEvents = tw.FindChild<EditorListBox>("lbEvents");
                if (int.TryParse(arg, out int idx) && idx >= 0 && idx < lbEvents.Items.Count)
                    lbEvents.SelectedIndex = idx;
                var btnNot = tw.FindChild<EditorButton>("tiBtnToggleNot", optional: true);
                btnNot?.OnLeftClick(new InputEventArgs());
                waitFrames = 3;
                break;
            }

            case "select_action":
            {
                var lbActions = tw.FindChild<EditorListBox>("lbActions");
                if (int.TryParse(arg, out int idx) && idx >= 0 && idx < lbActions.Items.Count)
                    lbActions.SelectedIndex = idx;
                waitFrames = 3;
                break;
            }

            case "open_action_preset":
            {
                int paramIdx = int.TryParse(arg, out int p) ? p : 1;
                var presetBtn = tw.FindChild<EditorButton>("panelActionParametersPreset" + paramIdx, optional: true);
                if (presetBtn != null)
                {
                    var wp = presetBtn.GetWindowPoint();
                    SetCursorState(new Point(wp.X + presetBtn.Width / 2, wp.Y + presetBtn.Height / 2), leftDown: false);
                    presetBtn.OnLeftClick(new InputEventArgs());
                }
                waitFrames = 4;
                break;
            }

            case "inject_demo_triggers":
            {
                // Add an odd 705/706 trigger, an action 702 Techno trigger, and stress edge cases
                var house = map.GetHouseTypes().FirstOrDefault();

                var techTrig = new Trigger("01999001") { Name = "Unlock Mammoth Tank (Action 702)", HouseType = house };
                var ev = new TriggerCondition { ConditionIndex = 13 }; ev.Parameters[1] = "60";
                techTrig.Conditions.Add(ev);
                var act702 = new TriggerAction { ActionIndex = 702 };
                act702.Parameters[1] = "2TNK";
                act702.Parameters[2] = "2";
                techTrig.Actions.Add(act702);
                map.AddTrigger(techTrig);
                map.AddTag(new Tag { ID = "02999001", Name = techTrig.Name + " (tag)", Trigger = techTrig, Repeating = 0 });

                var oddTrig = new Trigger("01999002") { Name = "Odd OR/NOT Hand-Edited Case", HouseType = house, Disabled = true, Hard = false };
                oddTrig.Conditions.Add(TIConditionGroups.CreateOrCondition()); // leading OR
                oddTrig.Conditions.Add(TIConditionGroups.CreateNotCondition());
                oddTrig.Conditions.Add(TIConditionGroups.CreateNotCondition()); // double NOT
                var evLow = new TriggerCondition { ConditionIndex = 30 }; evLow.Parameters[1] = "1";
                oddTrig.Conditions.Add(evLow);
                oddTrig.Conditions.Add(TIConditionGroups.CreateOrCondition());
                oddTrig.Conditions.Add(TIConditionGroups.CreateOrCondition()); // consecutive OR
                var evEnt = new TriggerCondition { ConditionIndex = 1 }; evEnt.Parameters[1] = "-4";
                oddTrig.Conditions.Add(TIConditionGroups.CreateNotCondition());
                oddTrig.Conditions.Add(evEnt);
                oddTrig.Conditions.Add(TIConditionGroups.CreateNotCondition()); // dangling NOT
                var missingAct = new TriggerAction { ActionIndex = 80 };
                missingAct.Parameters[1] = "MISSING_TEAM_XYZ";
                missingAct.Parameters[6] = "AY";
                oddTrig.Actions.Add(missingAct);
                oddTrig.Actions.Add(new TriggerAction { ActionIndex = 9999 }); // unknown action
                map.AddTrigger(oddTrig);
                map.AddTag(new Tag { ID = "02999002", Name = oddTrig.Name + " (tag)", Trigger = oddTrig, Repeating = 2 });

                tw.Open();
                waitFrames = 3;
                break;
            }

            case "inject_400_stress":
            {
                var house = map.GetHouseTypes().FirstOrDefault();
                for (int i = 0; i < 400; i++)
                {
                    var t = new Trigger($"0188{i:D4}")
                    {
                        Name = i % 25 == 0 ? "" : $"Stress Wave {i:D3}",
                        HouseType = house
                    };
                    if (i == 1)
                    {
                        // Very long list: 15 events + 15 actions
                        for (int k = 0; k < 15; k++)
                        {
                            if (k > 0 && k % 4 == 0) t.Conditions.Add(TIConditionGroups.CreateOrCondition());
                            if (k % 3 == 0) t.Conditions.Add(TIConditionGroups.CreateNotCondition());
                            var c = new TriggerCondition { ConditionIndex = 13 }; c.Parameters[1] = (k * 10).ToString();
                            t.Conditions.Add(c);
                            var a = new TriggerAction { ActionIndex = 56 }; a.Parameters[1] = (k % Math.Max(1, map.LocalVariables.Count)).ToString();
                            t.Actions.Add(a);
                        }
                    }
                    map.AddTrigger(t);
                    map.AddTag(new Tag { ID = $"0288{i:D4}", Name = t.Name, Trigger = t });
                    if (i < 120)
                        map.TIMetadata.SetFolder(t, $"Stress Folder {(i / 30) + 1}");
                }
                tw.Open();
                waitFrames = 4;
                break;
            }

            case "open_lua":
                windowController.LuaScriptWindow.Open();
                waitFrames = 4;
                break;

            case "close_lua":
                windowController.LuaScriptWindow.Hide();
                waitFrames = 2;
                break;

            case "lua_apply_save":
                if (!windowController.LuaScriptWindow.ApplyToMap())
                    throw new InvalidOperationException("Could not embed script");
                map.AutoSave(arg);
                break;

            case "lua_verify_file":
                if (TILuaScriptStorage.NormalizeForFile(windowController.LuaScriptWindow.CodeEditor.GetText()) !=
                    TILuaScriptStorage.NormalizeForFile(File.ReadAllText(arg)))
                    throw new InvalidOperationException("Reopened script differs");
                Logger.Log("Embedded script verified");
                break;

            case "lua_set_file":
            {
                if (File.Exists(arg))
                {
                    string text = File.ReadAllText(arg, System.Text.Encoding.UTF8);
                    windowController.LuaScriptWindow.CodeEditor.SetText(text, clearUndo: true);
                    windowController.LuaScriptWindow.RunAnalysisNow();
                }
                waitFrames = 4;
                break;
            }

            case "lua_set_demo":
            {
                string demo =
                    "-- Mission script example (äöü é 中文)\n" +
                    "local wave = 0\n\n" +
                    "function Start()\n" +
                    "  Message(\"Hold the bridge for five minutes!\")\n" +
                    "  After(300, \"Relief\")\n" +
                    "  WhenNear(12, 5, \"Nod\", \"Ambush\")\n" +
                    "end\n\n" +
                    "function Ambush(unit)\n" +
                    "  wave = wave + 1 -- hint: not saved\n" +
                    "  Mesage(\"Typo check\")\n" +
                    "  for _, tank in ipairs(SendTeam(\"Missing Team\", 14)) do\n" +
                    "    tank:Attack(unit)\n" +
                    "  end\n" +
                    "end\n\n" +
                    "function Relief()\n" +
                    "  Win()\n" +
                    "end";
                windowController.LuaScriptWindow.CodeEditor.SetText(demo, clearUndo: true);
                windowController.LuaScriptWindow.RunAnalysisNow();
                waitFrames = 4;
                break;
            }

            case "lua_autocomplete":
            {
                var ed = windowController.LuaScriptWindow.CodeEditor;
                WindowManager.SelectedControl = ed;
                ed.GoToLine(5);
                ed.InsertTextAtCaret("  SendTeam(\"");
                ed.TriggerAutocomplete(manual: true);
                waitFrames = 4;
                break;
            }

            case "lua_open_examples":
                windowController.LuaScriptWindow.ExamplesWindow.Open(
                    () => TILuaAnalyzer.ExtractTopLevelFunctionNames(windowController.LuaScriptWindow.CodeEditor.GetText()));
                waitFrames = 4;
                break;

            case "lua_close_examples":
                windowController.LuaScriptWindow.ExamplesWindow.Hide();
                waitFrames = 2;
                break;

            case "lua_5000_lines":
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 1; i <= 5000; i++)
                    sb.AppendLine($"local v{i} = {i} -- line {i}");
                sb.AppendLine("function Start() Message(\"5000 lines ok\") end");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                windowController.LuaScriptWindow.CodeEditor.SetText(sb.ToString(), clearUndo: true);
                windowController.LuaScriptWindow.CodeEditor.GoToLine(4990);
                windowController.LuaScriptWindow.RunAnalysisNow();
                sw.Stop();
                Logger.Log($"TIUiTestRunner: lua_5000_lines completed in {sw.ElapsedMilliseconds} ms");
                waitFrames = 4;
                break;
            }

            case "test_pick":
                windowController.LuaScriptWindow.TestPick();
                Logger.Log("test_pick passed");
                break;

            case "test_repairs":
                map.AutoSave(Path.Combine(arg, "before-repairs.map"));
                foreach (var row in TIMapProblems.List(map).ToList())
                    if (row.Object != null) TIMapProblems.AcceptMove(row.Object);
                TIMapProblems.RemoveEmpty(map, map.AITriggerTypes);
                map.AutoSave(Path.Combine(arg, "after-repairs.map"));
                Logger.Log($"Remaining repairs: {TIMapProblems.List(map).Count()}");
                break;

            case "lua_fuzz":
            {
                int steps = int.TryParse(arg, out int n) ? n : 220;
                var ed = windowController.LuaScriptWindow.CodeEditor;
                WindowManager.SelectedControl = ed;
                var rng = new Random(20261226);
                char[] chars = "abcXYZ0123456789 _()\"':.,;=~+-äöüé中文".ToCharArray();
                Microsoft.Xna.Framework.Input.Keys[] navKeys =
                {
                    Microsoft.Xna.Framework.Input.Keys.Left,
                    Microsoft.Xna.Framework.Input.Keys.Right,
                    Microsoft.Xna.Framework.Input.Keys.Up,
                    Microsoft.Xna.Framework.Input.Keys.Down,
                    Microsoft.Xna.Framework.Input.Keys.Home,
                    Microsoft.Xna.Framework.Input.Keys.End,
                    Microsoft.Xna.Framework.Input.Keys.PageUp,
                    Microsoft.Xna.Framework.Input.Keys.PageDown,
                    Microsoft.Xna.Framework.Input.Keys.Enter,
                    Microsoft.Xna.Framework.Input.Keys.Tab,
                    Microsoft.Xna.Framework.Input.Keys.Back,
                    Microsoft.Xna.Framework.Input.Keys.Delete,
                    Microsoft.Xna.Framework.Input.Keys.Escape
                };

                for (int i = 0; i < steps; i++)
                {
                    int action = rng.Next(100);
                    if (action < 45)
                    {
                        ed.SimulateTextChar(chars[rng.Next(chars.Length)]);
                    }
                    else if (action < 75)
                    {
                        var k = navKeys[rng.Next(navKeys.Length)];
                        bool shift = rng.Next(4) == 0;
                        bool ctrl = (k == Microsoft.Xna.Framework.Input.Keys.Left || k == Microsoft.Xna.Framework.Input.Keys.Right) && rng.Next(3) == 0;
                        ed.SimulateKey(k, ctrl: ctrl, shift: shift);
                    }
                    else if (action < 85)
                    {
                        int shortcut = rng.Next(4);
                        if (shortcut == 0) ed.SimulateKey(Microsoft.Xna.Framework.Input.Keys.Z, ctrl: true);
                        else if (shortcut == 1) ed.SimulateKey(Microsoft.Xna.Framework.Input.Keys.Y, ctrl: true);
                        else if (shortcut == 2) ed.SimulateKey(Microsoft.Xna.Framework.Input.Keys.A, ctrl: true);
                        else ed.SimulateKey(Microsoft.Xna.Framework.Input.Keys.Space, ctrl: true);
                    }
                    else
                    {
                        int x = rng.Next(0, Math.Max(10, ed.Width));
                        int y = rng.Next(0, Math.Max(10, ed.Height));
                        ed.SimulateClick(x, y);
                    }
                }
                windowController.LuaScriptWindow.RunAnalysisNow();
                Logger.Log($"TIUiTestRunner: lua_fuzz completed {steps} random inputs cleanly (lines={ed.LineCount})");
                waitFrames = 3;
                break;
            }

            case "inject_action708":
            {
                var house = map.GetHouseTypes().FirstOrDefault();
                string script = "function InvasionNW()\n  Message(\"NW\")\nend\n\nfunction InvasionNE()\n  Message(\"NE\")\nend";
                TILuaScriptStorage.WriteToMap(map, script, out _);

                var luaTrig = new Trigger("01999708") { Name = "Call Lua Invasion (708)", HouseType = house };
                var ev = new TriggerCondition { ConditionIndex = 13 }; ev.Parameters[1] = "10";
                luaTrig.Conditions.Add(ev);
                var act708 = new TriggerAction { ActionIndex = 708 };
                act708.Parameters[1] = "InvasionNW";
                luaTrig.Actions.Add(act708);
                map.AddTrigger(luaTrig);
                map.AddTag(new Tag { ID = "02999708", Name = luaTrig.Name + " (tag)", Trigger = luaTrig, Repeating = 0 });
                tw.Open();
                tw.SelectTrigger(luaTrig, reveal: true);
                waitFrames = 3;
                break;
            }

            case "wait_file":
                waitingForSignalFile = arg;
                break;

            case "write_triggers_coords":
            {
                var lb = tw.FindChild<EditorListBox>("lbTriggers");
                var wp = lb.GetWindowPoint();
                var linesOut = new List<string>
                {
                    $"RECT {wp.X} {wp.Y} {lb.Width} {lb.Height} {lb.LineHeight}"
                };
                for (int i = 0; i < Math.Min(12, lb.Items.Count); i++)
                {
                    int rowY = wp.Y + i * lb.LineHeight + lb.LineHeight / 2;
                    linesOut.Add($"ROW {i} {wp.X + lb.Width / 2} {rowY} {lb.Items[i].Text}");
                }
                File.WriteAllLines(arg, linesOut);
                waitFrames = 2;
                break;
            }

            case "triggers_rclick_row":
            {
                var lb = tw.FindChild<EditorListBox>("lbTriggers");
                if (int.TryParse(arg, out int rowIdx) && rowIdx >= 0 && rowIdx < lb.Items.Count)
                {
                    var wp = lb.GetWindowPoint();
                    var pt = new Point(wp.X + lb.Width / 2, wp.Y + (rowIdx - lb.TopIndex) * lb.LineHeight + lb.LineHeight / 2);
                    SetCursorState(pt, leftDown: false);
                    lb.OnMouseOnControl();
                    lb.OnRightClick(new InputEventArgs());
                }
                waitFrames = 4;
                break;
            }

            case "triggers_close_menus":
            {
                foreach (var name in new[] { "triggerContextMenu", "tiFolderContextMenu", "tiMoveFolderContextMenu" })
                {
                    var m = tw.FindChild<TSMapEditor.UI.EditorContextMenu>(name, optional: true);
                    m?.Disable();
                }
                waitFrames = 2;
                break;
            }

            case "triggers_drag_row":
            {
                var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var lb = tw.FindChild<EditorListBox>("lbTriggers");
                if (parts.Length == 2 && int.TryParse(parts[0], out int fromIdx) && int.TryParse(parts[1], out int toIdx) &&
                    fromIdx >= 0 && fromIdx < lb.Items.Count && toIdx >= 0 && toIdx < lb.Items.Count)
                {
                    var wp = lb.GetWindowPoint();
                    var fromPt = new Point(wp.X + lb.Width / 2, wp.Y + (fromIdx - lb.TopIndex) * lb.LineHeight + lb.LineHeight / 2);
                    var toPt = new Point(wp.X + lb.Width / 2, wp.Y + (toIdx - lb.TopIndex) * lb.LineHeight + lb.LineHeight / 2);

                    SetCursorState(fromPt, leftDown: true);
                    lb.OnMouseOnControl();
                    lb.OnMouseLeftDown(new InputEventArgs());

                    for (int step = 1; step <= 6; step++)
                    {
                        var midPt = new Point(fromPt.X, fromPt.Y + (toPt.Y - fromPt.Y) * step / 6);
                        SetCursorState(midPt, leftDown: true);
                        lb.OnMouseOnControl();
                        lb.OnMouseMove();
                    }

                    SetCursorState(toPt, leftDown: false);
                    lb.OnMouseOnControl();
                    lb.OnLeftClick(new InputEventArgs());
                }
                waitFrames = 4;
                break;
            }

            case "exit":
                WindowManager.Game.Exit();
                break;
        }
    }

    private void SetCursorState(Point location, bool leftDown)
    {
        var cursor = WindowManager.Cursor;
        cursor.Location = location;

        var ms = new Microsoft.Xna.Framework.Input.MouseState(
            location.X,
            location.Y,
            0,
            leftDown ? Microsoft.Xna.Framework.Input.ButtonState.Pressed : Microsoft.Xna.Framework.Input.ButtonState.Released,
            Microsoft.Xna.Framework.Input.ButtonState.Released,
            Microsoft.Xna.Framework.Input.ButtonState.Released,
            Microsoft.Xna.Framework.Input.ButtonState.Released,
            Microsoft.Xna.Framework.Input.ButtonState.Released);

        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var downButtonsField = cursor.GetType().GetField("<DownButtons>k__BackingField", flags);
        if (downButtonsField != null)
        {
            var enumType = downButtonsField.FieldType;
            object val = leftDown ? Enum.Parse(enumType, "Left") : Enum.ToObject(enumType, 0);
            downButtonsField.SetValue(cursor, val);
        }

        foreach (var field in cursor.GetType().GetFields(flags))
        {
            if (field.FieldType == typeof(Microsoft.Xna.Framework.Input.MouseState))
                field.SetValue(cursor, ms);
        }

        var prop = cursor.GetType().GetProperty("LeftDown", flags);
        if (prop != null && prop.CanWrite)
            prop.SetValue(cursor, leftDown);
        else
        {
            var field = cursor.GetType().GetField("<LeftDown>k__BackingField", flags)
                ?? cursor.GetType().GetField("leftDown", flags);
            field?.SetValue(cursor, leftDown);
        }
    }
}
