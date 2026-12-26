using MapEditorLibrary;
using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Models;
using MapEditorLibrary.TI;
using Microsoft.Xna.Framework;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.Linq;
using TSMapEditor.Settings;
using TSMapEditor.TI;
using TSMapEditor.UI.Controls;

namespace TSMapEditor.UI.Windows;

/// <summary>
/// TI fork extensions for TriggersWindow:
/// - AND/OR/NOT visual condition groups (events 705/706) when configured
/// - Live read-only plain-English trigger sentence preview
/// - Collapsible trigger folders (menu + drag-and-drop), per-trigger notes, and full search
/// - Responsive layout that fits standard and compact window sizes cleanly
/// </summary>
public partial class TriggersWindow
{
    private enum TIEventRowKind
    {
        GroupHeader,
        Condition,
        EmptyGroupWarning,
        DanglingNotWarning
    }

    private sealed class TIEventRowInfo
    {
        public TIEventRowKind Kind { get; init; }
        public int GroupIndex { get; init; }
        public int ItemIndex { get; init; } = -1;
        public TriggerCondition Condition { get; init; }
        public int NotCount { get; init; }
    }

    private sealed class TIFolderRowTag
    {
        public string FolderName { get; init; } // null means Ungrouped header
        public bool IsUngroupedHeader => FolderName == null;
    }

    private enum TIFolderPromptAction
    {
        CreateEmptyFolder,
        CreateAndMoveTrigger,
        RenameFolder
    }

    private TriggerSentenceFormatter tiSentenceFormatter;
    private readonly Dictionary<Trigger, string> tiSearchCache = new();
    private readonly HashSet<string> tiCollapsedFolders = new(StringComparer.OrdinalIgnoreCase);

    // TI UI controls
    private XNALabel tiLblFolder;
    private XNADropDown tiDdFolder;
    private XNALabel tiLblNote;
    private EditorSuggestionTextBox tiTbNote;
    private TISentencePanel tiPanelSentence;
    private EditorButton tiBtnAddOr;
    private EditorButton tiBtnToggleNot;

    private TIFolderNameWindow tiFolderNameWindow;
    private TIFolderPromptAction tiFolderPromptAction;
    private string tiFolderPromptTargetName;
    private Trigger tiFolderPromptTargetTrigger;

    private EditorContextMenu tiFolderContextMenu;
    private EditorContextMenu tiMoveFolderContextMenu;
    private EditorContextMenu tiMoveGroupContextMenu;
    private string tiContextMenuFolderName;

    // Event group state
    private readonly List<TIEventRowInfo> tiEventRows = new();
    private bool tiAddingToNewOrGroup;
    private int tiAddTargetGroupIndex;

    // Trigger list drag-and-drop state
    private Trigger tiDragCandidate;
    private Point tiDragStartPoint;
    private bool tiIsDraggingTrigger;
    private bool tiSuppressFolderDropdown;
    private bool tiSuppressNoteChange;
    private Microsoft.Xna.Framework.Graphics.Texture2D tiIndentSpacer;
    private TILuaScriptWindow tiLuaScriptWindow;

    public void TI_AttachLuaWindow(TILuaScriptWindow luaWindow)
    {
        tiLuaScriptWindow = luaWindow;
    }

    public void TI_RefreshFromExternalMetadataChange()
    {
        TI_InvalidateSearchCache();
        ListTriggers();
        if (editedTrigger != null && map.Triggers.Contains(editedTrigger))
            EditTrigger(editedTrigger);
    }

    private bool TI_SelectActionParameterPreset(TriggerAction action, int paramIndex)
    {
        if (action == null || action.ActionIndex != 708 || paramIndex != 1)
            return false;

        string scriptText = tiLuaScriptWindow != null && tiLuaScriptWindow.Visible
            ? tiLuaScriptWindow.CodeEditor.GetText()
            : TILuaScriptStorage.ReadFromMap(map);

        var functions = TILuaAnalyzer.ExtractTopLevelFunctionNames(scriptText);
        ctxActionParameterPresetValues.ClearItems();
        ctxActionParameterPresetValues.Width = 240;

        if (functions.Count == 0)
        {
            ctxActionParameterPresetValues.AddItem(
                Translate(this, "TI.LuaNoFunctions", "(No functions in Lua script)"),
                null,
                () => false);
        }
        else
        {
            foreach (string fn in functions)
                ctxActionParameterPresetValues.AddItem(fn);
        }

        ctxActionParameterPresetValues.Open(GetCursorPoint());
        return true;
    }

    private Action<int> TI_GetActionGoToTarget(TriggerAction action, int paramIndex, MapEditorLibrary.Models.Enums.TriggerParamType paramType)
    {
        if (action != null && action.ActionIndex == 708 && paramIndex == 1 && tiLuaScriptWindow != null)
            return index => tiLuaScriptWindow.OpenAndJumpToFunction(action.Parameters[index]);

        return supportedGoToSourceTriggerParamTypes.Contains(paramType)
            ? index => GoToParameterTarget(paramType, action.Parameters[index])
            : null;
    }

    private bool TI_UseConditionGroups => TIConditionGroups.IsSupported(map.EditorConfig);

    private void TI_Initialize()
    {
        tiSentenceFormatter = new TriggerSentenceFormatter(TriggerSentenceConfig.LoadFromConfigDir());
        tiIndentSpacer = AssetLoader.CreateTexture(Color.Transparent, 14, 1);

        tiLblFolder = new XNALabel(WindowManager)
        {
            Name = nameof(tiLblFolder),
            Text = Translate(this, "TI.FolderLabel", "Folder:")
        };
        AddChild(tiLblFolder);

        tiDdFolder = new XNADropDown(WindowManager)
        {
            Name = nameof(tiDdFolder),
            Height = Constants.UITextBoxHeight
        };
        tiDdFolder.SelectedIndexChanged += TI_DdFolder_SelectedIndexChanged;
        AddChild(tiDdFolder);

        tiLblNote = new XNALabel(WindowManager)
        {
            Name = nameof(tiLblNote),
            Text = Translate(this, "TI.NoteLabel", "Note:")
        };
        AddChild(tiLblNote);

        tiTbNote = new EditorSuggestionTextBox(WindowManager)
        {
            Name = nameof(tiTbNote),
            Suggestion = Translate(this, "TI.NoteSuggestion", "Editor note (saved in map, ignored by game)...")
        };
        tiTbNote.TextChanged += TI_TbNote_TextChanged;
        AddChild(tiTbNote);

        tiPanelSentence = new TISentencePanel(WindowManager)
        {
            Name = nameof(tiPanelSentence)
        };
        AddChild(tiPanelSentence);

        tiBtnAddOr = new EditorButton(WindowManager)
        {
            Name = nameof(tiBtnAddOr),
            Text = Translate(this, "TI.AddOr", "+ OR"),
            Width = 54
        };
        tiBtnAddOr.LeftClick += TI_BtnAddOr_LeftClick;
        AddChild(tiBtnAddOr);
        new ToolTip(WindowManager, tiBtnAddOr)
        {
            Text = Translate(this, "TI.AddOr.ToolTip", "Add a new OR condition group (event 705).")
        };

        tiBtnToggleNot = new EditorButton(WindowManager)
        {
            Name = nameof(tiBtnToggleNot),
            Text = Translate(this, "TI.ToggleNot", "NOT"),
            Width = 54
        };
        tiBtnToggleNot.LeftClick += TI_BtnToggleNot_LeftClick;
        AddChild(tiBtnToggleNot);
        new ToolTip(WindowManager, tiBtnToggleNot)
        {
            Text = Translate(this, "TI.ToggleNot.ToolTip", "Negate or un-negate the selected event (event 706).")
        };

        TI_InitializeMissionTools();
        tiFolderNameWindow = new TIFolderNameWindow(WindowManager);
        var folderNameDarkening = DarkeningPanel.InitializeAndAddToParentControlWithChild(WindowManager, Parent, tiFolderNameWindow);
        folderNameDarkening.Hidden += TI_FolderNameWindow_Hidden;

        // Extend trigger context menu with folder commands
        triggerContextMenu.AddItem(Translate(this, "TI.MoveToFolder", "Move to Folder..."), TI_OpenMoveFolderMenuForSelected, null, () => editedTrigger != null);
        triggerContextMenu.AddItem(Translate(this, "TI.NewFolder", "New Folder..."), () => TI_OpenFolderPrompt(TIFolderPromptAction.CreateEmptyFolder));

        tiFolderContextMenu = new EditorContextMenu(WindowManager)
        {
            Name = nameof(tiFolderContextMenu),
            Width = 220
        };
        tiFolderContextMenu.AddItem(Translate(this, "TI.NewTriggerInFolder", "New Trigger in Folder"), TI_NewTriggerInContextFolder, null, () => tiContextMenuFolderName != null);
        tiFolderContextMenu.AddItem(Translate(this, "TI.RenameFolder", "Rename Folder..."), () => TI_OpenFolderPrompt(TIFolderPromptAction.RenameFolder, tiContextMenuFolderName), null, () => tiContextMenuFolderName != null);
        tiFolderContextMenu.AddItem(Translate(this, "TI.DeleteFolder", "Delete Folder (keep triggers)"), TI_DeleteContextFolder, null, () => tiContextMenuFolderName != null);
        tiFolderContextMenu.AddItem(Translate(this, "TI.NewFolder", "New Folder..."), () => TI_OpenFolderPrompt(TIFolderPromptAction.CreateEmptyFolder));
        tiFolderContextMenu.AddItem(Translate(this, "TI.ExpandAll", "Expand All Folders"), TI_ExpandAllFolders, null, () => map.TIMetadata.Folders.Count > 0);
        tiFolderContextMenu.AddItem(Translate(this, "TI.CollapseAll", "Collapse All Folders"), TI_CollapseAllFolders, null, () => map.TIMetadata.Folders.Count > 0);
        AddChild(tiFolderContextMenu);

        tiMoveFolderContextMenu = new EditorContextMenu(WindowManager)
        {
            Name = nameof(tiMoveFolderContextMenu),
            Width = 220
        };
        AddChild(tiMoveFolderContextMenu);

        tiMoveGroupContextMenu = new EditorContextMenu(WindowManager)
        {
            Name = nameof(tiMoveGroupContextMenu),
            Width = 200
        };
        AddChild(tiMoveGroupContextMenu);

        // Mouse drag-and-drop + folder toggle on lbTriggers (RightClick is wired in TriggersWindow.Initialize)
        lbTriggers.MouseLeftDown += TI_LbTriggers_MouseLeftDown;
        lbTriggers.MouseMove += TI_LbTriggers_MouseMove;
        lbTriggers.LeftClick += TI_LbTriggers_LeftClick;

        TI_ConfigureEventContextMenu();
        TI_RefreshFolderDropdown();
        TI_ApplyLayout();

        EnabledChanged += (s, e) =>
        {
            if (!Enabled)
            {
                ctxActionParameterPresetValues?.Disable();
                ctxEventParameterPresetValues?.Disable();
                tiFolderContextMenu?.Disable();
                tiMoveFolderContextMenu?.Disable();
                tiMoveGroupContextMenu?.Disable();
            }
        };

        tbFilter.TextChanged -= TbFilter_TextChanged;
        tbFilter.Suggestion = Translate(this, "TI.SearchSuggestion", "Search name, text, refs...");
        tbFilter.Text = tbFilter.Suggestion;
        tbFilter.TextChanged += TbFilter_TextChanged;
    }

