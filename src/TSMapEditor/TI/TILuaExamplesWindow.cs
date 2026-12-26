using MapEditorLibrary;
using MapEditorLibrary.TI;
using Microsoft.Xna.Framework;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.Linq;
using TSMapEditor.UI;
using TSMapEditor.UI.Controls;
using TSMapEditor.UI.Windows;

namespace TSMapEditor.TI;

/// <summary>
/// Dialog window listing example Lua scripts from Config/LuaTemplates (or Config/Default/LuaTemplates).
/// Shows title, explanation, what to change, and code preview, and refuses to silently duplicate functions.
/// </summary>
public sealed class TILuaExamplesWindow : EditorWindow
{
    private sealed class CodePreviewPanel : XNAScrollPanel
    {
        private XNALabel lblCode;

        public CodePreviewPanel(WindowManager windowManager) : base(windowManager)
        {
            AllowScroll = (true, true);
            AllowKeyboardInput = false;
            ScrollStep = 18;
            DrawBorders = true;
        }

        public override void Initialize()
        {
            base.Initialize();
            BackgroundTexture = AssetLoader.GetSolidUITexture(new Color(16, 18, 22, 245));
            PanelBackgroundDrawMode = PanelBackgroundImageDrawMode.STRETCHED;

            int codeFont = Renderer.GetFontList().Count > 4 ? 4 : 0;
            lblCode = new XNALabel(WindowManager)
            {
                Name = Name + ".lblCode",
                X = 8,
                Y = 6,
                FontIndex = codeFont,
                Text = string.Empty,
                TextColor = new Color(225, 230, 238)
            };
            ContentPanel.AddChild(lblCode);
        }

        public void SetCode(string code)
        {
            if (lblCode != null)
                lblCode.Text = code ?? string.Empty;
            ScrollToTop();
        }
    }

    private XNALabel lblHeader;
    private EditorButton btnCloseX;
    private EditorListBox lbExamples;
    private XNALabel lblTitle;
    private TISentencePanel panelSummary;
    private TISentencePanel panelChange;
    private CodePreviewPanel panelCode;
    private EditorButton btnInsert;
    private EditorButton btnCancel;

    private List<TILuaTemplate> templates = new();
    private TILuaTemplate selectedTemplate;

    public TILuaTemplate TemplateToInsert { get; private set; }
    private Func<IReadOnlyCollection<string>> getExistingFunctions;

    public TILuaExamplesWindow(WindowManager windowManager) : base(windowManager)
    {
    }

    public override void Initialize()
    {
        AllowDragging = false;
        Name = nameof(TILuaExamplesWindow);
        Width = 760;
        Height = 480;

        lblHeader = new XNALabel(WindowManager)
        {
            Name = nameof(lblHeader),
            FontIndex = Constants.UIBoldFont,
            Text = Translate(this, "TI.LuaExamples.Title", "Lua Examples")
        };
        AddChild(lblHeader);

        btnCloseX = new EditorButton(WindowManager)
        {
            Name = nameof(btnCloseX),
            Width = Constants.UIButtonHeight,
            Height = Constants.UIButtonHeight,
            Text = "X"
        };
        btnCloseX.LeftClick += (s, e) => Hide();
        AddChild(btnCloseX);

        lbExamples = new EditorListBox(WindowManager)
        {
            Name = nameof(lbExamples),
            AllowMultiLineItems = false
        };
        lbExamples.SelectedIndexChanged += LbExamples_SelectedIndexChanged;
        AddChild(lbExamples);

        lblTitle = new XNALabel(WindowManager)
        {
            Name = nameof(lblTitle),
            FontIndex = Constants.UIBoldFont,
            Text = string.Empty
        };
        AddChild(lblTitle);

        panelSummary = new TISentencePanel(WindowManager) { Name = nameof(panelSummary) };
        AddChild(panelSummary);

        panelChange = new TISentencePanel(WindowManager) { Name = nameof(panelChange) };
        AddChild(panelChange);

        panelCode = new CodePreviewPanel(WindowManager)
        {
            Name = nameof(panelCode)
        };
        AddChild(panelCode);

        btnInsert = new EditorButton(WindowManager)
        {
            Name = nameof(btnInsert),
            Width = 110,
            Text = Translate(this, "TI.LuaExamples.Insert", "Insert")
        };
        btnInsert.LeftClick += BtnInsert_LeftClick;
        AddChild(btnInsert);

        btnCancel = new EditorButton(WindowManager)
        {
            Name = nameof(btnCancel),
            Width = 90,
            Text = Translate(this, "Cancel", "Close")
        };
        btnCancel.LeftClick += (s, e) => Hide();
        AddChild(btnCancel);

        base.Initialize();

        ApplyLayout();
        WindowManager.WindowSizeChangedByUser += (s, e) => ApplyLayout();
    }

