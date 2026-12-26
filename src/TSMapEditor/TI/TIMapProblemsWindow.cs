using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Linq;
using TSMapEditor.UI;
using TSMapEditor.UI.Controls;
using TSMapEditor.UI.Windows;
using MessageBoxButtons = TSMapEditor.UI.Windows.MessageBoxButtons;

namespace TSMapEditor.TI;

public sealed class TIMapProblemsWindow : EditorWindow
{
    private readonly Map map;
    private readonly WindowController windows;
    private readonly ICursorActionTarget target;
    private EditorTextBox filter;
    private EditorListBox list;
    private XNALabel summary;

    public TIMapProblemsWindow(WindowManager manager, Map map, WindowController windows, ICursorActionTarget target) : base(manager)
    {
        this.map = map;
        this.windows = windows;
        this.target = target;
    }

    public override void Initialize()
    {
        Name = nameof(TIMapProblemsWindow);
        Width = Math.Min(740, WindowManager.RenderResolutionX - 20);
        Height = Math.Min(440, WindowManager.RenderResolutionY - 48);
        AllowDragging = false;
        summary = new XNALabel(WindowManager) { X = 12, Y = 10, Text = "Map problems" };
        AddChild(summary);
        AddChild(new XNALabel(WindowManager) { Text = "Search", X = 12, Y = 42 });
        filter = new EditorTextBox(WindowManager) { X = 80, Y = 38, Width = Width - 92 };
        AddChild(filter);
        list = new EditorListBox(WindowManager) { X = 12, Y = 70, Width = Width - 24, Height = Height - 150, AllowMultiLineItems = false };
        AddChild(list);
        filter.TextChanged += (_, _) => RefreshRows();
        AddChild(new XNALabel(WindowManager) { X = 12, Y = Height - 72, Text = "Moves are previews until accepted. Edit a missing team or remove empty triggers." });
        void Button(string text, int x, int width, Action action)
        {
            var button = new EditorButton(WindowManager) { Text = text, X = x, Y = Height - 40, Width = width };
            button.LeftClick += (_, _) => action();
            AddChild(button);
        }
        Button("Go to", 12, 84, GoTo);
        Button("Fix selected", 102, 128, () => Fix(false));
        Button("Fix all shown...", 236, 150, () => Fix(true));
        Button("Close", Width - 100, 88, Hide);
        base.Initialize();
        CenterOnParent();
    }

    public void Open()
    {
        RefreshRows();
        Show();
    }

    private TIMapProblem[] Shown() => TIMapProblems.List(map)
        .Where(p => p.Text.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

    private void RefreshRows()
    {
        list.Clear();
        var rows = Shown();
        foreach (var row in rows) list.AddItem(new XNAListBoxItem { Text = row.Text, Tag = row });
        if (rows.Length > 0) list.SelectedIndex = 0;
        summary.Text = $"Map problems   {rows.Length} shown";
    }

    private void GoTo()
    {
        if (list.SelectedItem?.Tag is not TIMapProblem row) return;
        Hide();
        if (row.Trigger != null)
        {
            windows.AITriggersWindow.Open();
            windows.AITriggersWindow.SelectAITrigger(row.Trigger, reveal: true);
        }
        else if (row.MissionTrigger != null)
        {
            windows.TriggersWindow.Open();
            windows.TriggersWindow.SelectTrigger(row.MissionTrigger, reveal: true);
        }
        else target.Camera.CenterOnCell(row.Object.Position);
    }

    private void Fix(bool all)
    {
        if (list.SelectedItem?.Tag is not TIMapProblem selected) return;
        var rows = all ? Shown() : new[] { selected };
        var empty = rows.Where(p => p.Empty).Select(p => p.Trigger).ToList();
        var moves = rows.Where(p => p.Object != null).Select(p => p.Object).ToList();
        if (empty.Count + moves.Count == 0) { GoTo(); return; }
        var prompt = EditorMessageBox.Show(WindowManager, "Confirm map repairs",
            $"Remove {empty.Count} empty AI triggers and accept {moves.Count} preview moves?\r\n" +
            "Missing teams and waypoints stay for manual repair. This cannot be undone in the editor.",
            MessageBoxButtons.YesNo);
        prompt.YesClickedAction = _ =>
        {
            TIMapProblems.RemoveEmpty(map, empty);
            foreach (var obj in moves) TIMapProblems.AcceptMove(obj);
            RefreshRows();
        };
    }
}