    private void TI_ConfigureEventContextMenu()
    {
        if (!TI_UseConditionGroups)
        {
            tiBtnAddOr.Disable();
            tiBtnToggleNot.Disable();
            return;
        }

        tiBtnAddOr.Enable();
        tiBtnToggleNot.Enable();

        eventContextMenu.ClearItems();
        eventContextMenu.Width = 220;
        eventContextMenu.AddItem(Translate(this, "TI.ToggleNotMenu", "Toggle NOT"), TI_ToggleNotOnSelected, () => TI_GetSelectedConditionRow() != null);
        eventContextMenu.AddItem(Translate(this, "TI.AddEventToGroup", "Add Event to Group..."), () => TI_OpenAddEvent(newOrGroup: false), () => editedTrigger != null);
        eventContextMenu.AddItem(Translate(this, "TI.AddNewOrGroup", "Add New OR Group..."), () => TI_OpenAddEvent(newOrGroup: true), () => editedTrigger != null);
        eventContextMenu.AddItem(Translate(this, "TI.MoveToGroup", "Move to Group..."), TI_OpenMoveGroupMenu, () => TI_GetSelectedConditionRow() != null);
        eventContextMenu.AddItem(Translate(this, "MoveUp", "Move Up"), EventContextMenu_MoveUp, () => TI_CanMoveSelectedEvent(up: true));
        eventContextMenu.AddItem(Translate(this, "MoveDown", "Move Down"), EventContextMenu_MoveDown, () => TI_CanMoveSelectedEvent(up: false));
        eventContextMenu.AddItem(Translate(this, "CloneEvent", "Clone Event"), EventContextMenu_CloneEvent, () => TI_GetSelectedConditionRow() != null);
        eventContextMenu.AddItem(Translate(this, "DeleteEvent", "Delete"), () => BtnDeleteEvent_LeftClick(this, EventArgs.Empty), () => TI_CanDeleteSelectedEventRow());
        eventContextMenu.AddItem(Translate(this, "CopyEvent", "Copy Event"), EventContextMenu_CopyAction, () => TI_GetSelectedConditionRow() != null);
        eventContextMenu.AddItem(Translate(this, "PasteEvent", "Paste Event"), EventContextMenu_PasteEvent, () => editedTrigger != null && copiedTriggerData.HasTriggerEventDataInClipboard());
    }

    private void TI_OnWindowSizeChanged()
    {
        TI_ApplyLayout();
    }

