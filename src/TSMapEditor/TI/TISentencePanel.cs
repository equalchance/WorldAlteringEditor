using MapEditorLibrary;
using Microsoft.Xna.Framework;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using TSMapEditor.UI;

namespace TSMapEditor.TI;

/// <summary>
/// Read-only, word-wrapped, vertically scrollable panel displaying a trigger's plain-English sentence.
/// </summary>
public sealed class TISentencePanel : XNAScrollPanel
{
    private const int PaddingX = 8;
    private const int PaddingY = 5;

    private XNALabel lblText;
    private string rawText = string.Empty;

    public TISentencePanel(WindowManager windowManager) : base(windowManager)
    {
        AllowScroll = (false, true);
        AllowKeyboardInput = false;
        IncludeHiddenChildrenInContentSize = false;
        ScrollStep = 18;
        ClientRectangleUpdated += (s, e) => Reflow();
    }

    public override void Initialize()
    {
        base.Initialize();

        var ui = (CustomUISettings)UISettings.ActiveSettings;
        var bg = new Color(
            Math.Min(255, ui.ListBoxBackgroundColor.R + 8),
            Math.Min(255, ui.ListBoxBackgroundColor.G + 10),
            Math.Min(255, ui.ListBoxBackgroundColor.B + 16),
            245);
        BackgroundTexture = AssetLoader.GetSolidUITexture(bg);
        PanelBackgroundDrawMode = PanelBackgroundImageDrawMode.STRETCHED;
        DrawBorders = true;

        lblText = new XNALabel(WindowManager)
        {
            Name = Name + ".lblText",
            X = PaddingX,
            Y = PaddingY,
            Text = string.Empty,
            TextColor = UISettings.ActiveSettings.AltColor
        };
        ContentPanel.AddChild(lblText);
    }

    public void SetSentence(string sentence, bool isEmptyPlaceholder = false)
    {
        rawText = sentence ?? string.Empty;
        if (lblText != null)
            lblText.TextColor = isEmptyPlaceholder ? UISettings.ActiveSettings.SubtleTextColor : UISettings.ActiveSettings.AltColor;
        Reflow();
        ScrollToTop();
    }

    public void Reflow()
    {
        if (lblText == null || Width <= PaddingX * 2 + 20)
            return;

        if (string.IsNullOrEmpty(rawText))
        {
            lblText.Text = string.Empty;
            return;
        }

        int wrapWidth = Width - (PaddingX * 2) - VerticalScrollBar.ScrollWidth - 4;
        if (wrapWidth < 60)
            wrapWidth = 60;

        var lines = Renderer.GetFixedTextLines(rawText, lblText.FontIndex, wrapWidth, true, true);
        lblText.Text = string.Join(Environment.NewLine, lines);
    }
}
