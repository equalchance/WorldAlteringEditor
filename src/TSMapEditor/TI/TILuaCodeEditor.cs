using MapEditorLibrary;
using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Rampastring.XNAUI;
using Rampastring.XNAUI.Input;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TextCopy;
using TSMapEditor.UI;

namespace TSMapEditor.TI;

/// <summary>
/// Full-featured monospaced Lua code editor control styled for WAE:
/// line numbers, syntax colors, selection, clipboard, undo/redo, auto-indent,
/// Tab/Shift+Tab, scrollbars, diagnostic highlights, call hints, and autocomplete popup.
/// </summary>
public sealed class TILuaCodeEditor : XNAControl
{
    private const int TabSpaces = 2;
    private const int PaddingTop = 4;
    private const int PaddingLeft = 6;
    private const int ScrollBarSize = 16;
    private const int MaxUndoSteps = 200;
    private const int AutocompleteMaxVisible = 8;
    private const int AutocompleteRowHeight = 20;

    private sealed class UndoSnapshot
    {
        public string Text { get; init; }
        public int CaretLine { get; init; }
        public int CaretCol { get; init; }
        public int AnchorLine { get; init; }
        public int AnchorCol { get; init; }
        public bool Coalesceable { get; init; }
    }

    private readonly Map map;
    private readonly List<string> lines = new() { string.Empty };
    private readonly TILuaSyntaxHighlighter highlighter = new();
    private readonly Stack<UndoSnapshot> undoStack = new();
    private readonly Stack<UndoSnapshot> redoStack = new();
    private readonly Dictionary<int, TILuaDiagnosticSeverity> lineSeverities = new();

    private TILuaFunctionCatalog catalog = TILuaFunctionCatalog.Empty;
    private IReadOnlyList<string> ownFunctions = Array.Empty<string>();

    private int caretLine;
    private int caretCol;
    private int anchorLine;
    private int anchorCol;
    private int desiredPixelX = -1;

    private bool isMouseSelecting;
    private double lastClickTime;
    private Point lastClickPos;
    private int clickStreak;

    private double caretBlinkTimer;
    private bool caretVisible = true;
    private bool isUndoRedoApplying;

    private int fontIndex;
    private int lineHeight = 18;
    private float approxCharWidth = 8f;
    private int gutterWidth = 44;
    private int maxLinePixelWidth = 600;

    private XNAScrollBar vScrollBar;
    private XNAHorizontalScrollBar hScrollBar;

    // Autocomplete state
    private bool completionOpen;
    private readonly List<TILuaCompletionItem> completionItems = new();
    private int completionSelectedIndex;
    private int completionTopIndex;
    private int completionReplaceStartCol;
    private int completionReplaceEndCol;
    private Rectangle completionPopupRect;
    private bool completionTriggeredManually;

    // Search highlight
    private string searchTerm = string.Empty;

    public event EventHandler TextChanged;
    public event EventHandler CaretMoved;
    public event EventHandler SaveRequested;
    public event EventHandler FindRequested;
    public event EventHandler GoToLineRequested;

    public TILuaCodeEditor(WindowManager windowManager, Map map) : base(windowManager)
    {
        this.map = map;
        DrawMode = ControlDrawMode.UNIQUE_RENDER_TARGET;
    }

    public int CaretLine => caretLine;
    public int CaretCol => caretCol;
    public int LineCount => lines.Count;
    public bool IsAutocompleteOpen => completionOpen;
    public int FontIndex => fontIndex;

    public override void Initialize()
    {
        base.Initialize();

        fontIndex = Renderer.GetFontList().Count > 4 ? 4 : 0;
        var sampleSize = Renderer.GetTextDimensions("M", fontIndex);
        approxCharWidth = Math.Max(6f, sampleSize.X);
        lineHeight = Math.Max(16, (int)Math.Ceiling(sampleSize.Y) + 3);

        vScrollBar = new XNAScrollBar(WindowManager)
        {
            Name = Name + "_VScroll",
            ScrollStep = lineHeight * 3
        };
        vScrollBar.Scrolled += (s, e) => WindowManager.PowerSaveManager?.RequestRedraw();
        AddChild(vScrollBar);

        hScrollBar = new XNAHorizontalScrollBar(WindowManager)
        {
            Name = Name + "_HScroll",
            ScrollStep = (int)(approxCharWidth * 4)
        };
        hScrollBar.Scrolled += (s, e) => WindowManager.PowerSaveManager?.RequestRedraw();
        AddChild(hScrollBar);

        LayoutScrollBars();
        Keyboard.OnKeyDown += Keyboard_OnKeyDown;
        WindowManager.Game.Window.TextInput += Window_TextInput;
        ClientRectangleUpdated += (s, e) => LayoutScrollBars();
    }

    public override void Kill()
    {
        Keyboard.OnKeyDown -= Keyboard_OnKeyDown;
        if (WindowManager?.Game?.Window != null)
            WindowManager.Game.Window.TextInput -= Window_TextInput;
        base.Kill();
    }

    public void SetCatalog(TILuaFunctionCatalog functionCatalog)
    {
        catalog = functionCatalog ?? TILuaFunctionCatalog.Empty;
        highlighter.LoadCatalog(catalog);
    }

    public void SetAnalysisMetadata(IEnumerable<string> definedFunctions, IEnumerable<TILuaDiagnostic> diagnostics)
    {
        var fnList = definedFunctions?.Distinct(StringComparer.Ordinal).ToList() ?? new List<string>();
        ownFunctions = fnList;
        highlighter.SetOwnFunctions(fnList);

        lineSeverities.Clear();
        if (diagnostics != null)
        {
            foreach (var d in diagnostics)
            {
                int idx = d.Line - 1;
                if (idx < 0 || idx >= lines.Count)
                    continue;
                if (!lineSeverities.TryGetValue(idx, out var existing) || d.Severity < existing)
                    lineSeverities[idx] = d.Severity;
            }
        }
    }

    public void SetSearchTerm(string term)
    {
        searchTerm = term ?? string.Empty;
    }

    public string GetText()
    {
        return string.Join("\n", lines);
    }