    private void TI_ApplyLayout()
    {
        if (tiPanelSentence == null || lbTriggers == null || lbEvents == null || lbActions == null)
            return;

        int padX = Constants.UIEmptySideSpace;
        int padTop = Constants.UIEmptyTopSpace;
        int padBottom = Constants.UIEmptyBottomSpace;
        int gapX = Constants.UIHorizontalSpacing;
        int gapY = 6;

        int availW = Math.Max(780, WindowManager.RenderResolutionX - 20);
        int availH = Math.Max(550, WindowManager.RenderResolutionY - Constants.UITopBarMenuHeight - 16);

        int leftW = WindowManager.RenderResolutionX >= 1920 ? 290 : (availW >= 1000 ? 255 : 210);
        int rightX = padX + leftW + gapX * 2;
        int rightW = Math.Clamp(availW - rightX - padX, 530, 720);
        int rightEdge = rightX + rightW;

        // Left column controls
        var lblTriggers = FindChild<XNALabel>("lblTriggers");
        var btnNew = FindChild<EditorButton>("btnNewTrigger");
        var btnDel = FindChild<EditorButton>("btnDeleteTrigger");
        var btnClone = FindChild<EditorButton>("btnCloneTrigger");
        var btnSort = FindChild<EditorButton>("btnSortOptions");

        lblTriggers.X = padX;
        lblTriggers.Y = padTop;

        btnNew.X = padX;
        btnNew.Y = lblTriggers.Bottom + 6;
        btnNew.Width = leftW;

        btnDel.X = padX;
        btnDel.Y = btnNew.Bottom + gapY;
        btnDel.Width = leftW;

        btnClone.X = padX;
        btnClone.Y = btnDel.Bottom + gapY;
        btnClone.Width = leftW;

        ddActions.X = padX;
        ddActions.Y = btnClone.Bottom + gapY;
        ddActions.Width = leftW;

        tbFilter.X = padX;
        tbFilter.Y = ddActions.Bottom + gapY;
        tbFilter.Width = leftW - Constants.UIButtonHeight;

        btnSort.X = tbFilter.Right;
        btnSort.Y = tbFilter.Y;

        lbTriggers.X = padX;
        lbTriggers.Y = tbFilter.Bottom;
        lbTriggers.Width = leftW;

        // Right column: properties
        var lblSelected = FindChild<XNALabel>("lblSelectedTrigger");
        var lblName = FindChild<XNALabel>("lblName");
        var lblHouse = FindChild<XNALabel>("lblHouse");
        var lblType = FindChild<XNALabel>("lblType");
        var lblAttached = FindChild<XNALabel>("lblAttachedTrigger");
        var lblColor = FindChild<XNALabel>("lblTriggerColor");
        var lblDiffs = FindChild<XNALabel>("lblDifficulties");
        var panelLine1 = FindChild<XNAPanel>("panelLine1");
        var panelLine2 = FindChild<XNAPanel>("panelLine2");

        lblSelected.X = rightX;
        lblSelected.Y = padTop;

        int labelColW = 112;
        int valX = rightX + labelColW;
        int valW = rightEdge - valX;

        // Row 1: Name + Folder
        int y = lblSelected.Bottom + 6;
        lblName.X = rightX;
        lblName.Y = y + 2;
        int folderDropW = Math.Clamp(rightW / 4, 130, 175);
        tiDdFolder.Width = folderDropW;
        tiDdFolder.X = rightEdge - folderDropW;
        tiDdFolder.Y = y;
        tiLblFolder.X = tiDdFolder.X - tiLblFolder.Width - 6;
        tiLblFolder.Y = y + 2;
        tbName.X = valX;
        tbName.Y = y;
        tbName.Width = Math.Max(140, tiLblFolder.X - valX - 10);

        // Row 2: House + Type
        y = tbName.Bottom + gapY;
        lblHouse.X = rightX;
        lblHouse.Y = y + 2;
        ddHouseType.X = valX;
        ddHouseType.Y = y;
        ddHouseType.Width = Math.Clamp(valW / 3, 145, 195);
        lblType.X = ddHouseType.Right + 12;
        lblType.Y = y + 2;
        ddType.X = lblType.Right + 8;
        ddType.Y = y;
        ddType.Width = Math.Max(140, rightEdge - ddType.X);

        // Row 3: Attached trigger + Color
        y = ddHouseType.Bottom + gapY;
        lblAttached.X = rightX;
        lblAttached.Y = y + 2;
        int colorDropW = folderDropW;
        ddTriggerColor.Width = colorDropW;
        ddTriggerColor.X = rightEdge - colorDropW;
        ddTriggerColor.Y = y;
        lblColor.X = ddTriggerColor.X - lblColor.Width - 6;
        lblColor.Y = y + 2;
        selAttachedTrigger.X = valX;
        selAttachedTrigger.Y = y;
        selAttachedTrigger.Width = Math.Max(140, lblColor.X - valX - 10);

        // Row 4: Flags + Difficulties on one compact row
        y = selAttachedTrigger.Bottom + gapY;
        chkDisabled.X = rightX;
        chkDisabled.Y = y;
        chkTransferable.X = chkDisabled.Right + 16;
        chkTransferable.Y = y;
        lblDiffs.Text = Translate(this, "TI.DifficultiesShort", "Difficulty:");
        lblDiffs.X = chkTransferable.Right + 20;
        lblDiffs.Y = y + 1;
        chkEasy.X = lblDiffs.Right + 10;
        chkEasy.Y = y;
        chkMedium.X = chkEasy.Right + 12;
        chkMedium.Y = y;
        chkHard.X = chkMedium.Right + 12;
        chkHard.Y = y;

        // Row 5: Note
        y = Math.Max(chkDisabled.Bottom, chkHard.Bottom) + gapY;
        tiLblNote.X = rightX;
        tiLblNote.Y = y + 2;
        tiTbNote.X = valX;
        tiTbNote.Y = y;
        tiTbNote.Width = valW;

        // Row 6: Read-only trigger sentence box
        y = tiTbNote.Bottom + gapY;
        int sentenceH = availH < 660 ? 48 : 58;
        tiPanelSentence.X = rightX;
        tiPanelSentence.Y = y;
        tiPanelSentence.Width = rightW;
        tiPanelSentence.Height = sentenceH;
        tiPanelSentence.Reflow();

        panelLine1.X = rightX;
        panelLine1.Y = tiPanelSentence.Bottom + 6;
        panelLine1.Width = rightW;

        // Split remaining vertical space between Events and Actions
        int remainingH = availH - (panelLine1.Bottom + 8) - padBottom;
        int listH = Math.Clamp((remainingH - 68) / 2, 112, 192);
        int listW = Math.Clamp(rightW * 38 / 100, 195, 275);
        int descH = Math.Clamp(listH * 42 / 100, 48, 84);

        // Events section
        var lblEvents = FindChild<XNALabel>("lblEvents");
        var btnAddEvent = FindChild<EditorButton>("btnAddEvent");
        var btnDeleteEvent = FindChild<EditorButton>("btnDeleteEvent");
        var btnCloneEvent = FindChild<EditorButton>("btnCloneEvent");
        var lblEventType = FindChild<XNALabel>("lblEventType");

        lblEvents.X = rightX;
        lblEvents.Y = panelLine1.Bottom + 6;
        lblEvents.Text = rightW < 620
            ? Translate(this, "TI.EventsShort", "Events:")
            : Translate(this, "TI.EventsFull", "Events of selected trigger:");

        int btnGap = 5;
        btnAddEvent.Width = TI_UseConditionGroups ? 84 : 96;
        btnAddEvent.X = lblEvents.Right + 8;
        btnAddEvent.Y = lblEvents.Y - 1;

        btnDeleteEvent.Width = TI_UseConditionGroups ? 92 : 96;
        btnDeleteEvent.X = btnAddEvent.Right + btnGap;
        btnDeleteEvent.Y = btnAddEvent.Y;

        btnCloneEvent.Width = TI_UseConditionGroups ? 86 : 96;
        btnCloneEvent.X = btnDeleteEvent.Right + btnGap;
        btnCloneEvent.Y = btnAddEvent.Y;

        tiBtnAddOr.Width = 48;
        tiBtnAddOr.X = btnCloneEvent.Right + btnGap;
        tiBtnAddOr.Y = btnAddEvent.Y;

        tiBtnToggleNot.Width = 46;
        tiBtnToggleNot.X = tiBtnAddOr.Right + btnGap;
        tiBtnToggleNot.Y = btnAddEvent.Y;

        lbEvents.X = rightX;
        lbEvents.Y = btnAddEvent.Bottom + 6;
        lbEvents.Width = listW;
        lbEvents.Height = listH;

        int detailX = lbEvents.Right + 10;
        lblEventType.X = detailX;
        lblEventType.Y = lbEvents.Y + 2;
        selEventType.X = lblEventType.Right + 8;
        selEventType.Y = lbEvents.Y;
        selEventType.Width = Math.Max(140, rightEdge - selEventType.X);

        panelEventDescription.X = detailX;
        panelEventDescription.Y = selEventType.Bottom + gapY;
        panelEventDescription.Width = rightEdge - detailX;
        panelEventDescription.Height = descH;

        panelEventParameters.X = detailX;
        panelEventParameters.Y = panelEventDescription.Bottom + gapY;
        panelEventParameters.Width = rightEdge - detailX;
        panelEventParameters.Height = Math.Max(48, lbEvents.Bottom - panelEventParameters.Y);
        panelEventParameters.LayoutRows();

        panelLine2.X = rightX;
        panelLine2.Y = lbEvents.Bottom + 8;
        panelLine2.Width = rightW;

        // Actions section
        var lblActions = FindChild<XNALabel>("lblActions");
        var btnAddAction = FindChild<EditorButton>("btnAddAction");
        var btnDeleteAction = FindChild<EditorButton>("btnDeleteAction");
        var btnCloneAction = FindChild<EditorButton>("btnCloneAction");
        var lblActionType = FindChild<XNALabel>("lblActionType");

        lblActions.X = rightX;
        lblActions.Y = panelLine2.Bottom + 6;

        btnAddAction.Width = 96;
        btnAddAction.X = btnAddEvent.X;
        btnAddAction.Y = lblActions.Y - 1;

        btnDeleteAction.Width = 96;
        btnDeleteAction.X = btnAddAction.Right + 6;
        btnDeleteAction.Y = btnAddAction.Y;

        btnCloneAction.Width = 96;
        btnCloneAction.X = btnDeleteAction.Right + 6;
        btnCloneAction.Y = btnAddAction.Y;

        lbActions.X = rightX;
        lbActions.Y = btnAddAction.Bottom + 6;
        lbActions.Width = listW;
        lbActions.Height = listH;

        lblActionType.X = detailX;
        lblActionType.Y = lbActions.Y + 2;
        selActionType.X = lblActionType.Right + 8;
        selActionType.Y = lbActions.Y;
        selActionType.Width = Math.Max(140, rightEdge - selActionType.X);

        panelActionDescription.X = detailX;
        panelActionDescription.Y = selActionType.Bottom + gapY;
        panelActionDescription.Width = rightEdge - detailX;
        panelActionDescription.Height = descH;

        panelActionParameters.X = detailX;
        panelActionParameters.Y = panelActionDescription.Bottom + gapY;
        panelActionParameters.Width = rightEdge - detailX;
        panelActionParameters.Height = Math.Max(48, lbActions.Bottom - panelActionParameters.Y);
        panelActionParameters.LayoutRows();

        // Finalize window size and left listbox height
        Width = rightEdge + padX;
        Height = lbActions.Bottom + padBottom;
        lbTriggers.Height = Math.Max(100, Height - lbTriggers.Y - padBottom);

        if (btnClose != null)
            btnClose.X = Width - btnClose.Width;

        CenterOnParent();
        ConstrainPosition();
    }

