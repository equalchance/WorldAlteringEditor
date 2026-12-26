using MapEditorLibrary;
using Rampastring.XNAUI;
using Rampastring.XNAUI.Input;
using Rampastring.XNAUI.XNAControls;
using System;
using TSMapEditor.UI.Controls;

namespace TSMapEditor.TI;

/// <summary>
/// Modal prompt dialog matching WAE's window style for creating or renaming a trigger folder.
/// </summary>
public sealed class TIFolderNameWindow : EditorWindow
{
    public TIFolderNameWindow(WindowManager windowManager) : base(windowManager)
    {
        HasCloseButton = true;
    }

    public bool HasCloseButton { get; set; }
    public string EnteredName { get; private set; }
    public bool Confirmed { get; private set; }

    private XNALabel lblPrompt;
    private EditorTextBox tbName;
    private EditorButton btnOk;
    private EditorButton btnCancel;
    private EditorButton btnClose;

    public override void Initialize()
    {
        Name = nameof(TIFolderNameWindow);
        Width = 360;

        lblPrompt = new XNALabel(WindowManager)
        {
            Name = nameof(lblPrompt),
            X = Constants.UIEmptySideSpace,
            Y = Constants.UIEmptyTopSpace,
            Text = "Enter folder name:"
        };
        AddChild(lblPrompt);

        tbName = new EditorTextBox(WindowManager)
        {
            Name = nameof(tbName),
            X = Constants.UIEmptySideSpace,
            Y = lblPrompt.Bottom + Constants.UIVerticalSpacing,
            Width = Width - (Constants.UIEmptySideSpace * 2),
            AllowComma = true,
            AllowSemicolon = false
        };
        tbName.EnterPressed += (s, e) => Confirm();
        AddChild(tbName);

        const int buttonWidth = 80;
        int buttonsStartX = (Width - (buttonWidth * 2 + Constants.UIHorizontalSpacing)) / 2;

        btnOk = new EditorButton(WindowManager)
        {
            Name = nameof(btnOk),
            X = buttonsStartX,
            Y = tbName.Bottom + Constants.UIEmptyTopSpace,
            Width = buttonWidth,
            Text = "OK"
        };
        btnOk.LeftClick += (s, e) => Confirm();
        AddChild(btnOk);

        btnCancel = new EditorButton(WindowManager)
        {
            Name = nameof(btnCancel),
            X = btnOk.Right + Constants.UIHorizontalSpacing,
            Y = btnOk.Y,
            Width = buttonWidth,
            Text = "Cancel"
        };
        btnCancel.LeftClick += (s, e) => Cancel();
        AddChild(btnCancel);

        Height = btnCancel.Bottom + Constants.UIEmptyBottomSpace;

        base.Initialize();

        btnClose = new EditorButton(WindowManager)
        {
            Name = "btnCloseX",
            Width = Constants.UIButtonHeight,
            Height = Constants.UIButtonHeight,
            Text = "X",
            X = Width - Constants.UIButtonHeight,
            Y = 0
        };
        btnClose.LeftClick += (s, e) => Cancel();
        AddChild(btnClose);

        EnabledChanged += HandleEnabledChanged;
    }

    public void Open(string prompt, string initialName = "")
    {
        Confirmed = false;
        EnteredName = string.Empty;
        lblPrompt.Text = prompt;
        tbName.Text = initialName ?? string.Empty;
        CenterOnParent();
        Show();
        WindowManager.SelectedControl = tbName;
        if (tbName.Text.Length > 0)
            tbName.SetSelection(0, tbName.Text.Length);
    }

    private void Confirm()
    {
        string trimmed = tbName.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return;

        EnteredName = trimmed;
        Confirmed = true;
        Hide();
    }

    private void Cancel()
    {
        Confirmed = false;
        EnteredName = string.Empty;
        Hide();
    }

    private void HandleEnabledChanged(object sender, EventArgs e)
    {
        if (Enabled)
            Keyboard.OnKeyDown += OnKeyDown;
        else
            Keyboard.OnKeyDown -= OnKeyDown;
    }

    private void OnKeyDown(object sender, KeyPressEventArgs e)
    {
        if (e.PressedKey == Microsoft.Xna.Framework.Input.Keys.Escape)
        {
            Cancel();
            e.Handled = true;
        }
    }

    public override void Kill()
    {
        Keyboard.OnKeyDown -= OnKeyDown;
        base.Kill();
    }
}
