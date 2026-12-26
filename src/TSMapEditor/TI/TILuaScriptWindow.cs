using MapEditorLibrary;
using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Microsoft.Xna.Framework;
using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TSMapEditor.UI;
using TSMapEditor.UI.Controls;
using TSMapEditor.UI.Windows;
using MessageBoxButtons = TSMapEditor.UI.Windows.MessageBoxButtons;

#if WINDOWS
using System.Windows.Forms;
#endif

namespace TSMapEditor.TI;

/// <summary>
/// Lua Script editor window opened from Scripting -> Lua Script.
/// Left: monospaced code editor + argument hint bar + inline Find/GoTo bar.
/// Right: grouped function reference with search, description/example, double-click insert.
/// Bottom: debounced beginner-friendly diagnostics list with click-to-jump.
/// </summary>
public sealed class TILuaScriptWindow : EditorWindow
{
    private const double AnalysisDebounceSeconds = 0.35;
    private const double ExternalPollSeconds = 0.50;

    private readonly Map map;
    private TILuaFunctionCatalog catalog = TILuaFunctionCatalog.Empty;
    private TILuaAnalysisResult lastAnalysis;

    // Header & toolbar
    private XNALabel lblWindowTitle;
    private EditorButton btnCloseX;
    private EditorButton btnApply;
    private EditorButton btnExamples;
    private EditorButton btnLoadFile;
    private EditorButton btnSaveFile;
    private EditorButton btnExternalEdit, btnChooseEditor, btnPickCell;
    private bool picking, mouseWasDown;
    private Action pickCell;
    private static string EditorPreference => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TIMapEditor", "LuaEditor.txt");

#if TI_UI_TESTS
    internal Action TestPick;
#endif

    public void ConnectPicker(Rendering.EditorState state, ICursorActionTarget target, UI.Notifications.INotificationManager notifications)
    {
#if TI_UI_TESTS
        TestPick = () =>
        {
            btnPickCell.OnLeftClick(new Rampastring.XNAUI.InputEventArgs());
            state.CursorAction.LeftClick(new MapEditorLibrary.GameMath.Point2D(91, 136));
            if (!Enabled || !codeEditor.GetText().Contains("{ 91, 136 }")) throw new InvalidOperationException("Cell pick failed");
        };
#endif
        pickCell = () =>
        {
            var previous = state.CursorAction;
            var picker = new UI.CursorActions.SelectCellCursorAction(target);
            picker.CellSelected += (_, cell) => codeEditor.InsertTextAtCaret($"{{ {cell.X}, {cell.Y} }}");
            picking = true;
            Hide();
            state.CursorAction = picker;
            state.CursorActionChanged += Finish;
            notifications.AddNotification("Click a map cell to insert { x, y } into Lua. Right-click to cancel.");

            void Finish(object sender, EventArgs e)
            {
                state.CursorActionChanged -= Finish;
                picking = false;
                if (state.CursorAction == null) state.CursorAction = previous;
                Show();
                WindowManager.SelectedControl = codeEditor;
                RunAnalysisNow();
            }
        };
    }