    #region Trigger list, folders, notes, drag-and-drop, and search

    private void TI_InvalidateSearchCache(Trigger trigger = null)
    {
        if (trigger == null)
            tiSearchCache.Clear();
        else
            tiSearchCache.Remove(trigger);
    }

    private IEnumerable<Trigger> TI_SortTriggers(IEnumerable<Trigger> source)
    {
        return TriggerSortMode switch
        {
            TriggerSortMode.Color => source.OrderBy(t => t.EditorColor).ThenBy(t => t.ID),
            TriggerSortMode.Name => source.OrderBy(t => t.Name).ThenBy(t => t.ID),
            TriggerSortMode.ColorThenName => source.OrderBy(t => t.EditorColor).ThenBy(t => t.Name),
            _ => source.OrderBy(t => t.ID)
        };
    }

    private bool TI_ListTriggers()
    {
        var previousTrigger = editedTrigger;
        lbTriggers.SelectedIndexChanged -= LbTriggers_SelectedIndexChanged;
        lbTriggers.Clear();

        string query = (tbFilter.Text != string.Empty && tbFilter.Text != tbFilter.Suggestion) ? tbFilter.Text.Trim() : string.Empty;
        bool isFiltering = !string.IsNullOrEmpty(query);

        IEnumerable<Trigger> matching = map.Triggers;
        if (isFiltering)
        {
            tiSearchCache.Clear(); // Attachments and names can change outside this window.
            var attachIndex = TriggerAttachmentSummary.BuildMapIndex(map);
            matching = map.Triggers.Where(t =>
            {
                if (!tiSearchCache.TryGetValue(t, out string blob))
                {
                    attachIndex.TryGetValue(t, out var att);
                    blob = TITriggerSearch.BuildSearchText(map, t, tiSentenceFormatter, att);
                    tiSearchCache[t] = blob;
                }
                return TITriggerSearch.Matches(blob, query);
            });
        }

        var filteredList = matching.ToList();
        var folders = map.TIMetadata.Folders;

        if (folders.Count == 0)
        {
            // Old maps without folders open completely unsorted/flat as before
            foreach (var trigger in TI_SortTriggers(filteredList))
                TI_AddTriggerListItem(trigger, indented: false);
        }
        else
        {
            var folderColor = new Color(215, 200, 120);
            var ungroupedHeaderColor = UISettings.ActiveSettings.SubtleTextColor;

            foreach (string folderName in folders)
            {
                var inFolder = TI_SortTriggers(filteredList.Where(t =>
                    string.Equals(map.TIMetadata.GetFolder(t), folderName, StringComparison.OrdinalIgnoreCase))).ToList();

                if (isFiltering && inFolder.Count == 0)
                    continue;

                bool collapsed = !isFiltering && tiCollapsedFolders.Contains(folderName);
                string prefix = collapsed ? "[+] " : "[-] ";
                lbTriggers.AddItem(new XNAListBoxItem
                {
                    Text = $"{prefix}{folderName} ({inFolder.Count})",
                    Tag = new TIFolderRowTag { FolderName = folderName },
                    TextColor = folderColor
                });

                if (!collapsed)
                {
                    foreach (var trigger in inFolder)
                        TI_AddTriggerListItem(trigger, indented: true);
                }
            }

            var ungrouped = TI_SortTriggers(filteredList.Where(t => string.IsNullOrEmpty(map.TIMetadata.GetFolder(t)))).ToList();
            if (!isFiltering || ungrouped.Count > 0)
            {
                lbTriggers.AddItem(new XNAListBoxItem
                {
                    Text = $"-- Ungrouped ({ungrouped.Count}) --",
                    Tag = new TIFolderRowTag { FolderName = null },
                    TextColor = ungroupedHeaderColor
                });

                foreach (var trigger in ungrouped)
                    TI_AddTriggerListItem(trigger, indented: false);
            }
        }

        // Restore selection if previous trigger is still visible
        if (previousTrigger != null)
        {
            int idx = lbTriggers.Items.FindIndex(item => ReferenceEquals(item.Tag, previousTrigger));
            if (idx >= 0)
                lbTriggers.SelectedIndex = idx;
        }

        lbTriggers.SelectedIndexChanged += LbTriggers_SelectedIndexChanged;

        if (lbTriggers.SelectedItem?.Tag is Trigger selected)
            EditTrigger(selected);
        else if (previousTrigger != null && map.Triggers.Contains(previousTrigger) && !isFiltering)
            EditTrigger(previousTrigger);
        else
            EditTrigger(null);

        if (isFiltering)
            lbTriggers.TopIndex = 0;

        TI_RefreshFolderDropdown();
        return true;
    }

    private void TI_AddTriggerListItem(Trigger trigger, bool indented)
    {
        string displayName = string.IsNullOrEmpty(trigger.Name) ? $"({trigger.ID})" : trigger.Name;
        lbTriggers.AddItem(new XNAListBoxItem
        {
            Text = displayName,
            Tag = trigger,
            Texture = indented ? tiIndentSpacer : null,
            TextColor = trigger.EditorColor == null ? lbTriggers.DefaultItemColor : trigger.XNAColor
        });
    }

    private bool TI_OnTriggerListSelectionChanged()
    {
        if (lbTriggers.SelectedItem == null)
        {
            EditTrigger(null);
            return true;
        }

        if (lbTriggers.SelectedItem.Tag is TIFolderRowTag)
        {
            // Keep current edited trigger open when clicking folder headers
            return true;
        }

        EditTrigger((Trigger)lbTriggers.SelectedItem.Tag);
        return true;
    }

    private bool TI_SelectTrigger(Trigger trigger, bool reveal)
    {
        if (trigger == null)
        {
            lbTriggers.SelectedIndex = -1;
            return true;
        }

        if (reveal)
        {
            if (tbFilter.Text != tbFilter.Suggestion && !string.IsNullOrEmpty(tbFilter.Text))
                tbFilter.Text = tbFilter.Suggestion;

            string folder = map.TIMetadata.GetFolder(trigger);
            if (!string.IsNullOrEmpty(folder) && tiCollapsedFolders.Remove(folder))
                ListTriggers();
        }

        int index = lbTriggers.Items.FindIndex(item => ReferenceEquals(item.Tag, trigger));
        lbTriggers.SelectedIndex = index;
        if (lbTriggers.SelectedItem != null)
            lbTriggers.ScrollToSelectedElement();
        return true;
    }

    private void TI_OnTriggerNameChanged()
    {
        if (editedTrigger == null)
            return;

        if (lbTriggers.SelectedItem != null && ReferenceEquals(lbTriggers.SelectedItem.Tag, editedTrigger))
        {
            string displayName = string.IsNullOrEmpty(editedTrigger.Name) ? $"({editedTrigger.ID})" : editedTrigger.Name;
            lbTriggers.SelectedItem.Text = displayName;
        }

        TI_InvalidateSearchCache(editedTrigger);
        TI_RefreshSentence();
    }

    private void TI_LbTriggers_RightClick(object sender, InputEventArgs e)
    {
        lbTriggers.OnMouseLeftDown(new InputEventArgs());
        if (lbTriggers.SelectedItem?.Tag is TIFolderRowTag folderTag)
        {
            tiContextMenuFolderName = folderTag.FolderName;
            triggerContextMenu.Disable();
            tiFolderContextMenu.Open(GetCursorPoint());
        }
        else
        {
            tiFolderContextMenu.Disable();
            triggerContextMenu.Open(GetCursorPoint());
        }
    }