    public void Open(Func<IReadOnlyCollection<string>> existingFunctionsProvider)
    {
        getExistingFunctions = existingFunctionsProvider;
        TemplateToInsert = null;
        templates = TILuaTemplateCatalog.LoadFromConfigDir();

        lbExamples.SelectedIndexChanged -= LbExamples_SelectedIndexChanged;
        lbExamples.Clear();

        foreach (var tpl in templates)
        {
            lbExamples.AddItem(new XNAListBoxItem
            {
                Text = tpl.Title,
                Tag = tpl
            });
        }

        lbExamples.SelectedIndexChanged += LbExamples_SelectedIndexChanged;

        ApplyLayout();

        if (templates.Count > 0)
        {
            lbExamples.SelectedIndex = 0;
        }
        else
        {
            selectedTemplate = null;
            lblTitle.Text = Translate(this, "TI.LuaExamples.None", "No example scripts found.");
            panelSummary.SetSentence("Put .lua files in Config/LuaTemplates to see them here.", isEmptyPlaceholder: true);
            panelChange.SetSentence(string.Empty, isEmptyPlaceholder: true);
            panelCode.SetCode(string.Empty);
            btnInsert.Disable();
        }

        Show();
    }

    private void ApplyLayout()
    {
        if (lbExamples == null || panelCode == null)
            return;

        int padX = Constants.UIEmptySideSpace;
        int padTop = Constants.UIEmptyTopSpace;
        int padBottom = Constants.UIEmptyBottomSpace;
        int gap = 8;

        int maxW = Math.Max(620, WindowManager.RenderResolutionX - 36);
        int maxH = Math.Max(400, WindowManager.RenderResolutionY - Constants.UITopBarMenuHeight - 28);
        Width = Math.Min(820, maxW);
        Height = Math.Min(540, maxH);

        lblHeader.X = padX;
        lblHeader.Y = padTop;

        btnCloseX.X = Width - btnCloseX.Width;
        btnCloseX.Y = 0;

        int topY = lblHeader.Bottom + 8;
        int bottomBarY = Height - padBottom - Constants.UIButtonHeight;
        int contentH = Math.Max(180, bottomBarY - topY - gap);

        int listW = Math.Clamp(Width * 30 / 100, 170, 235);
        lbExamples.X = padX;
        lbExamples.Y = topY;
        lbExamples.Width = listW;
        lbExamples.Height = contentH;

        int rightX = lbExamples.Right + gap;
        int rightW = Width - rightX - padX;

        lblTitle.X = rightX;
        lblTitle.Y = topY;

        int summaryH = contentH < 300 ? 44 : 52;
        panelSummary.X = rightX;
        panelSummary.Y = topY + 24;
        panelSummary.Width = rightW;
        panelSummary.Height = summaryH;
        panelSummary.Reflow();

        int changeH = contentH < 300 ? 42 : 48;
        panelChange.X = rightX;
        panelChange.Y = panelSummary.Bottom + 6;
        panelChange.Width = rightW;
        panelChange.Height = changeH;
        panelChange.Reflow();

        panelCode.X = rightX;
        panelCode.Y = panelChange.Bottom + 6;
        panelCode.Width = rightW;
        panelCode.Height = Math.Max(90, lbExamples.Bottom - panelCode.Y);

        btnCancel.X = Width - padX - btnCancel.Width;
        btnCancel.Y = bottomBarY;

        btnInsert.X = btnCancel.X - gap - btnInsert.Width;
        btnInsert.Y = bottomBarY;

        CenterOnParent();
        ConstrainPosition();
    }

    private void LbExamples_SelectedIndexChanged(object sender, EventArgs e)
    {
        selectedTemplate = lbExamples.SelectedItem?.Tag as TILuaTemplate;
        if (selectedTemplate == null)
        {
            lblTitle.Text = string.Empty;
            panelSummary.SetSentence(string.Empty, isEmptyPlaceholder: true);
            panelChange.SetSentence(string.Empty, isEmptyPlaceholder: true);
            panelCode.SetCode(string.Empty);
            btnInsert.Disable();
            return;
        }

        btnInsert.Enable();
        lblTitle.Text = selectedTemplate.Title;
        panelSummary.SetSentence(string.IsNullOrWhiteSpace(selectedTemplate.WhatItShows)
            ? selectedTemplate.FileName
            : selectedTemplate.WhatItShows);

        if (string.IsNullOrWhiteSpace(selectedTemplate.ChangeNotes))
            panelChange.SetSentence("No names listed to change.", isEmptyPlaceholder: true);
        else
            panelChange.SetSentence("Change: " + selectedTemplate.ChangeNotes);

        panelCode.SetCode(selectedTemplate.InsertableCode);
    }

    private void BtnInsert_LeftClick(object sender, EventArgs e)
    {
        if (selectedTemplate == null)
            return;

        var existing = getExistingFunctions?.Invoke() ?? Array.Empty<string>();
        var existingSet = new HashSet<string>(existing, StringComparer.Ordinal);
        var duplicates = selectedTemplate.DefinedFunctions.Where(f => existingSet.Contains(f)).ToList();

        if (duplicates.Count > 0)
        {
            string names = string.Join(", ", duplicates);
            EditorMessageBox.Show(WindowManager,
                Translate(this, "TI.LuaExamples.DuplicateTitle", "Function already in script"),
                $"This script already has function(s) named: {names}." + Environment.NewLine + Environment.NewLine +
                "The example was not inserted so existing functions are not overwritten." + Environment.NewLine +
                "Rename or remove the existing function first, or copy the lines you need.",
                MessageBoxButtons.OK);
            return;
        }

        TemplateToInsert = selectedTemplate;
        Hide();
    }
}