    private void ChooseEditor()
    {
        using var dialog = new OpenFileDialog { Title = "Choose a text editor (for example Code.exe)", Filter = "Editor application (*.exe)|*.exe", RestoreDirectory = true };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(EditorPreference));
            File.WriteAllText(EditorPreference, dialog.FileName);
            SetStatusBanner("External editor: " + Path.GetFileName(dialog.FileName), Color.LightGreen);
        }
        catch (Exception ex) { EditorMessageBox.Show(WindowManager, "Cannot remember editor", ex.Message, MessageBoxButtons.OK); }
    }
    private XNALabel lblFollowStatus;
    private EditorButton btnStopFollow;

    // Inline Find / GoTo bar
    private XNAPanel panelOverlayBar;
    private XNALabel lblOverlayPrompt;
    private EditorTextBox tbOverlayInput;
    private EditorButton btnOverlayAction1;
    private EditorButton btnOverlayAction2;
    private XNALabel lblOverlayStatus;
    private EditorButton btnOverlayClose;
    private bool overlayBarVisible;
    private bool overlayIsGoToLine;

    // Left pane: code editor + call hint bar
    private TILuaCodeEditor codeEditor;
    private XNAPanel panelHintBar;
    private XNALabel lblHintBar;

    // Right pane: function reference
    private XNALabel lblFunctionsHeader;
    private EditorSuggestionTextBox tbFuncSearch;
    private EditorListBox lbFunctions;
    private TISentencePanel panelFuncDetails;

    // Bottom pane: problems
    private XNALabel lblProblemsHeader;
    private EditorListBox lbProblems;

    // Examples modal
    private TILuaExamplesWindow examplesWindow;

    // State
    private string appliedHash = string.Empty;
    private bool isDirty;
    private double analysisTimer = -1;
    private bool closePromptOpen;
    private string statusBannerText = string.Empty;
    private Color statusBannerColor = new(165, 220, 175);

    // External file follow state
    private string followedFilePath;
    private DateTime followedLastWriteUtc;
    private long followedFileLength;
    private string lastSyncedExternalText;
    private double externalPollTimer;
    private bool conflictPromptOpen;

    public event EventHandler ScriptApplied;

    public TILuaScriptWindow(WindowManager windowManager, Map map) : base(windowManager)
    {
        this.map = map;
    }

    public bool HasUnappliedChanges => (Visible || picking) && isDirty;
    public TILuaCodeEditor CodeEditor => codeEditor;
    public TILuaExamplesWindow ExamplesWindow => examplesWindow;

    public override void Initialize()
    {
        Name = nameof(TILuaScriptWindow);
        Width = 1040;
        Height = 680;

        catalog = TILuaFunctionCatalog.LoadFromConfigDir();

        lblWindowTitle = new XNALabel(WindowManager)
        {
            Name = nameof(lblWindowTitle),
            FontIndex = Constants.UIBoldFont,
            Text = Translate(this, "TI.LuaWindow.Title", "Lua Script")
        };
        AddChild(lblWindowTitle);

        btnCloseX = new EditorButton(WindowManager)
        {
            Name = nameof(btnCloseX),
            Width = Constants.UIButtonHeight,
            Height = Constants.UIButtonHeight,
            Text = "X"
        };
        btnCloseX.LeftClick += (s, e) => RequestClose();
        AddChild(btnCloseX);

        btnApply = new EditorButton(WindowManager)
        {
            Name = nameof(btnApply),
            Width = 110,
            Text = Translate(this, "TI.LuaWindow.Apply", "Apply (Ctrl+S)")
        };
        btnApply.LeftClick += (s, e) => ApplyToMap();
        AddChild(btnApply);

        btnExamples = new EditorButton(WindowManager)
        {
            Name = nameof(btnExamples),
            Width = 90,
            Text = Translate(this, "TI.LuaWindow.Examples", "Examples...")
        };
        btnExamples.LeftClick += BtnExamples_LeftClick;
        AddChild(btnExamples);

        btnLoadFile = new EditorButton(WindowManager)
        {
            Name = nameof(btnLoadFile),
            Width = 108,
            Text = Translate(this, "TI.LuaWindow.LoadFile", "Load from File...")
        };
        btnLoadFile.LeftClick += BtnLoadFile_LeftClick;
        AddChild(btnLoadFile);

        btnSaveFile = new EditorButton(WindowManager)
        {
            Name = nameof(btnSaveFile),
            Width = 100,
            Text = Translate(this, "TI.LuaWindow.SaveFile", "Save to File...")
        };
        btnSaveFile.LeftClick += BtnSaveFile_LeftClick;
        AddChild(btnSaveFile);

        btnExternalEdit = new EditorButton(WindowManager)
        {
            Name = nameof(btnExternalEdit),
            Width = 152,
            Text = "Open in IDE"
        };
        btnExternalEdit.LeftClick += BtnExternalEdit_LeftClick;
        AddChild(btnExternalEdit);
        btnChooseEditor = new EditorButton(WindowManager) { Name = nameof(btnChooseEditor), Width = 130, Text = "Choose IDE..." };
        btnChooseEditor.LeftClick += (_, _) => ChooseEditor();
        AddChild(btnChooseEditor);
        btnPickCell = new EditorButton(WindowManager) { Name = nameof(btnPickCell), Width = 95, Text = "Pick cell" };
        btnPickCell.LeftClick += (_, _) => pickCell?.Invoke();
        AddChild(btnPickCell);

        lblFollowStatus = new XNALabel(WindowManager)
        {
            Name = nameof(lblFollowStatus),
            Text = string.Empty,
            TextColor = new Color(165, 220, 175)
        };
        AddChild(lblFollowStatus);

        btnStopFollow = new EditorButton(WindowManager)
        {
            Name = nameof(btnStopFollow),
            Width = 102,
            Text = Translate(this, "TI.LuaWindow.StopFollow", "Stop Following")
        };
        btnStopFollow.LeftClick += (s, e) => StopFollowingExternalFile();
        btnStopFollow.Disable();
        AddChild(btnStopFollow);

        // Inline Find / GoTo bar
        panelOverlayBar = new XNAPanel(WindowManager)
        {
            Name = nameof(panelOverlayBar),
            DrawBorders = true
        };
        AddChild(panelOverlayBar);

        lblOverlayPrompt = new XNALabel(WindowManager) { Name = nameof(lblOverlayPrompt), Text = "Find:" };
        panelOverlayBar.AddChild(lblOverlayPrompt);

        tbOverlayInput = new EditorTextBox(WindowManager)
        {
            Name = nameof(tbOverlayInput),
            AllowComma = true,
            AllowSemicolon = true
        };
        tbOverlayInput.TextChanged += TbOverlayInput_TextChanged;
        tbOverlayInput.EnterPressed += (s, e) => ExecuteOverlayPrimary();
        panelOverlayBar.AddChild(tbOverlayInput);

        btnOverlayAction1 = new EditorButton(WindowManager) { Name = nameof(btnOverlayAction1), Width = 60, Text = "Next" };
        btnOverlayAction1.LeftClick += (s, e) => ExecuteOverlayPrimary();
        panelOverlayBar.AddChild(btnOverlayAction1);

        btnOverlayAction2 = new EditorButton(WindowManager) { Name = nameof(btnOverlayAction2), Width = 60, Text = "Prev" };
        btnOverlayAction2.LeftClick += (s, e) => { if (!overlayIsGoToLine) codeEditor.FindNext(tbOverlayInput.Text, backwards: true); };
        panelOverlayBar.AddChild(btnOverlayAction2);

        lblOverlayStatus = new XNALabel(WindowManager)
        {
            Name = nameof(lblOverlayStatus),
            Text = string.Empty,
            TextColor = UISettings.ActiveSettings.SubtleTextColor
        };
        panelOverlayBar.AddChild(lblOverlayStatus);

        btnOverlayClose = new EditorButton(WindowManager) { Name = nameof(btnOverlayClose), Width = 24, Height = 21, Text = "X" };
        btnOverlayClose.LeftClick += (s, e) => CloseOverlayBar();
        panelOverlayBar.AddChild(btnOverlayClose);
        panelOverlayBar.Disable();

        // Code editor
        codeEditor = new TILuaCodeEditor(WindowManager, map)
        {
            Name = nameof(codeEditor)
        };
        codeEditor.TextChanged += CodeEditor_TextChanged;
        codeEditor.CaretMoved += CodeEditor_CaretMoved;
        codeEditor.SaveRequested += (s, e) => ApplyToMap();
        codeEditor.FindRequested += (s, e) => OpenOverlayBar(goToLine: false);
        codeEditor.GoToLineRequested += (s, e) => OpenOverlayBar(goToLine: true);
        AddChild(codeEditor);

        // Argument hint bar
        panelHintBar = new XNAPanel(WindowManager)
        {
            Name = nameof(panelHintBar),
            DrawBorders = true
        };
        AddChild(panelHintBar);

        lblHintBar = new XNALabel(WindowManager)
        {
            Name = nameof(lblHintBar),
            X = 6,
            Y = 3,
            Text = "Ln 1, Col 1",
            TextColor = new Color(210, 225, 240)
        };
        panelHintBar.AddChild(lblHintBar);

        // Right pane: functions reference
        lblFunctionsHeader = new XNALabel(WindowManager)
        {
            Name = nameof(lblFunctionsHeader),
            FontIndex = Constants.UIBoldFont,
            Text = Translate(this, "TI.LuaWindow.Functions", "Functions")
        };
        AddChild(lblFunctionsHeader);

        tbFuncSearch = new EditorSuggestionTextBox(WindowManager)
        {
            Name = nameof(tbFuncSearch),
            Suggestion = Translate(this, "TI.LuaWindow.SearchFunctions", "Search functions...")
        };
        tbFuncSearch.TextChanged += (s, e) => PopulateFunctionList();
        AddChild(tbFuncSearch);

        lbFunctions = new EditorListBox(WindowManager)
        {
            Name = nameof(lbFunctions),
            AllowMultiLineItems = false
        };
        lbFunctions.SelectedIndexChanged += LbFunctions_SelectedIndexChanged;
        lbFunctions.DoubleLeftClick += LbFunctions_DoubleLeftClick;
        AddChild(lbFunctions);

        panelFuncDetails = new TISentencePanel(WindowManager)
        {
            Name = nameof(panelFuncDetails)
        };
        AddChild(panelFuncDetails);

        // Bottom pane: problems
        lblProblemsHeader = new XNALabel(WindowManager)
        {
            Name = nameof(lblProblemsHeader),
            FontIndex = Constants.UIBoldFont,
            Text = Translate(this, "TI.LuaWindow.Problems", "Problems")
        };
        AddChild(lblProblemsHeader);

        lbProblems = new EditorListBox(WindowManager)
        {
            Name = nameof(lbProblems),
            AllowMultiLineItems = false
        };
        lbProblems.SelectedIndexChanged += LbProblems_SelectedIndexChanged;
        AddChild(lbProblems);

        // Examples dialog
        examplesWindow = new TILuaExamplesWindow(WindowManager);
        var examplesDarkening = DarkeningPanel.InitializeAndAddToParentControlWithChild(WindowManager, Parent, examplesWindow);
        examplesDarkening.Hidden += ExamplesDarkening_Hidden;

        base.Initialize();

        codeEditor.SetCatalog(catalog);

        var barBg = AssetLoader.GetSolidUITexture(new Color(22, 26, 34, 245));
        panelOverlayBar.BackgroundTexture = barBg;
        panelOverlayBar.PanelBackgroundDrawMode = PanelBackgroundImageDrawMode.STRETCHED;
        panelHintBar.BackgroundTexture = barBg;
        panelHintBar.PanelBackgroundDrawMode = PanelBackgroundImageDrawMode.STRETCHED;

        ApplyLayout();
        tbFuncSearch.Text = tbFuncSearch.Suggestion;
        PopulateFunctionList();

        WindowManager.WindowSizeChangedByUser += (s, e) => ApplyLayout();
        WindowManager.RenderResolutionChanged += (s, e) => ApplyLayout();
    }

    public void Open()
    {
        if (picking) return;
        if (!Visible)
        {
            ReloadFromMap();
        }
        else
        {
            RunAnalysisNow();
        }

        ApplyLayout();
        Show();
        WindowManager.SelectedControl = codeEditor;
    }

    public void OpenAndJumpToFunction(string functionName)
    {
        Open();
        if (string.IsNullOrWhiteSpace(functionName))
            return;

        RunAnalysisNow();
        var fn = lastAnalysis?.Functions.FirstOrDefault(f => string.Equals(f.Name, functionName.Trim(), StringComparison.Ordinal))
            ?? lastAnalysis?.Functions.FirstOrDefault(f => string.Equals(f.Name, functionName.Trim(), StringComparison.OrdinalIgnoreCase));

        if (fn != null)
        {
            codeEditor.GoToLine(fn.Line, selectLine: true);
            WindowManager.SelectedControl = codeEditor;
        }
        else
        {
            SetStatusBanner($"Function '{functionName}' is not in this script yet.", new Color(245, 195, 95));
        }
    }

    public void ReloadFromMap()
    {
        string text = TILuaScriptStorage.ReadFromMap(map);
        codeEditor.SetText(text, clearUndo: true);
        appliedHash = TILuaScriptStorage.ComputeContentHash(text);
        isDirty = false;
        statusBannerText = string.Empty;
        UpdateTitleAndStatus();
        RunAnalysisNow();
    }

    /// <summary>
    /// Called by the MCP bridge when an AI tool updates the map's Lua script.
    /// </summary>
    public void ApplyExternalMcpScript(string newScript, string summary)
    {
        if (codeEditor == null)
            return;

        string normalized = TILuaScriptStorage.NormalizeForEditor(newScript ?? string.Empty);
        int prevLine = codeEditor.CaretLine + 1;
        codeEditor.SetText(normalized, clearUndo: false);
        appliedHash = TILuaScriptStorage.ComputeContentHash(normalized);
        isDirty = false;
        codeEditor.GoToLine(Math.Min(prevLine, Math.Max(1, codeEditor.LineCount)));
        SetStatusBanner(string.IsNullOrWhiteSpace(summary) ? "Updated by AI tool." : summary, new Color(140, 215, 255));
        RunAnalysisNow();
    }

    public bool ApplyToMap()
    {
        string text = codeEditor.GetText();
        if (!TILuaScriptStorage.WriteToMap(map, text, out string error))
        {
            EditorMessageBox.Show(WindowManager,
                Translate(this, "TI.LuaWindow.ApplyFailedTitle", "Cannot apply script"),
                error,
                MessageBoxButtons.OK);
            return false;
        }

        appliedHash = TILuaScriptStorage.ComputeContentHash(text);
        isDirty = false;
        SetStatusBanner("Applied to map. Save the map to keep it on disk.", new Color(150, 225, 160));
        UpdateTitleAndStatus();
        RunAnalysisNow();
        ScriptApplied?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void RequestClose()
    {
        if (!isDirty)
        {
            Hide();
            return;
        }

        if (closePromptOpen)
            return;

        closePromptOpen = true;
        var box = EditorMessageBox.Show(WindowManager,
            Translate(this, "TI.LuaWindow.UnsavedTitle", "Unapplied Lua changes"),
            Translate(this, "TI.LuaWindow.UnsavedBody", "You have changes in the Lua script that have not been applied to the map." +
                "\r\n\r\nApply them before closing?"),
            MessageBoxButtons.YesNo);

        box.YesClickedAction = _ =>
        {
            closePromptOpen = false;
            if (ApplyToMap())
                Hide();
        };
        box.NoClickedAction = _ =>
        {
            closePromptOpen = false;
            isDirty = false;
            Hide();
        };
    }

    private void ApplyLayout()
    {
        if (codeEditor == null || lbFunctions == null || lbProblems == null)
            return;

        int padX = Constants.UIEmptySideSpace;
        int padTop = Constants.UIEmptyTopSpace;
        int padBottom = Constants.UIEmptyBottomSpace;
        int gap = 6;

        int availW = Math.Max(780, WindowManager.RenderResolutionX - 20);
        int availH = Math.Max(480, WindowManager.RenderResolutionY - Constants.UITopBarMenuHeight - 16);

        Width = Math.Clamp(availW - 12, 760, 1460);
        Height = Math.Clamp(availH - 8, 460, 920);

        lblWindowTitle.X = padX;
        lblWindowTitle.Y = padTop;

        btnCloseX.X = Width - btnCloseX.Width;
        btnCloseX.Y = 0;

        // Toolbar row: size each button cleanly to its measured text so nothing clips at any scale
        int toolY = lblWindowTitle.Bottom + 6;
        int FitBtn(EditorButton b) => (int)Math.Ceiling(Renderer.GetTextDimensions(b.Text, b.FontIndex).X) + 18;
        btnApply.Width = FitBtn(btnApply);
        btnExamples.Width = FitBtn(btnExamples);
        btnLoadFile.Width = FitBtn(btnLoadFile);
        btnSaveFile.Width = FitBtn(btnSaveFile);
        btnExternalEdit.Width = FitBtn(btnExternalEdit);
        btnStopFollow.Width = FitBtn(btnStopFollow);

        btnApply.X = padX;
        btnApply.Y = toolY;
        btnExamples.X = btnApply.Right + gap;
        btnExamples.Y = toolY;
        btnLoadFile.X = btnExamples.Right + gap;
        btnLoadFile.Y = toolY;
        btnSaveFile.X = btnLoadFile.Right + gap;
        btnSaveFile.Y = toolY;
        btnExternalEdit.X = btnSaveFile.Right + gap;
        btnExternalEdit.Y = toolY;
        btnChooseEditor.Width = FitBtn(btnChooseEditor);
        btnPickCell.Width = FitBtn(btnPickCell);
        bool wrap = btnExternalEdit.Right + 2 * gap + btnChooseEditor.Width + btnPickCell.Width > Width - padX;
        btnChooseEditor.X = wrap ? padX : btnExternalEdit.Right + gap;
        btnChooseEditor.Y = wrap ? btnApply.Bottom + gap : toolY;
        btnPickCell.X = btnChooseEditor.Right + gap;
        btnPickCell.Y = btnChooseEditor.Y;

        // Follow / status bar right of buttons if room, otherwise compact strip below toolbar
        bool showFollowStrip = !string.IsNullOrEmpty(followedFilePath) || !string.IsNullOrEmpty(statusBannerText);
        int contentTop = btnPickCell.Bottom + gap;

        if (showFollowStrip)
        {
            int stripY = btnPickCell.Bottom + 4;
            if (!string.IsNullOrEmpty(followedFilePath))
            {
                btnStopFollow.Enable();
                btnStopFollow.X = Width - padX - btnStopFollow.Width;
                btnStopFollow.Y = stripY;
                lblFollowStatus.X = padX;
                lblFollowStatus.Y = stripY + 3;
                contentTop = btnStopFollow.Bottom + 5;
            }
            else
            {
                btnStopFollow.Disable();
                lblFollowStatus.X = padX;
                lblFollowStatus.Y = stripY + 1;
                contentTop = lblFollowStatus.Bottom + 5;
            }
        }
        else
        {
            btnStopFollow.Disable();
            lblFollowStatus.Text = string.Empty;
        }

        // Bottom problems pane
        int problemsH = Height < 540 ? 78 : (Height < 660 ? 96 : 116);
        int problemsLabelH = 18;
        int bottomAreaH = problemsLabelH + 4 + problemsH;
        int middleH = Math.Max(180, Height - contentTop - bottomAreaH - padBottom - gap);

        int rightW = Math.Clamp(Width * 32 / 100, 235, 365);
        int leftW = Width - padX * 2 - rightW - gap;
        int rightX = padX + leftW + gap;

        // Optional Find/GoTo overlay bar at top of left pane
        int editorY = contentTop;
        if (overlayBarVisible)
        {
            panelOverlayBar.Enable();
            panelOverlayBar.X = padX;
            panelOverlayBar.Y = contentTop;
            panelOverlayBar.Width = leftW;
            panelOverlayBar.Height = 30;

            lblOverlayPrompt.X = 6;
            lblOverlayPrompt.Y = 6;
            tbOverlayInput.X = lblOverlayPrompt.Right + 6;
            tbOverlayInput.Y = 4;
            tbOverlayInput.Width = Math.Clamp(leftW / 3, 120, 220);

            btnOverlayAction1.X = tbOverlayInput.Right + 6;
            btnOverlayAction1.Y = 4;
            btnOverlayAction2.X = btnOverlayAction1.Right + 4;
            btnOverlayAction2.Y = 4;

            btnOverlayClose.X = panelOverlayBar.Width - btnOverlayClose.Width - 4;
            btnOverlayClose.Y = 4;

            lblOverlayStatus.X = (overlayIsGoToLine ? btnOverlayAction1.Right : btnOverlayAction2.Right) + 8;
            lblOverlayStatus.Y = 6;

            editorY = panelOverlayBar.Bottom + 4;
        }
        else
        {
            panelOverlayBar.Disable();
        }

        int hintBarH = 24;
        int editorH = Math.Max(120, (contentTop + middleH) - editorY - hintBarH - 4);

        codeEditor.X = padX;
        codeEditor.Y = editorY;
        codeEditor.Width = leftW;
        codeEditor.Height = editorH;

        panelHintBar.X = padX;
        panelHintBar.Y = codeEditor.Bottom + 4;
        panelHintBar.Width = leftW;
        panelHintBar.Height = hintBarH;

        // Right pane: functions search + list + details
        lblFunctionsHeader.X = rightX;
        lblFunctionsHeader.Y = contentTop;

        tbFuncSearch.X = rightX;
        tbFuncSearch.Y = lblFunctionsHeader.Bottom + 4;
        tbFuncSearch.Width = rightW;

        int funcDetailsH = middleH < 280 ? 82 : 112;
        int funcListY = tbFuncSearch.Bottom + 4;
        int funcListH = Math.Max(70, (contentTop + middleH) - funcListY - funcDetailsH - 4);

        int prevFuncListW = lbFunctions.Width;
        lbFunctions.X = rightX;
        lbFunctions.Y = funcListY;
        lbFunctions.Width = rightW;
        lbFunctions.Height = funcListH;
        if (prevFuncListW != rightW && lbFunctions.Items.Count > 0)
            PopulateFunctionList();

        panelFuncDetails.X = rightX;
        panelFuncDetails.Y = lbFunctions.Bottom + 4;
        panelFuncDetails.Width = rightW;
        panelFuncDetails.Height = funcDetailsH;
        panelFuncDetails.Reflow();

        // Bottom problems section
        lblProblemsHeader.X = padX;
        lblProblemsHeader.Y = panelHintBar.Bottom + gap;

        lbProblems.X = padX;
        lbProblems.Y = lblProblemsHeader.Bottom + 4;
        lbProblems.Width = Width - padX * 2;
        lbProblems.Height = Math.Max(56, Height - lbProblems.Y - padBottom);

        CenterOnParent();
        ConstrainPosition();
    }

    private void UpdateTitleAndStatus()
    {
        string mapName = string.IsNullOrWhiteSpace(map.LoadedINI.FilePath)
            ? Translate(this, "NewMap", "New map")
            : Path.GetFileName(map.LoadedINI.FilePath);
        string dirtyMark = isDirty ? " *" : string.Empty;
        lblWindowTitle.Text = $"Lua Script - {mapName}{dirtyMark}";

        if (!string.IsNullOrEmpty(followedFilePath))
        {
            lblFollowStatus.Text = $"Follows {Path.GetFileName(followedFilePath)}" +
                (string.IsNullOrEmpty(statusBannerText) ? string.Empty : $"  |  {statusBannerText}");
            lblFollowStatus.TextColor = new Color(150, 225, 165);
        }
        else if (!string.IsNullOrEmpty(statusBannerText))
        {
            lblFollowStatus.Text = statusBannerText;
            lblFollowStatus.TextColor = statusBannerColor;
        }
        else
        {
            lblFollowStatus.Text = string.Empty;
        }
    }

    private void SetStatusBanner(string text, Color color)
    {
        statusBannerText = text ?? string.Empty;
        statusBannerColor = color;
        UpdateTitleAndStatus();
        ApplyLayout();
    }

    private void CodeEditor_TextChanged(object sender, EventArgs e)
    {
        string currentHash = TILuaScriptStorage.ComputeContentHash(codeEditor.GetText());
        isDirty = !string.Equals(currentHash, appliedHash, StringComparison.Ordinal);
        analysisTimer = AnalysisDebounceSeconds;
        UpdateTitleAndStatus();
        UpdateCallHintBar();
    }

    private void CodeEditor_CaretMoved(object sender, EventArgs e)
    {
        UpdateCallHintBar();
    }

    private void UpdateCallHintBar()
    {
        if (lblHintBar == null || codeEditor == null)
            return;

        var ctx = codeEditor.GetCaretCallContext();
        if (!string.IsNullOrEmpty(ctx.FunctionName) && catalog.GlobalsByName.TryGetValue(ctx.FunctionName, out var entry))
        {
            string argInfo = $"{entry.Signature}  -  {entry.Description}";
            int maxW = Math.Max(100, panelHintBar.Width - 14);
            lblHintBar.Text = TruncateLabel(argInfo, lblHintBar.FontIndex, maxW);
            lblHintBar.TextColor = new Color(240, 225, 150);
            return;
        }

        lblHintBar.Text = $"Ln {codeEditor.CaretLine + 1}, Col {codeEditor.CaretCol + 1}   |   Ctrl+Space: Complete   Ctrl+F: Find   Ctrl+G: Go to line   Ctrl+S: Apply";
        lblHintBar.TextColor = UISettings.ActiveSettings.SubtleTextColor;
    }

    private static string TruncateLabel(string text, int fontIndex, int maxWidth)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (Renderer.GetTextDimensions(text, fontIndex).X <= maxWidth)
            return text;

        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Renderer.GetTextDimensions(text[..mid] + "...", fontIndex).X <= maxWidth)
                lo = mid;
            else
                hi = mid - 1;
        }
        return lo <= 0 ? "..." : text[..lo].TrimEnd() + "...";
    }

    public override void Update(GameTime gameTime)
    {
        if (!mouseWasDown)
            AllowDragging = GetCursorPoint().Y >= 0 && GetCursorPoint().Y <= lblWindowTitle.Bottom && GetCursorPoint().X < btnCloseX.X;
        mouseWasDown = Cursor.LeftDown;
        base.Update(gameTime);

        if (!Visible)
            return;

        if (analysisTimer > 0)
        {
            analysisTimer -= gameTime.ElapsedGameTime.TotalSeconds;
            if (analysisTimer <= 0)
            {
                analysisTimer = -1;
                RunAnalysisNow();
            }
        }

        if (!string.IsNullOrEmpty(followedFilePath))
        {
            externalPollTimer += gameTime.ElapsedGameTime.TotalSeconds;
            if (externalPollTimer >= ExternalPollSeconds)
            {
                externalPollTimer = 0;
                PollFollowedFile();
            }
        }
    }

    public void RunAnalysisNow()
    {
        if (codeEditor == null || lbProblems == null)
            return;

        string text = codeEditor.GetText();
        lastAnalysis = TILuaAnalyzer.Analyze(text, map, catalog);
        codeEditor.SetAnalysisMetadata(
            lastAnalysis.Functions.Select(f => f.Name),
            lastAnalysis.Diagnostics);

        lbProblems.SelectedIndexChanged -= LbProblems_SelectedIndexChanged;
        lbProblems.Clear();

        if (!lastAnalysis.CheckerAvailable)
        {
            lblProblemsHeader.Text = "Problems (checker unavailable)";
            lbProblems.AddItem(new XNAListBoxItem
            {
                Text = "LuaCheck.dll was not found. Editing works normally without live syntax checks.",
                TextColor = UISettings.ActiveSettings.SubtleTextColor
            });
        }
        else if (lastAnalysis.Diagnostics.Count == 0)
        {
            lblProblemsHeader.Text = "Problems (0)";
            lbProblems.AddItem(new XNAListBoxItem
            {
                Text = "No problems found.",
                TextColor = new Color(145, 220, 155)
            });
        }
        else
        {
            lblProblemsHeader.Text = $"Problems ({lastAnalysis.Diagnostics.Count})";
            foreach (var d in lastAnalysis.Diagnostics)
            {
                string tag = d.Severity switch
                {
                    TILuaDiagnosticSeverity.Error => "Error",
                    TILuaDiagnosticSeverity.Warning => "Warning",
                    _ => "Hint"
                };
                Color color = d.Severity switch
                {
                    TILuaDiagnosticSeverity.Error => new Color(255, 115, 115),
                    TILuaDiagnosticSeverity.Warning => new Color(245, 200, 105),
                    _ => new Color(140, 205, 250)
                };
                lbProblems.AddItem(new XNAListBoxItem
                {
                    Text = $"Line {d.Line} [{tag}]: {d.Message}",
                    Tag = d,
                    TextColor = color
                });
            }
        }

        lbProblems.SelectedIndexChanged += LbProblems_SelectedIndexChanged;
    }

    private void LbProblems_SelectedIndexChanged(object sender, EventArgs e)
    {
        if (lbProblems.SelectedItem?.Tag is TILuaDiagnostic diag)
        {
            codeEditor.GoToLine(diag.Line, selectLine: false);
            WindowManager.SelectedControl = codeEditor;
        }
    }

    #region Function reference panel

    private void PopulateFunctionList()
    {
        if (lbFunctions == null)
            return;

        lbFunctions.SelectedIndexChanged -= LbFunctions_SelectedIndexChanged;
        lbFunctions.Clear();

        string query = tbFuncSearch.Text == tbFuncSearch.Suggestion ? string.Empty : tbFuncSearch.Text.Trim();

        if (catalog.IsEmpty)
        {
            lbFunctions.AddItem(new XNAListBoxItem
            {
                Text = "(No LuaFunctions.ini loaded)",
                TextColor = UISettings.ActiveSettings.SubtleTextColor
            });
            panelFuncDetails.SetSentence("Function reference file Config/LuaFunctions.ini was not found.", isEmptyPlaceholder: true);
            lbFunctions.SelectedIndexChanged += LbFunctions_SelectedIndexChanged;
            return;
        }

        var groupHeaderColor = new Color(220, 200, 120);
        foreach (string group in catalog.Groups)
        {
            var matching = catalog.Entries.Where(e =>
                string.Equals(string.IsNullOrWhiteSpace(e.Group) ? "General" : e.Group, group, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(query) ||
                 e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 e.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 e.Group.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (matching.Count == 0)
                continue;

            lbFunctions.AddItem(new XNAListBoxItem
            {
                Text = TruncateLabel($"-- {group} --", lbFunctions.FontIndex, Math.Max(80, lbFunctions.Width - 26)),
                Tag = null,
                TextColor = groupHeaderColor
            });

            foreach (var entry in matching)
            {
                string rowText = TruncateLabel("  " + entry.Signature, lbFunctions.FontIndex, Math.Max(80, lbFunctions.Width - 26));
                lbFunctions.AddItem(new XNAListBoxItem
                {
                    Text = rowText,
                    Tag = entry,
                    TextColor = entry.IsCallback ? new Color(155, 225, 220) : lbFunctions.DefaultItemColor
                });
            }
        }

        lbFunctions.SelectedIndexChanged += LbFunctions_SelectedIndexChanged;
        panelFuncDetails.SetSentence("Click a function for details, double-click to insert into the script.", isEmptyPlaceholder: true);
    }

    private void LbFunctions_SelectedIndexChanged(object sender, EventArgs e)
    {
        if (lbFunctions.SelectedItem?.Tag is not TILuaFunctionEntry entry)
            return;

        var sb = new StringBuilder();
        sb.Append(entry.Signature);
        if (!string.IsNullOrWhiteSpace(entry.Description))
        {
            sb.Append("\n");
            sb.Append(entry.Description);
        }
        if (!string.IsNullOrWhiteSpace(entry.Example))
        {
            sb.Append("\nExample: ");
            sb.Append(entry.Example);
        }
        panelFuncDetails.SetSentence(sb.ToString());
    }

    private void LbFunctions_DoubleLeftClick(object sender, InputEventArgs e)
    {
        if (lbFunctions.SelectedItem?.Tag is not TILuaFunctionEntry entry)
            return;

        codeEditor.InsertTextAtCaret(entry.BuildInsertSnippet());
        WindowManager.SelectedControl = codeEditor;
    }

    #endregion

    #region Inline Find / GoTo bar

    public void OpenOverlayBar(bool goToLine)
    {
        overlayBarVisible = true;
        overlayIsGoToLine = goToLine;
        lblOverlayPrompt.Text = goToLine ? "Go to line:" : "Find:";
        btnOverlayAction1.Text = goToLine ? "Go" : "Next";
        if (goToLine) btnOverlayAction2.Disable();
        else btnOverlayAction2.Enable();
        lblOverlayStatus.Text = string.Empty;
        tbOverlayInput.Text = goToLine ? (codeEditor.CaretLine + 1).ToString(CultureInfo.InvariantCulture) : codeEditor.GetSelectedText().Split('\n')[0];
        ApplyLayout();
        WindowManager.SelectedControl = tbOverlayInput;
        tbOverlayInput.SetSelection(0, tbOverlayInput.Text.Length);
    }

    private void CloseOverlayBar()
    {
        overlayBarVisible = false;
        codeEditor.SetSearchTerm(string.Empty);
        ApplyLayout();
        WindowManager.SelectedControl = codeEditor;
    }

    private void TbOverlayInput_TextChanged(object sender, EventArgs e)
    {
        if (overlayIsGoToLine)
            return;

        string q = tbOverlayInput.Text;
        codeEditor.SetSearchTerm(q);
        if (string.IsNullOrEmpty(q))
        {
            lblOverlayStatus.Text = string.Empty;
            return;
        }
        int count = codeEditor.CountMatches(q);
        lblOverlayStatus.Text = count == 0 ? "No matches" : $"{count} match(es)";
    }

    private void ExecuteOverlayPrimary()
    {
        if (overlayIsGoToLine)
        {
            if (int.TryParse(tbOverlayInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lineNum))
            {
                codeEditor.GoToLine(lineNum);
                CloseOverlayBar();
            }
            else
            {
                lblOverlayStatus.Text = "Enter a line number";
            }
        }
        else
        {
            if (!codeEditor.FindNext(tbOverlayInput.Text, backwards: false))
                lblOverlayStatus.Text = "Not found";
        }
    }

    #endregion

    #region Examples, File Load/Save, and External Editor Follow

    private void BtnExamples_LeftClick(object sender, EventArgs e)
    {
        examplesWindow.Open(() => TILuaAnalyzer.ExtractTopLevelFunctionNames(codeEditor.GetText()));
    }

    private void ExamplesDarkening_Hidden(object sender, EventArgs e)
    {
        var tpl = examplesWindow.TemplateToInsert;
        if (tpl == null)
            return;

        codeEditor.AppendBlockAtEnd(tpl.InsertableCode);
        if (!string.IsNullOrWhiteSpace(tpl.ChangeNotes))
            SetStatusBanner("Inserted '" + tpl.Title + "'. Change: " + tpl.ChangeNotes.Replace("\n", " "), new Color(240, 215, 130));
        else
            SetStatusBanner("Inserted '" + tpl.Title + "'.", new Color(150, 225, 160));
        RunAnalysisNow();
        WindowManager.SelectedControl = codeEditor;
    }

    private void BtnSaveFile_LeftClick(object sender, EventArgs e)
    {
#if WINDOWS
        string defaultPath = GetCompanionLuaPath();
        using var dlg = new SaveFileDialog
        {
            Title = "Save Lua Script",
            Filter = "Lua scripts (*.lua)|*.lua|All files (*.*)|*.*",
            InitialDirectory = !string.IsNullOrEmpty(defaultPath) ? Path.GetDirectoryName(defaultPath) : Environment.CurrentDirectory,
            FileName = !string.IsNullOrEmpty(defaultPath) ? Path.GetFileName(defaultPath) : "script.lua",
            RestoreDirectory = true
        };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            try
            {
                File.WriteAllText(dlg.FileName, TILuaScriptStorage.NormalizeForFile(codeEditor.GetText()), Encoding.UTF8);
                SetStatusBanner("Saved to " + Path.GetFileName(dlg.FileName), new Color(150, 225, 160));
            }
            catch (Exception ex)
            {
                EditorMessageBox.Show(WindowManager, "Save failed", ex.Message, MessageBoxButtons.OK);
            }
        }
#endif
    }

    private void BtnLoadFile_LeftClick(object sender, EventArgs e)
    {
#if WINDOWS
        string defaultPath = GetCompanionLuaPath();
        using var dlg = new OpenFileDialog
        {
            Title = "Load Lua Script",
            Filter = "Lua scripts (*.lua)|*.lua|All files (*.*)|*.*",
            InitialDirectory = !string.IsNullOrEmpty(defaultPath) ? Path.GetDirectoryName(defaultPath) : Environment.CurrentDirectory,
            RestoreDirectory = true
        };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            try
            {
                string loaded = File.ReadAllText(dlg.FileName, Encoding.UTF8);
                codeEditor.SetText(loaded, clearUndo: false);
                isDirty = !string.Equals(TILuaScriptStorage.ComputeContentHash(codeEditor.GetText()), appliedHash, StringComparison.Ordinal);
                SetStatusBanner("Loaded " + Path.GetFileName(dlg.FileName) + " (click Apply to store in map)", new Color(160, 215, 250));
                RunAnalysisNow();
            }
            catch (Exception ex)
            {
                EditorMessageBox.Show(WindowManager, "Load failed", ex.Message, MessageBoxButtons.OK);
            }
        }
#endif
    }

    private string GetCompanionLuaPath()
    {
        if (string.IsNullOrWhiteSpace(map?.LoadedINI?.FilePath))
            return null;
        return Path.ChangeExtension(map.LoadedINI.FilePath, ".lua");
    }

    private void BtnExternalEdit_LeftClick(object sender, EventArgs e)
    {
        string luaPath = GetCompanionLuaPath();
        if (string.IsNullOrWhiteSpace(luaPath))
        {
            EditorMessageBox.Show(WindowManager,
                Translate(this, "TI.LuaWindow.SaveMapFirstTitle", "Save the map first"),
                Translate(this, "TI.LuaWindow.SaveMapFirstBody", "Save the map first so it has a file name. The external script is written beside the map as <mapname>.lua."),
                MessageBoxButtons.OK);
            return;
        }

        try
        {
            string current = TILuaScriptStorage.NormalizeForEditor(codeEditor.GetText());
            if (File.Exists(luaPath))
            {
                string existing = TILuaScriptStorage.NormalizeForEditor(File.ReadAllText(luaPath, Encoding.UTF8));
                if (existing != current)
                {
                    var prompt = EditorMessageBox.Show(WindowManager, "Existing Lua file",
                        "The file beside the map differs from the window. Load the file into the window and open it in your editor? Choose No to cancel. Use Save File to replace it instead.",
                        MessageBoxButtons.YesNo);
                    prompt.YesClickedAction = _ =>
                    {
                        if (GetCompanionLuaPath() != luaPath || TILuaScriptStorage.NormalizeForEditor(codeEditor.GetText()) != current)
                            return;
                        FollowCompanion(luaPath, true);
                    };
                    return;
                }
            }
            else
            {
                using var stream = new FileStream(luaPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream, Encoding.UTF8);
                writer.Write(TILuaScriptStorage.NormalizeForFile(current));
            }
            FollowCompanion(luaPath, false);
        }
        catch (Exception ex)
        {
            EditorMessageBox.Show(WindowManager, "Cannot open external editor", ex.Message, MessageBoxButtons.OK);
        }
    }

    private void FollowCompanion(string luaPath, bool load)
    {
        try
        {
            if (load)
            {
                codeEditor.SetText(TILuaScriptStorage.NormalizeForEditor(File.ReadAllText(luaPath, Encoding.UTF8)), clearUndo: false);
                isDirty = TILuaScriptStorage.ComputeContentHash(codeEditor.GetText()) != appliedHash;
                RunAnalysisNow();
            }
            var fi = new FileInfo(luaPath);
            followedFilePath = luaPath;
            followedLastWriteUtc = fi.LastWriteTimeUtc;
            followedFileLength = fi.Length;
            lastSyncedExternalText = TILuaScriptStorage.NormalizeForEditor(codeEditor.GetText());
            externalPollTimer = 0;

            LaunchExternalEditor(luaPath);
            SetStatusBanner("Opened in external editor.", new Color(150, 225, 165));
        }
        catch (Exception ex)
        {
            EditorMessageBox.Show(WindowManager, "Cannot open external editor", ex.Message, MessageBoxButtons.OK);
        }
    }

    private static void LaunchExternalEditor(string filePath)
    {
        string editor = File.Exists(EditorPreference) ? File.ReadAllText(EditorPreference).Trim() : Path.Combine(Environment.SystemDirectory, "notepad.exe");
        if (!Path.IsPathFullyQualified(editor) || !editor.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(editor))
            throw new FileNotFoundException("Choose an installed text editor with Choose IDE.");
        var start = new ProcessStartInfo(editor) { UseShellExecute = false };
        start.ArgumentList.Add(filePath);
        Process.Start(start);
    }

    public void StopFollowingExternalFile()
    {
        followedFilePath = null;
        lastSyncedExternalText = null;
        statusBannerText = string.Empty;
        UpdateTitleAndStatus();
        ApplyLayout();
    }

    private void PollFollowedFile()
    {
        if (string.IsNullOrEmpty(followedFilePath) || conflictPromptOpen || !File.Exists(followedFilePath))
            return;

        try
        {
            var fi = new FileInfo(followedFilePath);
            if (fi.LastWriteTimeUtc == followedLastWriteUtc && fi.Length == followedFileLength)
                return;

            string diskText = TILuaScriptStorage.NormalizeForEditor(File.ReadAllText(followedFilePath, Encoding.UTF8));
            followedLastWriteUtc = fi.LastWriteTimeUtc;
            followedFileLength = fi.Length;

            string editorText = TILuaScriptStorage.NormalizeForEditor(codeEditor.GetText());
            if (string.Equals(diskText, editorText, StringComparison.Ordinal))
            {
                lastSyncedExternalText = diskText;
                return;
            }

            bool editorAlsoChanged = !string.Equals(editorText, lastSyncedExternalText, StringComparison.Ordinal);
            if (!editorAlsoChanged)
            {
                TakeOverExternalText(diskText);
            }
            else
            {
                conflictPromptOpen = true;
                string fname = Path.GetFileName(followedFilePath);
                var box = EditorMessageBox.Show(WindowManager,
                    "Both script versions changed",
                    $"'{fname}' changed on disk, and you also have unapplied edits in this window." +
                    "\r\n\r\nLoad the file from disk? (Yes = load file, No = keep window text)",
                    MessageBoxButtons.YesNo);

                box.YesClickedAction = _ =>
                {
                    conflictPromptOpen = false;
                    TakeOverExternalText(diskText);
                };
                box.NoClickedAction = _ =>
                {
                    conflictPromptOpen = false;
                    lastSyncedExternalText = editorText;
                };
            }
        }
        catch
        {
            // External editor may still hold the file lock mid-save; retry on next poll
        }
    }

    private void TakeOverExternalText(string diskText)
    {
        int prevLine = codeEditor.CaretLine + 1;
        codeEditor.SetText(diskText, clearUndo: false);
        codeEditor.GoToLine(Math.Min(prevLine, Math.Max(1, codeEditor.LineCount)));
        lastSyncedExternalText = diskText;

        if (TILuaScriptStorage.WriteToMap(map, diskText, out string err))
        {
            appliedHash = TILuaScriptStorage.ComputeContentHash(diskText);
            isDirty = false;
            SetStatusBanner("Reloaded and applied from " + Path.GetFileName(followedFilePath), new Color(150, 225, 165));
            ScriptApplied?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            isDirty = true;
            SetStatusBanner("Reloaded from file (not applied: " + err + ")", new Color(245, 185, 95));
        }

        RunAnalysisNow();
    }

    #endregion
}