    private void TI_LbTriggers_MouseLeftDown(object sender, InputEventArgs e)
    {
        tiIsDraggingTrigger = false;
        tiDragCandidate = null;

        if (lbTriggers.HoveredItem?.Tag is Trigger trigger)
        {
            tiDragCandidate = trigger;
            tiDragStartPoint = GetCursorPoint();
        }
    }

    private void TI_LbTriggers_MouseMove(object sender, EventArgs e)
    {
        if (tiDragCandidate == null)
            return;

        if (!Cursor.LeftDown)
        {
            tiDragCandidate = null;
            tiIsDraggingTrigger = false;
            return;
        }

        var pt = GetCursorPoint();
        if (Math.Abs(pt.Y - tiDragStartPoint.Y) > 6 || Math.Abs(pt.X - tiDragStartPoint.X) > 6)
            tiIsDraggingTrigger = true;
    }

    private void TI_LbTriggers_LeftClick(object sender, InputEventArgs e)
    {
        if (tiIsDraggingTrigger && tiDragCandidate != null)
        {
            var dragged = tiDragCandidate;
            tiDragCandidate = null;
            tiIsDraggingTrigger = false;

            if (map.TIMetadata.Folders.Count > 0 && lbTriggers.HoveredItem != null)
            {
                string targetFolder = null;
                bool validDrop = false;

                if (lbTriggers.HoveredItem.Tag is TIFolderRowTag folderTag)
                {
                    targetFolder = folderTag.FolderName;
                    validDrop = true;
                }
                else if (lbTriggers.HoveredItem.Tag is Trigger hoveredTrigger && !ReferenceEquals(hoveredTrigger, dragged))
                {
                    targetFolder = map.TIMetadata.GetFolder(hoveredTrigger);
                    validDrop = true;
                }

                if (validDrop)
                {
                    map.TIMetadata.SetFolder(dragged, targetFolder);
                    if (!string.IsNullOrEmpty(targetFolder))
                        tiCollapsedFolders.Remove(targetFolder);
                    TI_InvalidateSearchCache(dragged);
                    ListTriggers();
                    SelectTrigger(dragged, reveal: false);
                    return;
                }
            }
        }

        tiDragCandidate = null;
        tiIsDraggingTrigger = false;

        // Single-click folder header toggles collapse/expand
        if (lbTriggers.SelectedItem?.Tag is TIFolderRowTag clickedFolder && !clickedFolder.IsUngroupedHeader)
        {
            if (!tiCollapsedFolders.Add(clickedFolder.FolderName))
                tiCollapsedFolders.Remove(clickedFolder.FolderName);
            ListTriggers();
        }
    }

    private void TI_RefreshFolderDropdown()
    {
        if (tiDdFolder == null)
            return;

        tiSuppressFolderDropdown = true;
        tiDdFolder.Items.Clear();
        tiDdFolder.AddItem(new XNADropDownItem { Text = Translate(this, "TI.NoFolder", "(None)"), Tag = string.Empty });
        foreach (string folder in map.TIMetadata.Folders)
            tiDdFolder.AddItem(new XNADropDownItem { Text = folder, Tag = folder });
        tiDdFolder.AddItem(new XNADropDownItem { Text = Translate(this, "TI.NewFolderOption", "+ New folder..."), Tag = null });

        if (editedTrigger == null)
        {
            tiDdFolder.SelectedIndex = -1;
            tiDdFolder.AllowDropDown = false;
        }
        else
        {
            tiDdFolder.AllowDropDown = true;
            string current = map.TIMetadata.GetFolder(editedTrigger);
            int idx = string.IsNullOrEmpty(current)
                ? 0
                : tiDdFolder.Items.FindIndex(i => i.Tag is string s && string.Equals(s, current, StringComparison.OrdinalIgnoreCase));
            tiDdFolder.SelectedIndex = idx >= 0 ? idx : 0;
        }

        tiSuppressFolderDropdown = false;
    }

    private void TI_DdFolder_SelectedIndexChanged(object sender, EventArgs e)
    {
        if (tiSuppressFolderDropdown || editedTrigger == null || tiDdFolder.SelectedItem == null)
            return;

        if (tiDdFolder.SelectedItem.Tag == null)
        {
            TI_OpenFolderPrompt(TIFolderPromptAction.CreateAndMoveTrigger, targetTrigger: editedTrigger);
            return;
        }

        string selectedFolder = (string)tiDdFolder.SelectedItem.Tag;
        map.TIMetadata.SetFolder(editedTrigger, selectedFolder);
        if (!string.IsNullOrEmpty(selectedFolder))
            tiCollapsedFolders.Remove(selectedFolder);
        TI_InvalidateSearchCache(editedTrigger);
        ListTriggers();
        SelectTrigger(editedTrigger, reveal: false);
    }

    private void TI_TbNote_TextChanged(object sender, EventArgs e)
    {
        if (tiSuppressNoteChange || editedTrigger == null)
            return;

        string text = tiTbNote.Text == tiTbNote.Suggestion ? string.Empty : tiTbNote.Text;
        map.TIMetadata.SetNote(editedTrigger, text);
        TI_InvalidateSearchCache(editedTrigger);
    }

    private void TI_OpenFolderPrompt(TIFolderPromptAction action, string initialName = "", Trigger targetTrigger = null)
    {
        tiFolderPromptAction = action;
        tiFolderPromptTargetName = initialName;
        tiFolderPromptTargetTrigger = targetTrigger;

        string prompt = action switch
        {
            TIFolderPromptAction.RenameFolder => Translate(this, "TI.RenameFolderPrompt", "Enter new name for folder:"),
            _ => Translate(this, "TI.NewFolderPrompt", "Enter a name for the new trigger folder:")
        };

        tiFolderNameWindow.Open(prompt, action == TIFolderPromptAction.RenameFolder ? initialName : string.Empty);
    }

    private void TI_FolderNameWindow_Hidden(object sender, EventArgs e)
    {
        if (!tiFolderNameWindow.Confirmed)
        {
            TI_RefreshFolderDropdown();
            return;
        }

        string name = tiFolderNameWindow.EnteredName;
        switch (tiFolderPromptAction)
        {
            case TIFolderPromptAction.CreateEmptyFolder:
                map.TIMetadata.AddFolder(name);
                break;

            case TIFolderPromptAction.CreateAndMoveTrigger:
                map.TIMetadata.AddFolder(name);
                if (tiFolderPromptTargetTrigger != null)
                {
                    map.TIMetadata.SetFolder(tiFolderPromptTargetTrigger, name);
                    tiCollapsedFolders.Remove(name);
                }
                break;

            case TIFolderPromptAction.RenameFolder:
                if (!string.IsNullOrEmpty(tiFolderPromptTargetName))
                {
                    bool wasCollapsed = tiCollapsedFolders.Remove(tiFolderPromptTargetName);
                    if (map.TIMetadata.RenameFolder(tiFolderPromptTargetName, name) && wasCollapsed)
                        tiCollapsedFolders.Add(name);
                }
                break;
        }

        TI_InvalidateSearchCache();
        ListTriggers();
        if (editedTrigger != null)
            SelectTrigger(editedTrigger, reveal: false);
    }

    private void TI_OpenMoveFolderMenuForSelected()
    {
        if (editedTrigger == null)
            return;

        var target = editedTrigger;
        tiMoveFolderContextMenu.ClearItems();
        tiMoveFolderContextMenu.AddItem(Translate(this, "TI.NoFolder", "(None)"), () => TI_MoveTriggerToFolder(target, null));
        foreach (string folder in map.TIMetadata.Folders)
        {
            string f = folder;
            tiMoveFolderContextMenu.AddItem(f, () => TI_MoveTriggerToFolder(target, f));
        }
        tiMoveFolderContextMenu.AddItem(Translate(this, "TI.NewFolder", "New Folder..."),
            () => TI_OpenFolderPrompt(TIFolderPromptAction.CreateAndMoveTrigger, targetTrigger: target));
        tiMoveFolderContextMenu.Open(GetCursorPoint());
    }

    private void TI_MoveTriggerToFolder(Trigger trigger, string folder)
    {
        map.TIMetadata.SetFolder(trigger, folder);
        if (!string.IsNullOrEmpty(folder))
            tiCollapsedFolders.Remove(folder);
        TI_InvalidateSearchCache(trigger);
        ListTriggers();
        SelectTrigger(trigger, reveal: false);
    }