    public void SetText(string text, bool clearUndo = true)
    {
        string normalized = TILuaScriptStorage.NormalizeForEditor(text ?? string.Empty);
        lines.Clear();
        lines.AddRange(normalized.Split('\n'));
        if (lines.Count == 0)
            lines.Add(string.Empty);

        caretLine = 0;
        caretCol = 0;
        anchorLine = 0;
        anchorCol = 0;
        desiredPixelX = -1;
        CloseCompletion();

        if (clearUndo)
        {
            undoStack.Clear();
            redoStack.Clear();
        }

        highlighter.InvalidateFromLine(0);
        RecomputeMetrics();
        if (vScrollBar != null) vScrollBar.ViewTop = 0;
        if (hScrollBar != null) hScrollBar.ViewLeft = 0;
        RefreshScrollBars();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void InsertTextAtCaret(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        PushUndo(coalesceable: false);
        InsertTextInternal(TILuaScriptStorage.NormalizeForEditor(text));
        OnContentModified();
    }

    public void AppendBlockAtEnd(string codeBlock)
    {
        if (string.IsNullOrEmpty(codeBlock))
            return;

        PushUndo(coalesceable: false);
        string current = GetText();
        string block = TILuaScriptStorage.NormalizeForEditor(codeBlock).TrimEnd('\n');
        int jumpLine;

        if (string.IsNullOrWhiteSpace(current))
        {
            lines.Clear();
            lines.AddRange(block.Split('\n'));
            jumpLine = 0;
        }
        else
        {
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
                lines.RemoveAt(lines.Count - 1);
            lines.Add(string.Empty);
            jumpLine = lines.Count;
            lines.AddRange(block.Split('\n'));
        }

        highlighter.InvalidateFromLine(0);
        GoToLine(jumpLine + 1, selectLine: false);
        OnContentModified();
    }

    public void GoToLine(int oneBasedLine, bool selectLine = false)
    {
        int target = Math.Clamp(oneBasedLine - 1, 0, Math.Max(0, lines.Count - 1));
        caretLine = target;
        caretCol = 0;
        if (selectLine)
        {
            anchorLine = target;
            anchorCol = lines[target].Length;
        }
        else
        {
            anchorLine = target;
            anchorCol = 0;
        }
        desiredPixelX = -1;
        EnsureCaretVisible(centerVertically: true);
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public bool FindNext(string query, bool backwards = false)
    {
        if (string.IsNullOrEmpty(query) || lines.Count == 0)
            return false;

        searchTerm = query;
        int startLine = caretLine;
        int startCol = backwards ? Math.Max(0, Math.Min(caretCol, anchorCol) - 1) : Math.Max(caretCol, anchorCol);

        for (int step = 0; step <= lines.Count; step++)
        {
            int ln = backwards
                ? (startLine - step + lines.Count * 2) % lines.Count
                : (startLine + step) % lines.Count;

            string s = lines[ln];
            int idx;
            if (!backwards)
            {
                int from = (step == 0) ? Math.Min(startCol, s.Length) : 0;
                idx = s.IndexOf(query, from, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                int from = (step == 0) ? Math.Min(startCol, s.Length - 1) : s.Length - 1;
                idx = from >= 0 ? s.LastIndexOf(query, from, StringComparison.OrdinalIgnoreCase) : -1;
            }

            if (idx >= 0)
            {
                anchorLine = ln;
                anchorCol = idx;
                caretLine = ln;
                caretCol = idx + query.Length;
                desiredPixelX = -1;
                EnsureCaretVisible(centerVertically: true);
                CaretMoved?.Invoke(this, EventArgs.Empty);
                return true;
            }
        }

        return false;
    }

    public int CountMatches(string query)
    {
        if (string.IsNullOrEmpty(query))
            return 0;

        int total = 0;
        foreach (string s in lines)
        {
            int pos = 0;
            while (pos <= s.Length - query.Length)
            {
                int found = s.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                total++;
                pos = found + query.Length;
            }
        }
        return total;
    }

    public TILuaCallContext GetCaretCallContext()
    {
        return TILuaCompletionProvider.AnalyzeCaretContext(lines, caretLine, caretCol);
    }

    public bool HasSelection => caretLine != anchorLine || caretCol != anchorCol;

    public void TriggerAutocomplete(bool manual)
    {
        completionTriggeredManually = manual;
        var ctx = TILuaCompletionProvider.AnalyzeCaretContext(lines, caretLine, caretCol);

        bool shouldOpen = manual ||
            ctx.IsAfterColon ||
            !string.IsNullOrEmpty(ctx.DotOwnerName) ||
            ctx.IsInsideString ||
            ctx.IdentifierPrefix.Length >= 3;

        if (!shouldOpen)
        {
            CloseCompletion();
            return;
        }

        var items = TILuaCompletionProvider.GetCompletions(ctx, map, catalog, ownFunctions);
        if (items.Count == 0)
        {
            CloseCompletion();
            return;
        }

        // Don't pop up automatically if there is only one exact match already fully typed
        if (!manual && items.Count == 1 && !ctx.IsInsideString &&
            string.Equals(items[0].InsertText, ctx.IdentifierPrefix, StringComparison.Ordinal))
        {
            CloseCompletion();
            return;
        }

        completionItems.Clear();
        completionItems.AddRange(items);
        completionSelectedIndex = 0;
        completionTopIndex = 0;
        completionReplaceStartCol = ctx.ReplaceStartCol;
        completionReplaceEndCol = ctx.ReplaceEndCol;
        completionOpen = true;
        UpdateCompletionPopupRect();
    }

    public void CloseCompletion()
    {
        completionOpen = false;
        completionItems.Clear();
    }

    private void AcceptCompletion()
    {
        if (!completionOpen || completionSelectedIndex < 0 || completionSelectedIndex >= completionItems.Count)
            return;

        var item = completionItems[completionSelectedIndex];
        PushUndo(coalesceable: false);

        string line = lines[caretLine];
        int start = Math.Clamp(completionReplaceStartCol, 0, line.Length);
        int end = Math.Clamp(completionReplaceEndCol, start, line.Length);
        lines[caretLine] = line[..start] + item.InsertText + line[end..];
        caretCol = start + item.InsertText.Length;
        anchorLine = caretLine;
        anchorCol = caretCol;
        desiredPixelX = -1;

        CloseCompletion();
        highlighter.InvalidateFromLine(caretLine);
        OnContentModified();
    }

    private void LayoutScrollBars()
    {
        if (vScrollBar == null || hScrollBar == null)
            return;

        vScrollBar.X = Width - ScrollBarSize;
        vScrollBar.Y = 0;
        vScrollBar.Width = ScrollBarSize;
        vScrollBar.Height = Math.Max(32, Height - ScrollBarSize);

        hScrollBar.X = 0;
        hScrollBar.Y = Height - ScrollBarSize;
        hScrollBar.Width = Math.Max(32, Width - ScrollBarSize);
        hScrollBar.Height = ScrollBarSize;

        RefreshScrollBars();
    }

    private int ViewportWidth => Math.Max(20, Width - ScrollBarSize - gutterWidth - PaddingLeft);
    private int ViewportHeight => Math.Max(lineHeight, Height - ScrollBarSize - PaddingTop * 2);

    private void RecomputeMetrics()
    {
        int digits = Math.Max(3, lines.Count.ToString().Length);
        gutterWidth = (int)Math.Ceiling(approxCharWidth * (digits + 1)) + 16;

        // Fast approximate max line width (exact only for longer lines)
        int maxChars = 40;
        foreach (string s in lines)
        {
            if (s.Length > maxChars)
                maxChars = s.Length;
        }
        maxLinePixelWidth = (int)Math.Ceiling(maxChars * approxCharWidth) + 80;
    }

    private void RefreshScrollBars()
    {
        if (vScrollBar == null || hScrollBar == null)
            return;

        int contentH = Math.Max(ViewportHeight, lines.Count * lineHeight + PaddingTop * 2);
        vScrollBar.Length = contentH;
        vScrollBar.DisplayedPixelCount = Math.Max(1, Height - ScrollBarSize);
        vScrollBar.Refresh();

        int contentW = Math.Max(ViewportWidth, maxLinePixelWidth);
        hScrollBar.Length = contentW;
        hScrollBar.DisplayedPixelCount = Math.Max(1, ViewportWidth);
        hScrollBar.Refresh();
    }

    private void EnsureCaretVisible(bool centerVertically = false)
    {
        if (vScrollBar == null || hScrollBar == null)
            return;

        RefreshScrollBars();

        int caretY = PaddingTop + caretLine * lineHeight;
        int viewH = Math.Max(lineHeight, Height - ScrollBarSize);
        int maxViewTop = Math.Max(0, vScrollBar.Length - viewH);

        if (centerVertically)
        {
            vScrollBar.ViewTop = Math.Clamp(caretY - viewH / 2, 0, maxViewTop);
        }
        else
        {
            if (caretY < vScrollBar.ViewTop)
                vScrollBar.ViewTop = Math.Clamp(caretY, 0, maxViewTop);
            else if (caretY + lineHeight > vScrollBar.ViewTop + viewH)
                vScrollBar.ViewTop = Math.Clamp(caretY + lineHeight - viewH + PaddingTop, 0, maxViewTop);
        }
        vScrollBar.Refresh();

        float caretPx = MeasurePrefixWidth(lines[caretLine], caretCol);
        int viewW = ViewportWidth;
        int maxViewLeft = Math.Max(0, hScrollBar.Length - viewW);
        if (caretPx < hScrollBar.ViewLeft)
            hScrollBar.ViewLeft = Math.Clamp((int)caretPx - 20, 0, maxViewLeft);
        else if (caretPx + 12 > hScrollBar.ViewLeft + viewW)
            hScrollBar.ViewLeft = Math.Clamp((int)(caretPx - viewW + 40), 0, maxViewLeft);
        hScrollBar.Refresh();
    }

    private float MeasurePrefixWidth(string line, int col)
    {
        if (string.IsNullOrEmpty(line) || col <= 0)
            return 0f;

        col = Math.Min(col, line.Length);
        string sub = ExpandTabs(line[..col]);
        return MeasureSafe(sub);
    }

    private float MeasureSafe(string s)
    {
        if (string.IsNullOrEmpty(s))
            return 0f;
        try
        {
            return Renderer.GetTextDimensions(s, fontIndex).X;
        }
        catch
        {
            return s.Length * approxCharWidth;
        }
    }

    private static string ExpandTabs(string s)
    {
        if (string.IsNullOrEmpty(s) || !s.Contains('\t'))
            return s;
        return s.Replace("\t", "  ", StringComparison.Ordinal);
    }

    private (int Line, int Col) HitTestPoint(Point localPoint)
    {
        int viewTop = vScrollBar?.ViewTop ?? 0;
        int viewLeft = hScrollBar?.ViewLeft ?? 0;

        int ln = (localPoint.Y + viewTop - PaddingTop) / lineHeight;
        ln = Math.Clamp(ln, 0, Math.Max(0, lines.Count - 1));

        float targetX = Math.Max(0f, localPoint.X - gutterWidth - PaddingLeft + viewLeft);
        int col = FindColumnForPixelX(lines[ln], targetX);
        return (ln, col);
    }

    private int FindColumnForPixelX(string line, float targetX)
    {
        if (string.IsNullOrEmpty(line) || targetX <= 0f)
            return 0;

        // Binary search by measured prefix width (handles Unicode wide chars + monospace accurately)
        int lo = 0;
        int hi = line.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            float w = MeasurePrefixWidth(line, mid);
            if (w < targetX)
                lo = mid + 1;
            else
                hi = mid;
        }

        if (lo > 0)
        {
            float prevW = MeasurePrefixWidth(line, lo - 1);
            float currW = MeasurePrefixWidth(line, lo);
            if (targetX - prevW < currW - targetX)
                lo--;
        }

        return Math.Clamp(lo, 0, line.Length);
    }

    private (int StartLine, int StartCol, int EndLine, int EndCol) GetOrderedSelection()
    {
        if (anchorLine < caretLine || (anchorLine == caretLine && anchorCol <= caretCol))
            return (anchorLine, anchorCol, caretLine, caretCol);
        return (caretLine, caretCol, anchorLine, anchorCol);
    }

    public string GetSelectedText()
    {
        if (!HasSelection)
            return string.Empty;

        var (sl, sc, el, ec) = GetOrderedSelection();
        if (sl == el)
            return lines[sl][sc..ec];

        var sb = new StringBuilder();
        sb.Append(lines[sl][sc..]);
        for (int i = sl + 1; i < el; i++)
        {
            sb.Append('\n');
            sb.Append(lines[i]);
        }
        sb.Append('\n');
        sb.Append(lines[el][..ec]);
        return sb.ToString();
    }

    private void DeleteSelectionInternal()
    {
        if (!HasSelection)
            return;

        var (sl, sc, el, ec) = GetOrderedSelection();
        if (sl == el)
        {
            lines[sl] = lines[sl][..sc] + lines[sl][ec..];
        }
        else
        {
            string head = lines[sl][..sc];
            string tail = lines[el][ec..];
            lines[sl] = head + tail;
            lines.RemoveRange(sl + 1, el - sl);
        }

        caretLine = sl;
        caretCol = sc;
        anchorLine = sl;
        anchorCol = sc;
        desiredPixelX = -1;
        highlighter.InvalidateFromLine(sl);
    }

    private void InsertTextInternal(string text)
    {
        if (HasSelection)
            DeleteSelectionInternal();

        if (string.IsNullOrEmpty(text))
            return;

        int dirtyLine = caretLine;
        string[] parts = text.Split('\n');
        string current = lines[caretLine];
        string before = current[..caretCol];
        string after = current[caretCol..];

        if (parts.Length == 1)
        {
            lines[caretLine] = before + parts[0] + after;
            caretCol += parts[0].Length;
        }
        else
        {
            lines[caretLine] = before + parts[0];
            for (int i = 1; i < parts.Length - 1; i++)
                lines.Insert(caretLine + i, parts[i]);
            lines.Insert(caretLine + parts.Length - 1, parts[^1] + after);
            caretLine += parts.Length - 1;
            caretCol = parts[^1].Length;
        }

        anchorLine = caretLine;
        anchorCol = caretCol;
        desiredPixelX = -1;
        highlighter.InvalidateFromLine(dirtyLine);
    }

    private void PushUndo(bool coalesceable)
    {
        if (isUndoRedoApplying)
            return;

        if (coalesceable && undoStack.Count > 0 && undoStack.Peek().Coalesceable &&
            undoStack.Peek().CaretLine == caretLine && Math.Abs(undoStack.Peek().CaretCol - caretCol) <= 1)
        {
            redoStack.Clear();
            return;
        }

        undoStack.Push(new UndoSnapshot
        {
            Text = GetText(),
            CaretLine = caretLine,
            CaretCol = caretCol,
            AnchorLine = anchorLine,
            AnchorCol = anchorCol,
            Coalesceable = coalesceable
        });

        if (undoStack.Count > MaxUndoSteps)
        {
            var keep = undoStack.Take(MaxUndoSteps).Reverse().ToList();
            undoStack.Clear();
            foreach (var snap in keep) undoStack.Push(snap);
        }

        redoStack.Clear();
    }

    private void Undo()
    {
        if (undoStack.Count == 0)
            return;

        isUndoRedoApplying = true;
        try
        {
            redoStack.Push(new UndoSnapshot
            {
                Text = GetText(),
                CaretLine = caretLine,
                CaretCol = caretCol,
                AnchorLine = anchorLine,
                AnchorCol = anchorCol
            });

            var snap = undoStack.Pop();
            RestoreSnapshot(snap);
        }
        finally
        {
            isUndoRedoApplying = false;
        }
    }

    private void Redo()
    {
        if (redoStack.Count == 0)
            return;

        isUndoRedoApplying = true;
        try
        {
            undoStack.Push(new UndoSnapshot
            {
                Text = GetText(),
                CaretLine = caretLine,
                CaretCol = caretCol,
                AnchorLine = anchorLine,
                AnchorCol = anchorCol
            });

            var snap = redoStack.Pop();
            RestoreSnapshot(snap);
        }
        finally
        {
            isUndoRedoApplying = false;
        }
    }

    private void RestoreSnapshot(UndoSnapshot snap)
    {
        lines.Clear();
        lines.AddRange(snap.Text.Split('\n'));
        if (lines.Count == 0)
            lines.Add(string.Empty);

        caretLine = Math.Clamp(snap.CaretLine, 0, lines.Count - 1);
        caretCol = Math.Clamp(snap.CaretCol, 0, lines[caretLine].Length);
        anchorLine = Math.Clamp(snap.AnchorLine, 0, lines.Count - 1);
        anchorCol = Math.Clamp(snap.AnchorCol, 0, lines[anchorLine].Length);
        desiredPixelX = -1;
        CloseCompletion();
        highlighter.InvalidateFromLine(0);
        OnContentModified();
    }

    private void OnContentModified()
    {
        RecomputeMetrics();
        EnsureCaretVisible();
        ResetCaretBlink();
        TextChanged?.Invoke(this, EventArgs.Empty);
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    private void ResetCaretBlink()
    {
        caretBlinkTimer = 0;
        caretVisible = true;
    }

    private bool IsControlFocused => Visible && Enabled && WindowManager.SelectedControl == this;

    public override void Update(GameTime gameTime)
    {
        base.Update(gameTime);

        if (IsControlFocused)
        {
            caretBlinkTimer += gameTime.ElapsedGameTime.TotalSeconds;
            if (caretBlinkTimer >= 0.5)
            {
                caretBlinkTimer = 0;
                caretVisible = !caretVisible;
            }
        }

        if (isMouseSelecting && !Cursor.LeftDown)
            isMouseSelecting = false;
    }

    public override void OnMouseLeftDown(InputEventArgs inputEventArgs)
    {
        base.OnMouseLeftDown(inputEventArgs);
        WindowManager.SelectedControl = this;
        inputEventArgs.Handled = true;
        ResetCaretBlink();

        var pt = GetCursorPoint();

        // Click inside autocomplete popup
        if (completionOpen && completionPopupRect.Contains(pt))
        {
            int relY = pt.Y - completionPopupRect.Y;
            int idx = completionTopIndex + relY / AutocompleteRowHeight;
            if (idx >= 0 && idx < completionItems.Count)
            {
                completionSelectedIndex = idx;
                AcceptCompletion();
            }
            return;
        }

        // Ignore clicks on scrollbars (children handle them)
        if (pt.X >= Width - ScrollBarSize || pt.Y >= Height - ScrollBarSize)
            return;

        CloseCompletion();

        double now = Environment.TickCount64 / 1000.0;
        bool rapid = (now - lastClickTime) < 0.4 && Math.Abs(pt.X - lastClickPos.X) <= 4 && Math.Abs(pt.Y - lastClickPos.Y) <= 4;
        clickStreak = rapid ? clickStreak + 1 : 1;
        lastClickTime = now;
        lastClickPos = pt;

        var (ln, col) = HitTestPoint(pt);

        if (clickStreak == 2)
        {
            SelectWordAt(ln, col);
            isMouseSelecting = false;
        }
        else if (clickStreak >= 3)
        {
            anchorLine = ln;
            anchorCol = 0;
            caretLine = ln;
            caretCol = lines[ln].Length;
            isMouseSelecting = false;
        }
        else
        {
            caretLine = ln;
            caretCol = col;
            if (!Keyboard.IsShiftHeldDown())
            {
                anchorLine = ln;
                anchorCol = col;
            }
            isMouseSelecting = true;
        }

        desiredPixelX = -1;
        EnsureCaretVisible();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public override void OnMouseMove()
    {
        base.OnMouseMove();
        if (!isMouseSelecting || !Cursor.LeftDown)
            return;

        var pt = GetCursorPoint();
        var (ln, col) = HitTestPoint(pt);
        if (ln != caretLine || col != caretCol)
        {
            caretLine = ln;
            caretCol = col;
            desiredPixelX = -1;
            EnsureCaretVisible();
            CaretMoved?.Invoke(this, EventArgs.Empty);
        }
    }

    public override void OnMouseScrolled(InputEventArgs inputEventArgs)
    {
        base.OnMouseScrolled(inputEventArgs);
        inputEventArgs.Handled = true;

        int delta = Cursor.ScrollWheelValue;
        if (delta == 0)
            return;

        if (completionOpen)
        {
            int step = delta > 0 ? -1 : 1;
            int maxTop = Math.Max(0, completionItems.Count - AutocompleteMaxVisible);
            completionTopIndex = Math.Clamp(completionTopIndex + step, 0, maxTop);
            return;
        }

        if (Keyboard.IsShiftHeldDown())
        {
            int maxLeft = Math.Max(0, hScrollBar.Length - ViewportWidth);
            hScrollBar.ViewLeft = Math.Clamp(hScrollBar.ViewLeft - Math.Sign(delta) * (int)(approxCharWidth * 6), 0, maxLeft);
            hScrollBar.Refresh();
        }
        else
        {
            int maxTop = Math.Max(0, vScrollBar.Length - Math.Max(1, Height - ScrollBarSize));
            vScrollBar.ViewTop = Math.Clamp(vScrollBar.ViewTop - Math.Sign(delta) * lineHeight * 3, 0, maxTop);
            vScrollBar.Refresh();
        }
    }

    private void SelectWordAt(int ln, int col)
    {
        string s = lines[ln];
        if (s.Length == 0)
        {
            anchorLine = caretLine = ln;
            anchorCol = caretCol = 0;
            return;
        }
        int c = Math.Clamp(col, 0, s.Length - 1);
        bool isWord = TILuaLexer.IsIdentPart(s[c]);
        int start = c;
        int end = c + 1;
        while (start > 0 && TILuaLexer.IsIdentPart(s[start - 1]) == isWord) start--;
        while (end < s.Length && TILuaLexer.IsIdentPart(s[end]) == isWord) end++;
        anchorLine = caretLine = ln;
        anchorCol = start;
        caretCol = end;
    }

    private void Window_TextInput(object sender, TextInputEventArgs e)
    {
        if (!IsControlFocused || !WindowManager.HasFocus)
            return;

        if (Keyboard.IsCtrlHeldDown() || Keyboard.IsAltHeldDown())
            return;

        HandleCharacterInput(e.Character);
    }

    /// <summary>
    /// Handles a typed Unicode character (also usable from tests).
    /// </summary>
    public void SimulateTextChar(char ch) => HandleCharacterInput(ch);

    private void HandleCharacterInput(char ch)
    {
        if (ch < ' ' || ch == 127)
            return;

        // Ignore broken lone surrogates so rendering never throws
        if (char.IsSurrogate(ch))
            return;

        PushUndo(coalesceable: !char.IsWhiteSpace(ch));
        InsertTextInternal(ch.ToString());
        OnContentModified();

        // Trigger/update autocomplete as the user types
        if (TILuaLexer.IsIdentPart(ch) || ch == ':' || ch == '.' || ch == '"' || ch == '\'')
            TriggerAutocomplete(manual: false);
        else
            CloseCompletion();
    }

    private void Keyboard_OnKeyDown(object sender, KeyPressEventArgs e)
    {
        if (!IsControlFocused || !WindowManager.HasFocus)
            return;

        bool ctrl = Keyboard.IsCtrlHeldDown();
        bool shift = Keyboard.IsShiftHeldDown();
        bool alt = Keyboard.IsAltHeldDown();

        if (HandleKeyDown(e.PressedKey, ctrl, shift, alt))
            e.Handled = true;
    }

    /// <summary>
    /// Simulates a key press for fuzz and unit testing.
    /// </summary>
    public bool SimulateKey(Keys key, bool ctrl = false, bool shift = false, bool alt = false)
        => HandleKeyDown(key, ctrl, shift, alt);

    /// <summary>
    /// Simulates a mouse click at local coordinates for fuzz testing.
    /// </summary>
    public void SimulateClick(int localX, int localY)
    {
        var (ln, col) = HitTestPoint(new Point(localX, localY));
        caretLine = ln;
        caretCol = col;
        anchorLine = ln;
        anchorCol = col;
        desiredPixelX = -1;
        CloseCompletion();
        EnsureCaretVisible();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    private bool HandleKeyDown(Keys key, bool ctrl, bool shift, bool alt)
    {
        ResetCaretBlink();

        // Autocomplete navigation takes priority when open
        if (completionOpen && !ctrl && !alt)
        {
            if (key == Keys.Escape)
            {
                CloseCompletion();
                return true;
            }
            if (key == Keys.Down)
            {
                completionSelectedIndex = (completionSelectedIndex + 1) % completionItems.Count;
                EnsureCompletionSelectedVisible();
                return true;
            }
            if (key == Keys.Up)
            {
                completionSelectedIndex = (completionSelectedIndex - 1 + completionItems.Count) % completionItems.Count;
                EnsureCompletionSelectedVisible();
                return true;
            }
            if (key == Keys.Tab || key == Keys.Enter)
            {
                AcceptCompletion();
                return true;
            }
        }

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Keys.Space:
                    TriggerAutocomplete(manual: true);
                    return true;
                case Keys.A:
                    anchorLine = 0;
                    anchorCol = 0;
                    caretLine = lines.Count - 1;
                    caretCol = lines[^1].Length;
                    desiredPixelX = -1;
                    CloseCompletion();
                    CaretMoved?.Invoke(this, EventArgs.Empty);
                    return true;
                case Keys.C:
                    if (HasSelection)
                        TrySetClipboard(GetSelectedText().Replace("\n", "\r\n", StringComparison.Ordinal));
                    return true;
                case Keys.X:
                    if (HasSelection)
                    {
                        TrySetClipboard(GetSelectedText().Replace("\n", "\r\n", StringComparison.Ordinal));
                        PushUndo(coalesceable: false);
                        DeleteSelectionInternal();
                        CloseCompletion();
                        OnContentModified();
                    }
                    return true;
                case Keys.V:
                    string pasted = TryGetClipboard();
                    if (!string.IsNullOrEmpty(pasted))
                    {
                        PushUndo(coalesceable: false);
                        InsertTextInternal(TILuaScriptStorage.NormalizeForEditor(pasted));
                        CloseCompletion();
                        OnContentModified();
                    }
                    return true;
                case Keys.Z:
                    if (shift) Redo();
                    else Undo();
                    return true;
                case Keys.Y:
                    Redo();
                    return true;
                case Keys.S:
                    SaveRequested?.Invoke(this, EventArgs.Empty);
                    return true;
                case Keys.F:
                    FindRequested?.Invoke(this, EventArgs.Empty);
                    return true;
                case Keys.G:
                    GoToLineRequested?.Invoke(this, EventArgs.Empty);
                    return true;
                case Keys.Home:
                    MoveCaret(0, 0, shift);
                    return true;
                case Keys.End:
                    MoveCaret(lines.Count - 1, lines[^1].Length, shift);
                    return true;
                case Keys.Left:
                    MoveWord(forward: false, shift);
                    return true;
                case Keys.Right:
                    MoveWord(forward: true, shift);
                    return true;
                case Keys.Back:
                    DeleteWord(forward: false);
                    return true;
                case Keys.Delete:
                    DeleteWord(forward: true);
                    return true;
            }
        }

        if (alt)
            return false;

        switch (key)
        {
            case Keys.Left:
                MoveHorizontal(-1, shift);
                return true;
            case Keys.Right:
                MoveHorizontal(1, shift);
                return true;
            case Keys.Up:
                MoveVertical(-1, shift);
                return true;
            case Keys.Down:
                MoveVertical(1, shift);
                return true;
            case Keys.PageUp:
                MoveVertical(-Math.Max(1, ViewportHeight / lineHeight - 1), shift);
                return true;
            case Keys.PageDown:
                MoveVertical(Math.Max(1, ViewportHeight / lineHeight - 1), shift);
                return true;
            case Keys.Home:
                HandleHome(shift);
                return true;
            case Keys.End:
                MoveCaret(caretLine, lines[caretLine].Length, shift);
                return true;
            case Keys.Enter:
                HandleEnter();
                return true;
            case Keys.Tab:
                HandleTab(shift);
                return true;
            case Keys.Back:
                HandleBackspace();
                return true;
            case Keys.Delete:
                HandleDelete();
                return true;
        }

        return false;
    }

    private void MoveCaret(int newLine, int newCol, bool keepAnchor)
    {
        caretLine = Math.Clamp(newLine, 0, lines.Count - 1);
        caretCol = Math.Clamp(newCol, 0, lines[caretLine].Length);
        if (!keepAnchor)
        {
            anchorLine = caretLine;
            anchorCol = caretCol;
        }
        desiredPixelX = -1;
        CloseCompletion();
        EnsureCaretVisible();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    private void MoveHorizontal(int dir, bool shift)
    {
        if (!shift && HasSelection)
        {
            var (sl, sc, el, ec) = GetOrderedSelection();
            MoveCaret(dir < 0 ? sl : el, dir < 0 ? sc : ec, keepAnchor: false);
            return;
        }

        int ln = caretLine;
        int col = caretCol + dir;
        if (col < 0)
        {
            if (ln > 0) { ln--; col = lines[ln].Length; }
            else col = 0;
        }
        else if (col > lines[ln].Length)
        {
            if (ln + 1 < lines.Count) { ln++; col = 0; }
            else col = lines[ln].Length;
        }

        MoveCaret(ln, col, shift);
    }

    private void MoveVertical(int deltaLines, bool shift)
    {
        if (desiredPixelX < 0)
            desiredPixelX = (int)MeasurePrefixWidth(lines[caretLine], caretCol);

        int targetLine = Math.Clamp(caretLine + deltaLines, 0, lines.Count - 1);
        int targetCol = FindColumnForPixelX(lines[targetLine], desiredPixelX);

        caretLine = targetLine;
        caretCol = targetCol;
        if (!shift)
        {
            anchorLine = caretLine;
            anchorCol = caretCol;
        }
        CloseCompletion();
        EnsureCaretVisible();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    private void MoveWord(bool forward, bool shift)
    {
        int ln = caretLine;
        int col = caretCol;
        string s = lines[ln];

        if (!forward)
        {
            if (col == 0)
            {
                if (ln > 0) { ln--; col = lines[ln].Length; }
            }
            else
            {
                while (col > 0 && char.IsWhiteSpace(s[col - 1])) col--;
                if (col > 0)
                {
                    bool word = TILuaLexer.IsIdentPart(s[col - 1]);
                    while (col > 0 && !char.IsWhiteSpace(s[col - 1]) && TILuaLexer.IsIdentPart(s[col - 1]) == word) col--;
                }
            }
        }
        else
        {
            if (col >= s.Length)
            {
                if (ln + 1 < lines.Count) { ln++; col = 0; }
            }
            else
            {
                bool word = TILuaLexer.IsIdentPart(s[col]);
                while (col < s.Length && !char.IsWhiteSpace(s[col]) && TILuaLexer.IsIdentPart(s[col]) == word) col++;
                while (col < s.Length && char.IsWhiteSpace(s[col])) col++;
            }
        }

        MoveCaret(ln, col, shift);
    }

    private void HandleHome(bool shift)
    {
        string s = lines[caretLine];
        int firstNonSpace = 0;
        while (firstNonSpace < s.Length && (s[firstNonSpace] == ' ' || s[firstNonSpace] == '\t'))
            firstNonSpace++;

        int targetCol = (caretCol == firstNonSpace) ? 0 : firstNonSpace;
        MoveCaret(caretLine, targetCol, shift);
    }

    private void HandleEnter()
    {
        PushUndo(coalesceable: false);
        if (HasSelection)
            DeleteSelectionInternal();

        string current = lines[caretLine];
        string before = current[..caretCol];
        string after = current[caretCol..];

        // Preserve leading indentation
        int indentLen = 0;
        while (indentLen < before.Length && (before[indentLen] == ' ' || before[indentLen] == '\t'))
            indentLen++;
        string indent = before[..indentLen];

        // Add one level of indent after block-opening Lua keywords or '{'
        string trimmedBefore = before.TrimEnd();
        bool opensBlock =
            trimmedBefore.EndsWith("then", StringComparison.Ordinal) ||
            trimmedBefore.EndsWith("do", StringComparison.Ordinal) ||
            trimmedBefore.EndsWith("else", StringComparison.Ordinal) ||
            trimmedBefore.EndsWith("repeat", StringComparison.Ordinal) ||
            trimmedBefore.EndsWith("{", StringComparison.Ordinal) ||
            (trimmedBefore.Contains("function", StringComparison.Ordinal) && trimmedBefore.EndsWith(")", StringComparison.Ordinal));

        if (opensBlock)
            indent += new string(' ', TabSpaces);

        lines[caretLine] = before;
        lines.Insert(caretLine + 1, indent + after);
        caretLine++;
        caretCol = indent.Length;
        anchorLine = caretLine;
        anchorCol = caretCol;
        desiredPixelX = -1;
        CloseCompletion();
        highlighter.InvalidateFromLine(caretLine - 1);
        OnContentModified();
    }

    private void HandleTab(bool shift)
    {
        PushUndo(coalesceable: false);
        string spaces = new(' ', TabSpaces);

        if (HasSelection && anchorLine != caretLine)
        {
            var (sl, sc, el, ec) = GetOrderedSelection();
            int lastLine = ec == 0 && el > sl ? el - 1 : el;

            for (int i = sl; i <= lastLine; i++)
            {
                if (!shift)
                {
                    lines[i] = spaces + lines[i];
                }
                else
                {
                    lines[i] = UnindentOneLevel(lines[i]);
                }
            }

            anchorLine = sl;
            anchorCol = 0;
            caretLine = lastLine;
            caretCol = lines[lastLine].Length;
            desiredPixelX = -1;
            highlighter.InvalidateFromLine(sl);
            OnContentModified();
            return;
        }

        if (shift)
        {
            string old = lines[caretLine];
            string updated = UnindentOneLevel(old);
            int removed = old.Length - updated.Length;
            lines[caretLine] = updated;
            caretCol = Math.Max(0, caretCol - removed);
            anchorLine = caretLine;
            anchorCol = caretCol;
            highlighter.InvalidateFromLine(caretLine);
            OnContentModified();
            return;
        }

        InsertTextInternal(spaces);
        OnContentModified();
    }

    private static string UnindentOneLevel(string line)
    {
        if (string.IsNullOrEmpty(line))
            return line;
        if (line[0] == '\t')
            return line[1..];
        int count = 0;
        while (count < TabSpaces && count < line.Length && line[count] == ' ')
            count++;
        return line[count..];
    }

    private void HandleBackspace()
    {
        PushUndo(coalesceable: !HasSelection);
        if (HasSelection)
        {
            DeleteSelectionInternal();
            CloseCompletion();
            OnContentModified();
            return;
        }

        if (caretCol > 0)
        {
            lines[caretLine] = lines[caretLine].Remove(caretCol - 1, 1);
            caretCol--;
            anchorCol = caretCol;
            highlighter.InvalidateFromLine(caretLine);
            OnContentModified();
            if (completionOpen)
                TriggerAutocomplete(manual: completionTriggeredManually);
        }
        else if (caretLine > 0)
        {
            int prevLen = lines[caretLine - 1].Length;
            lines[caretLine - 1] += lines[caretLine];
            lines.RemoveAt(caretLine);
            caretLine--;
            caretCol = prevLen;
            anchorLine = caretLine;
            anchorCol = caretCol;
            CloseCompletion();
            highlighter.InvalidateFromLine(caretLine);
            OnContentModified();
        }
    }

    private void HandleDelete()
    {
        PushUndo(coalesceable: !HasSelection);
        if (HasSelection)
        {
            DeleteSelectionInternal();
            CloseCompletion();
            OnContentModified();
            return;
        }

        if (caretCol < lines[caretLine].Length)
        {
            lines[caretLine] = lines[caretLine].Remove(caretCol, 1);
            highlighter.InvalidateFromLine(caretLine);
            OnContentModified();
        }
        else if (caretLine + 1 < lines.Count)
        {
            lines[caretLine] += lines[caretLine + 1];
            lines.RemoveAt(caretLine + 1);
            highlighter.InvalidateFromLine(caretLine);
            OnContentModified();
        }
    }

    private void DeleteWord(bool forward)
    {
        PushUndo(coalesceable: false);
        if (!HasSelection)
            MoveWord(forward, shift: true);
        if (HasSelection)
        {
            DeleteSelectionInternal();
            CloseCompletion();
            OnContentModified();
        }
    }

    private static string TryGetClipboard()
    {
        try { return ClipboardService.GetText() ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static void TrySetClipboard(string text)
    {
        try { ClipboardService.SetText(text ?? string.Empty); }
        catch { }
    }

    private void EnsureCompletionSelectedVisible()
    {
        if (completionSelectedIndex < completionTopIndex)
            completionTopIndex = completionSelectedIndex;
        else if (completionSelectedIndex >= completionTopIndex + AutocompleteMaxVisible)
            completionTopIndex = completionSelectedIndex - AutocompleteMaxVisible + 1;
    }

    private void UpdateCompletionPopupRect()
    {
        int visibleCount = Math.Min(AutocompleteMaxVisible, completionItems.Count);
        int popupW = Math.Clamp(320, 220, Math.Max(220, Width - ScrollBarSize - 20));
        int popupH = visibleCount * AutocompleteRowHeight + 6;

        int viewTop = vScrollBar?.ViewTop ?? 0;
        int viewLeft = hScrollBar?.ViewLeft ?? 0;
        int caretX = gutterWidth + PaddingLeft + (int)MeasurePrefixWidth(lines[caretLine], caretCol) - viewLeft;
        int caretY = PaddingTop + caretLine * lineHeight - viewTop;

        int x = Math.Clamp(caretX, gutterWidth, Math.Max(gutterWidth, Width - ScrollBarSize - popupW - 4));
        int y = caretY + lineHeight + 2;
        if (y + popupH > Height - ScrollBarSize)
            y = Math.Max(4, caretY - popupH - 2);

        completionPopupRect = new Rectangle(x, y, popupW, popupH);
    }

    public override void Draw(GameTime gameTime)
    {
        var ui = (CustomUISettings)UISettings.ActiveSettings;

        // Editor background
        var editorBg = new Color(16, 18, 22, 245);
        var gutterBg = new Color(24, 27, 33, 250);
        var gutterBorder = new Color(58, 64, 76, 255);
        var currentLineBg = new Color(34, 40, 52, 220);
        var selectionBg = new Color(46, 86, 140, 210);
        var searchMatchBg = new Color(110, 90, 30, 200);

        FillControlArea(editorBg);
        FillRectangle(new Rectangle(0, 0, gutterWidth, Height - ScrollBarSize), gutterBg);
        FillRectangle(new Rectangle(gutterWidth - 1, 0, 1, Height - ScrollBarSize), gutterBorder);

        int viewTop = vScrollBar?.ViewTop ?? 0;
        int viewLeft = hScrollBar?.ViewLeft ?? 0;
        int viewH = Math.Max(1, Height - ScrollBarSize);

        int firstLine = Math.Max(0, (viewTop - PaddingTop) / lineHeight);
        int lastLine = Math.Min(lines.Count - 1, (viewTop + viewH) / lineHeight + 1);

        var (selSL, selSC, selEL, selEC) = GetOrderedSelection();
        bool hasSel = HasSelection;

        highlighter.EnsureStatesUpTo(lines, lastLine);

        for (int ln = firstLine; ln <= lastLine; ln++)
        {
            int y = PaddingTop + ln * lineHeight - viewTop;
            if (y + lineHeight < 0 || y > viewH)
                continue;

            string lineText = lines[ln];

            // Line background (diagnostic tint or active line highlight)
            if (lineSeverities.TryGetValue(ln, out var sev))
            {
                Color diagBg = sev switch
                {
                    TILuaDiagnosticSeverity.Error => new Color(95, 28, 30, 140),
                    TILuaDiagnosticSeverity.Warning => new Color(90, 64, 20, 120),
                    _ => new Color(32, 62, 92, 110)
                };
                FillRectangle(new Rectangle(gutterWidth, y, Width - ScrollBarSize - gutterWidth, lineHeight), diagBg);

                Color dotColor = sev switch
                {
                    TILuaDiagnosticSeverity.Error => new Color(245, 95, 95),
                    TILuaDiagnosticSeverity.Warning => new Color(245, 195, 75),
                    _ => new Color(120, 195, 250)
                };
                FillRectangle(new Rectangle(4, y + lineHeight / 2 - 3, 6, 6), dotColor);
            }
            else if (ln == caretLine && IsControlFocused)
            {
                FillRectangle(new Rectangle(gutterWidth, y, Width - ScrollBarSize - gutterWidth, lineHeight), currentLineBg);
            }

            // Search match highlights
            if (!string.IsNullOrEmpty(searchTerm) && lineText.Length >= searchTerm.Length)
            {
                int pos = 0;
                while (pos <= lineText.Length - searchTerm.Length)
                {
                    int found = lineText.IndexOf(searchTerm, pos, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    float x1 = gutterWidth + PaddingLeft + MeasurePrefixWidth(lineText, found) - viewLeft;
                    float x2 = gutterWidth + PaddingLeft + MeasurePrefixWidth(lineText, found + searchTerm.Length) - viewLeft;
                    if (x2 > gutterWidth && x1 < Width - ScrollBarSize)
                    {
                        int rx1 = Math.Max(gutterWidth, (int)x1);
                        int rx2 = Math.Min(Width - ScrollBarSize, (int)Math.Ceiling(x2));
                        if (rx2 > rx1)
                            FillRectangle(new Rectangle(rx1, y, rx2 - rx1, lineHeight), searchMatchBg);
                    }
                    pos = found + searchTerm.Length;
                }
            }

            // Selection highlight
            if (hasSel && ln >= selSL && ln <= selEL)
            {
                int cStart = ln == selSL ? selSC : 0;
                int cEnd = ln == selEL ? selEC : lineText.Length;
                float x1 = gutterWidth + PaddingLeft + MeasurePrefixWidth(lineText, cStart) - viewLeft;
                float x2 = gutterWidth + PaddingLeft + MeasurePrefixWidth(lineText, cEnd) - viewLeft;
                if (ln < selEL) x2 += approxCharWidth;
                int rx1 = Math.Max(gutterWidth, (int)x1);
                int rx2 = Math.Min(Width - ScrollBarSize, (int)Math.Ceiling(x2));
                if (rx2 > rx1)
                    FillRectangle(new Rectangle(rx1, y, rx2 - rx1, lineHeight), selectionBg);
            }

            // Line number
            string numStr = (ln + 1).ToString();
            float numW = MeasureSafe(numStr);
            Color numColor = ln == caretLine ? new Color(220, 225, 235) : new Color(115, 125, 140);
            DrawSafeString(numStr, new Vector2(gutterWidth - numW - 8, y + 1), numColor);

            // Syntax-highlighted spans (drawn only inside the text viewport)
            if (!string.IsNullOrEmpty(lineText))
            {
                var spans = highlighter.HighlightLine(lines, ln);
                float curX = gutterWidth + PaddingLeft - viewLeft;
                foreach (var span in spans)
                {
                    string piece = ExpandTabs(lineText.Substring(span.StartCol, span.Length));
                    float w = MeasureSafe(piece);
                    if (curX + w >= gutterWidth && curX < Width - ScrollBarSize)
                    {
                        DrawSafeString(piece, new Vector2(curX, y + 1), GetSpanColor(span.Kind));
                    }
                    curX += w;
                }
            }

            // Caret
            if (IsControlFocused && caretVisible && ln == caretLine)
            {
                int cx = gutterWidth + PaddingLeft + (int)MeasurePrefixWidth(lineText, caretCol) - viewLeft;
                if (cx >= gutterWidth && cx < Width - ScrollBarSize)
                    FillRectangle(new Rectangle(cx, y + 1, 2, lineHeight - 2), Color.White);
            }
        }

        // Cover gutter overlap on the left if text scrolled horizontally past gutter
        // (redraw gutter background + line numbers cleanly for any span that partially crossed gutterWidth)
        RedrawGutterMask(firstLine, lastLine, viewTop, viewH, gutterBg, gutterBorder);

        // Corner box between scrollbars
        FillRectangle(new Rectangle(Width - ScrollBarSize, Height - ScrollBarSize, ScrollBarSize, ScrollBarSize), gutterBg);

        // Draw scrollbars (children)
        DrawChildren(gameTime);

        // Draw autocomplete popup on top of text and scrollbars
        if (completionOpen && completionItems.Count > 0)
            DrawCompletionPopup();

        // Outer border
        Color borderColor = IsControlFocused ? ui.WindowActiveBorderColor : ui.PanelBorderColor;
        DrawRectangle(new Rectangle(0, 0, Width, Height), borderColor, 1);
    }

    private void RedrawGutterMask(int firstLine, int lastLine, int viewTop, int viewH, Color gutterBg, Color gutterBorder)
    {
        if ((hScrollBar?.ViewLeft ?? 0) == 0)
            return;

        FillRectangle(new Rectangle(0, 0, gutterWidth, viewH), gutterBg);
        FillRectangle(new Rectangle(gutterWidth - 1, 0, 1, viewH), gutterBorder);
        for (int ln = firstLine; ln <= lastLine; ln++)
        {
            int y = PaddingTop + ln * lineHeight - viewTop;
            if (y + lineHeight < 0 || y > viewH)
                continue;

            if (lineSeverities.TryGetValue(ln, out var sev))
            {
                Color dotColor = sev switch
                {
                    TILuaDiagnosticSeverity.Error => new Color(245, 95, 95),
                    TILuaDiagnosticSeverity.Warning => new Color(245, 195, 75),
                    _ => new Color(120, 195, 250)
                };
                FillRectangle(new Rectangle(4, y + lineHeight / 2 - 3, 6, 6), dotColor);
            }

            string numStr = (ln + 1).ToString();
            float numW = MeasureSafe(numStr);
            Color numColor = ln == caretLine ? new Color(220, 225, 235) : new Color(115, 125, 140);
            DrawSafeString(numStr, new Vector2(gutterWidth - numW - 8, y + 1), numColor);
        }
    }

    private void DrawCompletionPopup()
    {
        UpdateCompletionPopupRect();
        var r = completionPopupRect;
        FillRectangle(r, new Color(22, 26, 34, 250));
        DrawRectangle(r, new Color(110, 130, 160, 255), 1);

        int count = Math.Min(AutocompleteMaxVisible, completionItems.Count - completionTopIndex);
        for (int i = 0; i < count; i++)
        {
            int idx = completionTopIndex + i;
            var item = completionItems[idx];
            int rowY = r.Y + 3 + i * AutocompleteRowHeight;

            if (idx == completionSelectedIndex)
                FillRectangle(new Rectangle(r.X + 2, rowY, r.Width - 4, AutocompleteRowHeight), new Color(55, 95, 145, 235));

            string kindTag = string.IsNullOrEmpty(item.KindLabel) ? "" : $"[{item.KindLabel}] ";
            string label = kindTag + item.DisplayText;
            int maxChars = Math.Max(10, (int)((r.Width - 14) / approxCharWidth));
            if (label.Length > maxChars)
                label = label[..(maxChars - 3)] + "...";

            Color textCol = idx == completionSelectedIndex ? Color.White : new Color(220, 225, 235);
            DrawSafeString(label, new Vector2(r.X + 6, rowY + 2), textCol);
        }
    }

    private void DrawSafeString(string text, Vector2 pos, Color color)
    {
        if (string.IsNullOrEmpty(text))
            return;
        try
        {
            DrawString(text, fontIndex, pos, color);
        }
        catch
        {
            // Never crash on exotic glyphs
        }
    }

    private static Color GetSpanColor(TILuaHighlightKind kind) => kind switch
    {
        TILuaHighlightKind.Keyword => new Color(110, 180, 255),
        TILuaHighlightKind.String => new Color(230, 170, 120),
        TILuaHighlightKind.Number => new Color(185, 230, 160),
        TILuaHighlightKind.Comment => new Color(120, 155, 120),
        TILuaHighlightKind.GameFunction => new Color(240, 220, 130),
        TILuaHighlightKind.OwnFunction => new Color(150, 230, 225),
        _ => new Color(228, 232, 238)
    };
}
