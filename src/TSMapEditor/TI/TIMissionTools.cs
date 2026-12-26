using MapEditorLibrary;
using MapEditorLibrary.Models;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Linq;
using TSMapEditor.UI.Controls;

namespace TSMapEditor.UI.Windows;

public partial class TriggersWindow
{
    private WaveWindow waveWindow;

#if TI_UI_TESTS
    internal void TestWaveOpen() => TI_AddWave();
    internal void TestWaveAdd() => waveWindow.Confirm();
    internal void TestRescue()
    {
        BtnNewTrigger_LeftClick(this, EventArgs.Empty);
        TI_Rescue();
        if (editedTrigger.Conditions.Count != 1 || editedTrigger.Actions.Count != 1)
            throw new InvalidOperationException("Convoy setup failed");
    }
#endif

    private void TI_InitializeMissionTools()
    {
        if (map.EditorConfig.TriggerActionTypes.TryGetValue(706, out var wave) &&
            wave.Name?.StartsWith("Send Team Every", StringComparison.OrdinalIgnoreCase) == true)
        {
            waveWindow = new WaveWindow(WindowManager, map);
            DarkeningPanel.InitializeAndAddToParentControlWithChild(WindowManager, Parent, waveWindow);
            TI_AddTool("Add attack wave...", TI_AddWave);
        }
        if (map.EditorConfig.TriggerEventTypes.TryGetValue(700, out var near) &&
            near.Name?.StartsWith("Unit Comes Near Attached", StringComparison.OrdinalIgnoreCase) == true &&
            map.EditorConfig.TriggerActionTypes.ContainsKey(14))
            TI_AddTool("Set up convoy rescue", TI_Rescue);
    }

    private void TI_AddTool(string title, Action action)
    {
        triggerContextMenu.AddItem(title, action, null, () => editedTrigger != null);
        ddActions.AddItem(new XNADropDownItem { Text = title, Tag = action });
    }

    private void TI_AddWave()
    {
        var trigger = editedTrigger;
        if (trigger == null) return;
        waveWindow.Open(action =>
        {
            if (editedTrigger != trigger || !map.Triggers.Contains(trigger)) return;
            trigger.Actions.Add(action);
            TI_InvalidateSearchCache(trigger);
            EditTrigger(trigger);
            lbActions.SelectedIndex = trigger.Actions.Count - 1;
        });
    }

    private void TI_Rescue()
    {
        var trigger = editedTrigger;
        if (trigger == null) return;
        if (trigger.Conditions.Count != 0 || trigger.Actions.Count != 0 ||
            !map.Tags.Any(tag => tag.Trigger == trigger && tag.Repeating == 0))
        {
            EditorMessageBox.Show(WindowManager, "Convoy rescue", "Start with a new empty trigger and a one-time tag.", MessageBoxButtons.OK);
            return;
        }

        var near = new TriggerCondition(map.EditorConfig.TriggerEventTypes[700]);
        SetTriggerEventHardcodedParameters(near);
        near.Parameters[1] = "-4";
        near.Parameters[2] = "5";
        var join = CreateTriggerAction(map.EditorConfig.TriggerActionTypes[14]);
        join.Parameters[1] = "8997";
        trigger.Conditions.Add(near);
        trigger.Actions.Add(join);
        TI_InvalidateSearchCache(trigger);
        EditTrigger(trigger);
        lbEvents.SelectedIndex = 0;
        EditorMessageBox.Show(WindowManager, "Convoy rescue",
            "The first human player within 5 cells gets the convoy. Edit the distance in the event.\r\n" +
            "Use Attach to Objects on the convoy units. Check existing tags before replacing them.", MessageBoxButtons.OK);
    }

    private sealed class WaveWindow : EditorWindow
    {
        private readonly Map map;
        private EditorListBox teams;
        private EditorTextBox filter, seconds, count;
        private XNADropDown timing, source, waypoint;
        private XNALabel status;
        private Action<TriggerAction> apply;

        public WaveWindow(WindowManager manager, Map map) : base(manager) => this.map = map;