    private void TI_NewTriggerInContextFolder()
    {
        string folder = tiContextMenuFolderName;
        if (string.IsNullOrEmpty(folder))
            return;

        BtnNewTrigger_LeftClick(this, EventArgs.Empty);
        if (editedTrigger != null)
        {
            map.TIMetadata.SetFolder(editedTrigger, folder);
            tiCollapsedFolders.Remove(folder);
            TI_InvalidateSearchCache(editedTrigger);
            ListTriggers();
            SelectTrigger(editedTrigger, reveal: false);
            WindowManager.SelectedControl = tbName;
            tbName.SetSelection(0, tbName.Text.Length);
        }
    }

    private void TI_DeleteContextFolder()
    {
        if (string.IsNullOrEmpty(tiContextMenuFolderName))
            return;

        tiCollapsedFolders.Remove(tiContextMenuFolderName);
        map.TIMetadata.RemoveFolder(tiContextMenuFolderName);
        TI_InvalidateSearchCache();
        ListTriggers();
    }

    private void TI_ExpandAllFolders()
    {
        tiCollapsedFolders.Clear();
        ListTriggers();
    }

    private void TI_CollapseAllFolders()
    {
        foreach (string f in map.TIMetadata.Folders)
            tiCollapsedFolders.Add(f);
        ListTriggers();
    }

    private void TI_OnTriggerCloned(Trigger source, Trigger clone)
    {
        map.TIMetadata.CopyMetadata(source, clone);
        TI_InvalidateSearchCache(clone);
    }

    private void TI_OnTriggerDeleted(Trigger deleted)
    {
        map.TIMetadata.RemoveTrigger(deleted);
        TI_InvalidateSearchCache(deleted);
    }

    #endregion

    #region Trigger sentence preview and edit sync

    private void TI_OnEditTrigger(Trigger trigger)
    {
        if (tiTbNote == null || tiPanelSentence == null)
            return;

        TI_RefreshFolderDropdown();

        tiSuppressNoteChange = true;
        if (trigger == null)
        {
            tiTbNote.Text = tiTbNote.Suggestion;
            tiTbNote.InputEnabled = false;
            tiPanelSentence.SetSentence(Translate(this, "TI.NoTriggerSelected", "Select a trigger to see its plain-English summary."), isEmptyPlaceholder: true);
        }
        else
        {
            string note = map.TIMetadata.GetNote(trigger);
            tiTbNote.InputEnabled = true;
            tiTbNote.Text = string.IsNullOrEmpty(note) ? tiTbNote.Suggestion : note;
            TI_RefreshSentence();
        }
        tiSuppressNoteChange = false;
    }

    private void TI_RefreshSentence()
    {
        if (tiPanelSentence == null || tiSentenceFormatter == null)
            return;

        if (editedTrigger == null)
        {
            tiPanelSentence.SetSentence(Translate(this, "TI.NoTriggerSelected", "Select a trigger to see its plain-English summary."), isEmptyPlaceholder: true);
            return;
        }

        // Refresh list item text for currently selected event/action when parameters change
        TI_RefreshEventAndActionRowTexts();
        string sentence = tiSentenceFormatter.FormatTrigger(map, editedTrigger);
        tiPanelSentence.SetSentence(sentence);
        TI_InvalidateSearchCache(editedTrigger);
    }

    private string TI_FormatListItemWithSummary(XNAListBox listBox, string prefix, int id, string typeName, string summary, bool indented)
    {
        string full = string.IsNullOrEmpty(summary)
            ? $"{prefix}{id} {typeName}"
            : $"{prefix}{id} {typeName}: {summary}";

        int maxWidth = listBox.Width - 28 - (indented ? 18 : 0);
        if (maxWidth < 40)
            return full;

        if (Renderer.GetTextDimensions(full, listBox.FontIndex).X <= maxWidth)
            return full;

        // If the type name itself is long, prefer keeping ID + shortened name + summary so identical actions stay distinguishable
        if (!string.IsNullOrEmpty(summary))
        {
            string head = $"{prefix}{id} ";
            string tail = $": {summary}";
            float headW = Renderer.GetTextDimensions(head, listBox.FontIndex).X;
            float tailW = Renderer.GetTextDimensions(tail, listBox.FontIndex).X;
            if (headW + tailW + 30 < maxWidth)
            {
                string shortName = TI_TruncateToWidth(typeName, listBox.FontIndex, maxWidth - headW - tailW);
                return head + shortName + tail;
            }

            // Prefer showing the distinguishing parameter summary (give it most of the row width)
            string compactHead = $"{prefix}{id}: ";
            float compactHeadW = Renderer.GetTextDimensions(compactHead, listBox.FontIndex).X;
            if (compactHeadW + tailW <= maxWidth)
            {
                string shortName = TI_TruncateToWidth(typeName, listBox.FontIndex, maxWidth - headW - tailW);
                if (!string.IsNullOrEmpty(shortName) && shortName.Length >= 9)
                    return head + shortName + tail;
                return compactHead + summary;
            }

            // Summary itself is wide: use compact "706: " prefix so the full team/trigger/waypoint fits
            return compactHead + TI_TruncateToWidth(summary, listBox.FontIndex, maxWidth - compactHeadW);
        }

        return TI_TruncateToWidth(full, listBox.FontIndex, maxWidth);
    }

    private static string TI_TruncateToWidth(string text, int fontIndex, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 8f)
            return string.Empty;

        if (Renderer.GetTextDimensions(text, fontIndex).X <= maxWidth)
            return text;

        const string ellipsis = "...";
        float ellipsisW = Renderer.GetTextDimensions(ellipsis, fontIndex).X;
        if (maxWidth <= ellipsisW)
            return ellipsis;

