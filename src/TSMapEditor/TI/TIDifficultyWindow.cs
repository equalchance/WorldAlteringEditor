using MapEditorLibrary.Models;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.Linq;
using TSMapEditor.UI.Controls;
using TSMapEditor.UI.Windows;

namespace TSMapEditor.TI;

public sealed class TIDifficultyWindow : EditorWindow
{
    private const int PageSize = 10;
    private readonly Map map;
    private readonly TriggersWindow triggers;
    private readonly Dictionary<Trigger, (int Original, int Edited)> edits = new();
    private readonly Trigger[] shown = new Trigger[PageSize];
    private readonly XNALabel[] titles = new XNALabel[PageSize];
    private readonly XNACheckBox[,] flags = new XNACheckBox[PageSize, 3];
    private EditorTextBox search;
    private XNALabel status;
    private int page;
    private bool refreshing;

    public TIDifficultyWindow(WindowManager manager, Map map, TriggersWindow triggers) : base(manager)
    {
        this.map = map;
        this.triggers = triggers;
    }

    public override void Initialize()
    {
        Name = nameof(TIDifficultyWindow);
        Width = 660;
        Height = 426;
        AllowDragging = false;
        XNALabel Label(int x, int y, string text)
        {
            var label = new XNALabel(WindowManager) { X = x, Y = y, Text = text };
            AddChild(label);
            return label;
        }
        Label(16, 12, "Trigger difficulty");
        Label(16, 46, "Find by name or ID");
        search = new EditorTextBox(WindowManager) { X = 164, Y = 42, Width = 254 };
        AddChild(search);
        Label(16, 82, "Trigger");
        Label(423, 82, "Easy");
        Label(494, 82, "Normal");
        Label(584, 82, "Hard");
        for (int i = 0; i < PageSize; i++)
        {
            int row = i;
            titles[i] = Label(16, 108 + i * 26, " ");
            for (int j = 0; j < 3; j++)
            {
                var box = new XNACheckBox(WindowManager) { X = 430 + j * 80, Y = 108 + i * 26, Text = "" };
                AddChild(box);
                flags[i, j] = box;
                box.CheckedChanged += (_, _) => Change(row);
            }
        }
        status = Label(16, 364, " ");
        void Button(string text, int x, Action click)
        {
            var button = new EditorButton(WindowManager) { X = x, Y = 390, Width = 100, Text = text };
            AddChild(button);
            button.LeftClick += (_, _) => click();
        }
        Button("Previous", 16, () => { page--; RefreshRows(); });
        Button("Next", 124, () => { page++; RefreshRows(); });
        Button("Apply", 436, Apply);
        Button("Cancel", 544, Cancel);
        search.TextChanged += (_, _) => { page = 0; RefreshRows(); };
        base.Initialize();
        CenterOnParent();
    }

    private static int Read(Trigger t) => (t.Easy ? 1 : 0) | (t.Normal ? 2 : 0) | (t.Hard ? 4 : 0);

    public void Open()
    {
        if (!Visible)
        {
            edits.Clear();
            page = 0;
            search.Text = "";
        }
        RefreshRows();
        Show();
        WindowManager.SelectedControl = search;
    }

    private void Cancel()
    {
        edits.Clear();
        Hide();
    }

    private void Change(int row)
    {
        if (refreshing || shown[row] == null) return;
        var t = shown[row];
        int original = edits.TryGetValue(t, out var edit) ? edit.Original : Read(t);
        int value = 0;
        for (int j = 0; j < 3; j++)
            if (flags[row, j].Checked) value |= 1 << j;
        if (value == original) edits.Remove(t);
        else edits[t] = (original, value);
        UpdateStatus();
    }

    private int pages;
    private void UpdateStatus() =>
        status.Text = $"Page {page + 1} of {pages}     {edits.Count} changed     Clearing all three turns a trigger off on every difficulty.";

    private void RefreshRows()
    {
        refreshing = true;
        string query = search.Text.Trim();
        var rows = map.Triggers.Where(t => $"{t.Name} {t.ID}".Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name).ToArray();
        pages = Math.Max(1, (rows.Length + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        for (int i = 0; i < PageSize; i++)
        {
            var t = shown[i] = rows.ElementAtOrDefault(page * PageSize + i);
            string name = t?.Name ?? "";
            titles[i].Text = t == null ? " " : $"{(name.Length > 30 ? name[..29] + "..." : name)} ({t.ID})";
            int value = t == null ? 0 : edits.TryGetValue(t, out var change) ? change.Edited : Read(t);
            for (int j = 0; j < 3; j++)
            {
                var box = flags[i, j];
                box.Visible = box.Enabled = t != null;
                box.Checked = (value & (1 << j)) != 0;
            }
        }
        refreshing = false;
        UpdateStatus();
    }

#if TI_UI_TESTS
    internal void TestDifficulty()
    {
        search.Text = "01000211";
        var trigger = shown[0];
        if (trigger?.ID != "01000211") throw new InvalidOperationException("Filter failed");
        int initial = Read(trigger);
        flags[0, 0].Checked = !flags[0, 0].Checked;
        search.Text = "no such trigger";
        if (Read(trigger) != initial) throw new InvalidOperationException("Difficulty changed before Apply");
        Cancel();
        Open();
        search.Text = "01000211";
        if (flags[0, 0].Checked != trigger.Easy) throw new InvalidOperationException("Cancel failed");
        flags[0, 0].Checked = !flags[0, 0].Checked;
        search.Text = "no such trigger";
        Apply();
        if (Read(trigger) != (initial ^ 1)) throw new InvalidOperationException("Difficulty apply failed");
    }
#endif

    private void Apply()
    {
        if (edits.Any(pair => !map.Triggers.Contains(pair.Key) || Read(pair.Key) != pair.Value.Original))
        {
            status.Text = "A trigger changed elsewhere. Cancel and reopen to review the new values.";
            return;
        }
        foreach (var (t, edit) in edits)
        {
            t.Easy = (edit.Edited & 1) != 0;
            t.Normal = (edit.Edited & 2) != 0;
            t.Hard = (edit.Edited & 4) != 0;
        }
        edits.Clear();
        Hide();
        if (triggers.Visible) triggers.TI_RefreshFromExternalMetadataChange();
    }
}