        public override void Initialize()
        {
            Width = 640;
            Height = 384;
            AllowDragging = false;
            XNALabel Label(int x, int y, string text)
            {
                var label = new XNALabel(WindowManager) { X = x, Y = y, Text = text };
                AddChild(label);
                return label;
            }
            EditorTextBox Field(int x, int y, int width, string text)
            {
                var field = new EditorTextBox(WindowManager) { X = x, Y = y, Width = width };
                AddChild(field);
                field.Text = text;
                return field;
            }
            XNADropDown Choices(int y, params string[] values)
            {
                var box = new XNADropDown(WindowManager) { X = 324, Y = y, Width = 300, Height = Constants.UITextBoxHeight };
                AddChild(box);
                foreach (var value in values) box.AddItem(value);
                if (values.Length > 0) box.SelectedIndex = 0;
                return box;
            }
            Label(16, 12, "Add attack wave");
            Label(16, 46, "Find a team");
            filter = Field(16, 68, 290, "");
            teams = new EditorListBox(WindowManager) { X = 16, Y = 100, Width = 290, Height = 188, AllowMultiLineItems = false };
            AddChild(teams);
            filter.TextChanged += (_, _) => FillTeams();
            Label(324, 46, "Seconds");
            Label(445, 46, "Waves (0 = unlimited)");
            seconds = Field(324, 68, 104, "60");
            count = Field(445, 68, 179, "0");
            Label(324, 110, "Timing");
            timing = Choices(132, "Fixed interval", "Random interval", "Fixed after last team is gone", "Random after last team is gone");
            Label(324, 174, "Send from");
            source = Choices(196, "Waypoint", "Map edge", "Base production");
            Label(324, 238, "Waypoint");
            waypoint = Choices(260);
            source.SelectedIndexChanged += (_, _) => waypoint.Enabled = source.SelectedIndex == 0;
            status = Label(16, 302, "Choose a team. The first wave waits for the interval.");
            var add = new EditorButton(WindowManager) { X = 396, Y = 340, Width = 116, Text = "Add wave" };
            var close = new EditorButton(WindowManager) { X = 522, Y = 340, Width = 102, Text = "Cancel" };
            add.LeftClick += (_, _) => Confirm();
            close.LeftClick += (_, _) => Hide();
            AddChild(add);
            AddChild(close);
            base.Initialize();
        }

        private void FillTeams()
        {
            teams.Clear();
            foreach (var team in map.TeamTypes.OrderBy(t => t.Name))
            {
                string name = $"{team.Name} ({team.ININame})";
                if (name.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    teams.AddItem(new XNAListBoxItem { Text = name, Tag = team });
            }
            if (teams.Items.Count > 0) teams.SelectedIndex = 0;
        }

        public void Open(Action<TriggerAction> callback)
        {
            apply = callback;
            filter.Text = "";
            FillTeams();
            waypoint.Items.Clear();
            foreach (var wp in map.Waypoints.OrderBy(w => w.Identifier))
            {
                string code = Helpers.WaypointNumberToAlphabeticalString(wp.Identifier);
                waypoint.AddItem(new XNADropDownItem { Text = $"{wp.Identifier} ({code})    {wp.Position.X}, {wp.Position.Y}", Tag = code });
            }
            waypoint.SelectedIndex = waypoint.Items.Count == 0 ? -1 : 0;
            source.SelectedIndex = waypoint.Items.Count == 0 ? 1 : 0;
            status.Text = "Choose a team. The first wave waits for the interval.";
            CenterOnParent();
            Show();
            WindowManager.SelectedControl = filter;
        }

        public void Confirm()
        {
            if (teams.SelectedItem?.Tag is not TeamType team || !map.TeamTypes.Contains(team))
                status.Text = "Select a map team or create one in Team Types first.";
            else if (!int.TryParse(seconds.Text, out int delay) || delay < 1 || delay > 86400)
                status.Text = "Enter a delay from 1 to 86400 seconds.";
            else if (!int.TryParse(count.Text, out int waves) || waves < 0 || waves > 32767)
                status.Text = "Enter 0 to 32767 waves.";
            else if (source.SelectedIndex == 0 && waypoint.SelectedItem == null)
                status.Text = "Create a waypoint or choose another source.";
            else
            {
                var action = new TriggerAction { ActionIndex = 706 };
                string[] fields = { "1", team.ININame, delay.ToString(), timing.SelectedIndex.ToString(),
                    source.SelectedIndex.ToString(), waves.ToString(), source.SelectedIndex == 0 ? (string)waypoint.SelectedItem.Tag : "A" };
                fields.CopyTo(action.Parameters, 0);
                Hide();
                apply(action);
            }
        }
    }
}