        int lo = 0;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Renderer.GetTextDimensions(text[..mid], fontIndex).X + ellipsisW <= maxWidth)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo <= 0 ? ellipsis : text[..lo].TrimEnd() + ellipsis;
    }

    private string TI_BuildEventRowText(TriggerCondition cond, string prefix, bool indented)
    {
        var eventType = map.EditorConfig.TriggerEventTypes.GetValueOrDefault(cond.ConditionIndex);
        string typeName = eventType == null
            ? Translate(this, "UnknownEventName", "Unknown")
            : eventType.Name;
        string summary = TriggerSentenceFormatter.FormatEventShortSummary(map, editedTrigger, cond);
        return TI_FormatListItemWithSummary(lbEvents, prefix, cond.ConditionIndex, typeName, summary, indented);
    }

    private string TI_BuildActionRowText(TriggerAction action)
    {
        var actionType = map.EditorConfig.TriggerActionTypes.GetValueOrDefault(action.ActionIndex);
        string typeName = actionType == null
            ? Translate(this, "UnknownActionType", "Unknown")
            : actionType.Name;
        string summary = TriggerSentenceFormatter.FormatActionShortSummary(map, editedTrigger, action);
        return TI_FormatListItemWithSummary(lbActions, string.Empty, action.ActionIndex, typeName, summary, indented: false);
    }

    private bool TI_AddAction(TriggerAction action)
    {
        lbActions.AddItem(new XNAListBoxItem
        {
            Text = TI_BuildActionRowText(action),
            Tag = action
        });
        return true;
    }

    private void TI_RefreshEventAndActionRowTexts()
    {
        if (editedTrigger == null)
            return;

        if (lbActions.SelectedItem?.Tag is TriggerAction selectedAction)
            lbActions.SelectedItem.Text = TI_BuildActionRowText(selectedAction);

        if (lbEvents.SelectedItem?.Tag is TriggerCondition selectedCond)
        {
            string prefix = string.Empty;
            if (TI_UseConditionGroups)
            {
                var row = TI_GetSelectedConditionRow();
                if (row != null)
                {
                    if (row.NotCount > 1)
                        prefix = $"[NOT x{row.NotCount}!] ";
                    else if (row.NotCount == 1)
                        prefix = "[NOT] ";
                }
            }
            lbEvents.SelectedItem.Text = TI_BuildEventRowText(selectedCond, prefix, indented: TI_UseConditionGroups);
        }
    }

    #endregion

    #region Grouped AND / OR / NOT condition UI

    private bool TI_PopulateEvents()
    {
        if (!TI_UseConditionGroups)
            return false;

        tiEventRows.Clear();
        lbEvents.Clear();

        if (editedTrigger == null || editedTrigger.Conditions.Count == 0)
            return true;

        var parsed = TIConditionGroups.Parse(editedTrigger.Conditions);
        var andHeaderColor = new Color(130, 195, 230);
        var orHeaderColor = new Color(240, 185, 95);
        var notItemColor = new Color(255, 195, 130);
        var warningColor = new Color(255, 115, 115);

        for (int g = 0; g < parsed.Groups.Count; g++)
        {
            var group = parsed.Groups[g];
            string headerText = g == 0
                ? (parsed.HasOr ? $"AND - Group {g + 1}" : "AND (all must match)")
                : $"OR - Group {g + 1}";

            var headerInfo = new TIEventRowInfo { Kind = TIEventRowKind.GroupHeader, GroupIndex = g };
            tiEventRows.Add(headerInfo);
            lbEvents.AddItem(new XNAListBoxItem
            {
                Text = headerText,
                Tag = headerInfo,
                TextColor = g == 0 ? andHeaderColor : orHeaderColor
            });

            if (group.IsEmpty)
            {
                var emptyInfo = new TIEventRowInfo { Kind = TIEventRowKind.EmptyGroupWarning, GroupIndex = g };
                tiEventRows.Add(emptyInfo);
                lbEvents.AddItem(new XNAListBoxItem
                {
                    Text = "(empty group - extra OR!)",
                    Tag = emptyInfo,
                    Texture = tiIndentSpacer,
                    TextColor = warningColor
                });
                continue;
            }

            for (int i = 0; i < group.Items.Count; i++)
            {
                var item = group.Items[i];
                if (item.IsDanglingNot)
                {
                    var danglingInfo = new TIEventRowInfo
                    {
                        Kind = TIEventRowKind.DanglingNotWarning,
                        GroupIndex = g,
                        ItemIndex = i,
                        NotCount = item.NotCount
                    };
                    tiEventRows.Add(danglingInfo);
                    lbEvents.AddItem(new XNAListBoxItem
                    {
                        Text = item.NotCount > 1 ? $"[dangling NOT x{item.NotCount}!]" : "[dangling NOT!]",
                        Tag = danglingInfo,
                        Texture = tiIndentSpacer,
                        TextColor = warningColor
                    });
                    continue;
                }

                var cond = item.Condition;
                string prefix = string.Empty;
                Color? color = null;
                if (item.IsDoubleNegated)
                {
                    prefix = $"[NOT x{item.NotCount}!] ";
                    color = warningColor;
                }
                else if (item.IsNegated)
                {
                    prefix = "[NOT] ";
                    color = notItemColor;
                }

                var condInfo = new TIEventRowInfo
                {
                    Kind = TIEventRowKind.Condition,
                    GroupIndex = g,
                    ItemIndex = i,
                    Condition = cond,
                    NotCount = item.NotCount
                };
                tiEventRows.Add(condInfo);
                lbEvents.AddItem(new XNAListBoxItem
                {
                    Text = TI_BuildEventRowText(cond, prefix, indented: true),
                    Tag = cond, // Keep TriggerCondition in Tag so stock parameter handlers work unchanged
                    Texture = tiIndentSpacer,
                    TextColor = color ?? lbEvents.DefaultItemColor
                });
            }
        }

        // Auto-select first real condition if nothing selected
        int firstCondRow = tiEventRows.FindIndex(r => r.Kind == TIEventRowKind.Condition);
        if (firstCondRow >= 0)
            lbEvents.SelectedIndex = firstCondRow;

        return true;
    }

    private TIEventRowInfo TI_GetSelectedEventRow()
    {
        if (!TI_UseConditionGroups || lbEvents.SelectedIndex < 0 || lbEvents.SelectedIndex >= tiEventRows.Count)
            return null;

        return tiEventRows[lbEvents.SelectedIndex];
    }

    private TIEventRowInfo TI_GetSelectedConditionRow()
    {
        var row = TI_GetSelectedEventRow();
        return row != null && row.Kind == TIEventRowKind.Condition ? row : null;
    }

    private bool TI_HandleEventSelectionChanged()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedEventRow();
        if (row == null || row.Kind == TIEventRowKind.Condition)
            return false; // Let stock handler display the condition's parameters

        selEventType.LeftClick -= SelEventType_LeftClick;
        panelEventParameters.ClearParameters();
        ctxEventParameterPresetValues.Disable();

        switch (row.Kind)
        {
            case TIEventRowKind.GroupHeader:
                selEventType.Text = row.GroupIndex == 0 ? "AND Group" : "OR Group";
                panelEventDescription.Text = row.GroupIndex == 0
                    ? "All events in this group must be true. Use '+ OR' to add an alternative group."
                    : "Alternative condition group (event 705 OR). The trigger fires if all events in any group are true.";
                break;

            case TIEventRowKind.EmptyGroupWarning:
                selEventType.Text = "Empty OR group (705)";
                panelEventDescription.Text = "This map has an OR with no events on one side (leading, trailing, or consecutive OR). Press Delete to remove the extra OR.";
                break;

            case TIEventRowKind.DanglingNotWarning:
                selEventType.Text = "Dangling NOT (706)";
                panelEventDescription.Text = "This map has a NOT with no event after it. Press Delete to remove it.";
                break;
        }

        return true;
    }

    private void TI_SelectConditionInList(TriggerCondition condition)
    {
        if (condition == null)
            return;

        int rowIdx = tiEventRows.FindIndex(r => ReferenceEquals(r.Condition, condition));
        if (rowIdx >= 0)
        {
            lbEvents.SelectedIndex = rowIdx;
            lbEvents.ScrollToSelectedElement();
        }
    }

    private void TI_BtnAddOr_LeftClick(object sender, EventArgs e)
    {
        TI_OpenAddEvent(newOrGroup: true);
    }

    private void TI_BtnToggleNot_LeftClick(object sender, EventArgs e)
    {
        TI_ToggleNotOnSelected();
    }

    private bool TI_OnBtnAddEvent()
    {
        if (!TI_UseConditionGroups)
            return false;

        TI_OpenAddEvent(newOrGroup: false);
        return true;
    }

    private Trigger tiPickerTrigger;
    private TriggerCondition[] tiPickerConditions;
    private TriggerCondition tiPickerTarget;

    private void TI_BeginEventPick(TriggerCondition target)
    {
        tiPickerTrigger = editedTrigger;
        tiPickerConditions = editedTrigger.Conditions.ToArray();
        tiPickerTarget = target;
    }

    private bool TI_HasRoom(int additional)
    {
        if (editedTrigger.Conditions.Count + additional <= 32)
            return true;
        EditorMessageBox.Show(WindowManager, "Event limit",
            "The game remembers 32 events per trigger, including OR and NOT. Split this trigger to add more.", MessageBoxButtons.OK);
        return false;
    }

    private void TI_OpenAddEvent(bool newOrGroup)
    {
        if (editedTrigger == null)
            return;

        var row = TI_GetSelectedEventRow();
        TI_BeginEventPick(null);
        tiAddingToNewOrGroup = newOrGroup;
        tiAddTargetGroupIndex = row != null ? row.GroupIndex : Math.Max(0, TIConditionGroups.Parse(editedTrigger.Conditions).Groups.Count - 1);

        selectEventWindow.IsAddingNew = true;
        selectEventWindow.Open(null);
    }

    private bool TI_OnEventWindowHidden()
    {
        if (!TI_UseConditionGroups)
            return false;

        if (editedTrigger == null || selectEventWindow.SelectedObject == null)
            return true;

        if (editedTrigger != tiPickerTrigger || !map.Triggers.Contains(editedTrigger) ||
            !editedTrigger.Conditions.SequenceEqual(tiPickerConditions) ||
            (!selectEventWindow.IsAddingNew && TI_GetSelectedConditionRow()?.Condition != tiPickerTarget))
            return true;
        if (selectEventWindow.IsAddingNew && !TI_HasRoom(tiAddingToNewOrGroup && editedTrigger.Conditions.Count > 0 ? 2 : 1))
            return true;
        TriggerEventType triggerEventType = selectEventWindow.SelectedObject;
        if (triggerEventType.ID is TIConditionGroups.OrEventId or TIConditionGroups.NotEventId)
            return true;

        if (selectEventWindow.IsAddingNew)
        {
            var condition = new TriggerCondition(triggerEventType);
            SetTriggerEventHardcodedParameters(condition);

            if (tiAddingToNewOrGroup && condition.ConditionIndex != TIConditionGroups.OrEventId)
                TIConditionGroups.AddNewOrGroup(editedTrigger.Conditions, condition, tiAddTargetGroupIndex);
            else if (condition.ConditionIndex == TIConditionGroups.OrEventId || condition.ConditionIndex == TIConditionGroups.NotEventId)
                editedTrigger.Conditions.Add(condition);
            else
                TIConditionGroups.AddEventToGroup(editedTrigger.Conditions, tiAddTargetGroupIndex, condition);

            EditTrigger(editedTrigger);
            TI_SelectConditionInList(condition);

            if (panelEventParameters.ParameterIndices.Any())
            {
                if (UserSettings.Instance.SmartScriptActionDefaultValues)
                {
                    SetDefaultParametersForNewTriggerEvent(condition);
                    EditTrigger(editedTrigger);
                    TI_SelectConditionInList(condition);
                }

                int firstParameterIndex = panelEventParameters.ParameterIndices.First();
                if (UserSettings.Instance.QuickTriggerParameterSelection &&
                    IsEventParameterEligibleForQuickSelection(firstParameterIndex))
                {
                    SelectEventParameterPreset(firstParameterIndex);
                }
            }
        }
        else
        {
            var row = TI_GetSelectedConditionRow();
            if (row == null)
                return true;

            row.Condition.ConditionIndex = triggerEventType.ID;
            SetTriggerEventHardcodedParameters(row.Condition);
            EditTrigger(editedTrigger);
            TI_SelectConditionInList(row.Condition);
        }

        return true;
    }

    private bool TI_OnSelEventTypeLeftClick()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return true;

        TI_BeginEventPick(row.Condition);
        selectEventWindow.IsAddingNew = false;
        selectEventWindow.Open(GetTriggerEventType(row.Condition.ConditionIndex));
        return true;
    }

    private bool TI_OnEventTypeMouseScrolled()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return true;

        int nextId = Cursor.ScrollWheelValue < 0 ? row.Condition.ConditionIndex + 1 : row.Condition.ConditionIndex - 1;
        if (nextId != TIConditionGroups.OrEventId && nextId != TIConditionGroups.NotEventId && map.EditorConfig.TriggerEventTypes.ContainsKey(nextId))
        {
            row.Condition.ConditionIndex = nextId;
            SetTriggerEventHardcodedParameters(row.Condition);
            EditTrigger(editedTrigger);
            TI_SelectConditionInList(row.Condition);
        }
        return true;
    }

    private void TI_ToggleNotOnSelected()
    {
        if (editedTrigger == null || !TI_UseConditionGroups)
            return;

        var row = TI_GetSelectedConditionRow();
        if (row == null)
            return;

        if (!TIConditionGroups.Parse(editedTrigger.Conditions).Groups[row.GroupIndex].Items[row.ItemIndex].IsNegated && !TI_HasRoom(1))
            return;
        var target = row.Condition;
        if (TIConditionGroups.ToggleNot(editedTrigger.Conditions, row.GroupIndex, row.ItemIndex))
        {
            EditTrigger(editedTrigger);
            TI_SelectConditionInList(target);
        }
    }

    private bool TI_CanDeleteSelectedEventRow()
    {
        var row = TI_GetSelectedEventRow();
        return editedTrigger != null && row != null && row.Kind != TIEventRowKind.GroupHeader;
    }

    private bool TI_OnBtnDeleteEvent()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedEventRow();
        if (editedTrigger == null || row == null)
            return true;

        bool changed = row.Kind switch
        {
            TIEventRowKind.Condition => TIConditionGroups.RemoveItem(editedTrigger.Conditions, row.GroupIndex, row.ItemIndex),
            TIEventRowKind.DanglingNotWarning => TIConditionGroups.RemoveItem(editedTrigger.Conditions, row.GroupIndex, row.ItemIndex),
            TIEventRowKind.EmptyGroupWarning => TIConditionGroups.RemoveEmptyGroup(editedTrigger.Conditions, row.GroupIndex),
            _ => false
        };

        if (changed)
            EditTrigger(editedTrigger);

        return true;
    }

    private bool TI_OnBtnCloneEvent()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return true;

        if (!TI_HasRoom(1 + TIConditionGroups.Parse(editedTrigger.Conditions).Groups[row.GroupIndex].Items[row.ItemIndex].NotCount))
            return true;
        var cloned = TIConditionGroups.CloneItem(editedTrigger.Conditions, row.GroupIndex, row.ItemIndex);
        if (cloned != null)
        {
            EditTrigger(editedTrigger);
            TI_SelectConditionInList(cloned);
        }
        return true;
    }

    private bool TI_CanMoveSelectedEvent(bool up)
    {
        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return false;

        var parsed = TIConditionGroups.Parse(editedTrigger.Conditions);
        if (up)
            return row.ItemIndex > 0 || row.GroupIndex > 0;
        return row.ItemIndex < parsed.Groups[row.GroupIndex].Items.Count - 1 || row.GroupIndex < parsed.Groups.Count - 1;
    }

    private bool TI_OnEventMoveUp()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return true;

        var target = row.Condition;
        if (TIConditionGroups.MoveItemUp(editedTrigger.Conditions, row.GroupIndex, row.ItemIndex))
        {
            EditTrigger(editedTrigger);
            TI_SelectConditionInList(target);
        }
        return true;
    }

    private bool TI_OnEventMoveDown()
    {
        if (!TI_UseConditionGroups)
            return false;

        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return true;

        var target = row.Condition;
        if (TIConditionGroups.MoveItemDown(editedTrigger.Conditions, row.GroupIndex, row.ItemIndex))
        {
            EditTrigger(editedTrigger);
            TI_SelectConditionInList(target);
        }
        return true;
    }

    private bool TI_OnEventPaste()
    {
        if (!TI_UseConditionGroups)
            return false;

        if (editedTrigger == null)
            return true;

        var triggerEvent = copiedTriggerData.GetTriggerEventFromClipboard();
        if (triggerEvent == null || !map.EditorConfig.TriggerEventTypes.ContainsKey(triggerEvent.ConditionIndex))
            return true;

        var row = TI_GetSelectedEventRow();
        int targetGroup = row != null ? row.GroupIndex : Math.Max(0, TIConditionGroups.Parse(editedTrigger.Conditions).Groups.Count - 1);
        if (!TI_HasRoom(1 + copiedTriggerData.NotCount))
            return true;
        TIConditionGroups.AddEventToGroup(editedTrigger.Conditions, targetGroup, triggerEvent);
        int at = editedTrigger.Conditions.IndexOf(triggerEvent);
        for (int i = 0; i < copiedTriggerData.NotCount; i++)
            editedTrigger.Conditions.Insert(at, TIConditionGroups.CreateNotCondition());
        EditTrigger(editedTrigger);
        TI_SelectConditionInList(triggerEvent);
        return true;
    }

    private void TI_OpenMoveGroupMenu()
    {
        var row = TI_GetSelectedConditionRow();
        if (editedTrigger == null || row == null)
            return;

        var parsed = TIConditionGroups.Parse(editedTrigger.Conditions);
        var target = row.Condition;
        int fromGroup = row.GroupIndex;
        int itemIdx = row.ItemIndex;

        tiMoveGroupContextMenu.ClearItems();
        for (int g = 0; g < parsed.Groups.Count; g++)
        {
            if (g == fromGroup)
                continue;

            int destGroup = g;
            tiMoveGroupContextMenu.AddItem($"Group {destGroup + 1}", () =>
            {
                if (TIConditionGroups.MoveItemToGroup(editedTrigger.Conditions, fromGroup, itemIdx, destGroup))
                {
                    EditTrigger(editedTrigger);
                    TI_SelectConditionInList(target);
                }
            });
        }

        tiMoveGroupContextMenu.AddItem(Translate(this, "TI.MoveToNewOrGroup", "New OR Group"), () =>
        {
            if (TIConditionGroups.MoveItemToGroup(editedTrigger.Conditions, fromGroup, itemIdx, -1, createNewOrGroup: true))
            {
                EditTrigger(editedTrigger);
                TI_SelectConditionInList(target);
            }
        });

        tiMoveGroupContextMenu.Open(GetCursorPoint());
    }

    #endregion
}
