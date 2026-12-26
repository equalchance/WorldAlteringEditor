using MapEditorLibrary;
using MapEditorLibrary.TI;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using TSMapEditor.UI.Windows;

namespace TSMapEditor.TI;

/// <summary>
/// Applies TI fork identity and version text to WAE's About window while keeping
/// all original Rampastring / WAE credits, links, and GPL-3.0 notice intact.
/// </summary>
public static class TIAboutWindowHelper
{
    public static void Apply(AboutWindow window)
    {
        var lblHeader = window.FindChild<XNALabel>("lblHeader", optional: true);
        if (lblHeader != null)
            lblHeader.Text = TIIdentity.EditorName;

        var lblVersion = window.FindChild<XNALabel>("lblVersion", optional: true);
        if (lblVersion != null)
            lblVersion.Text = string.Format(Translate(window, "Version", "Version {0}"), TIIdentity.VersionDisplay);

        var lblTiNotice = new XNALabel(window.WindowManager)
        {
            Name = "lblTINotice",
            Text = "TI source (GPL-3.0)  github.com/equalchance/WorldAlteringEditor/tree/ti",
            TextColor = UISettings.ActiveSettings.SubtleTextColor
        };
        window.AddChild(lblTiNotice);

        int initialHeight = window.Height;
        bool isPositioning = false;

        void PositionNotice()
        {
            if (isPositioning)
                return;

            isPositioning = true;
            try
            {
                var lblKoFi = window.FindChild<XNALabel>("lblKoFiLink", optional: true);
                int baseBottom = lblKoFi != null ? lblKoFi.Bottom : initialHeight - Constants.UIEmptyBottomSpace;
                lblTiNotice.X = Constants.UIEmptySideSpace;
                lblTiNotice.Y = baseBottom + Constants.UIEmptyTopSpace;

                int neededWidth = lblTiNotice.Right + Constants.UIEmptySideSpace;
                if (neededWidth > window.Width)
                    window.Width = neededWidth;

                int neededHeight = lblTiNotice.Bottom + Constants.UIEmptyBottomSpace;
                if (window.Height < neededHeight)
                    window.Height = neededHeight;

                window.CenterOnParent();
            }
            finally
            {
                isPositioning = false;
            }
        }

        PositionNotice();
        window.WindowManager.WindowSizeChangedByUser += (s, e) => PositionNotice();
        window.EnabledChanged += (s, e) => { if (window.Enabled) PositionNotice(); };
        window.ClientRectangleUpdated += (s, e) => PositionNotice();
    }
}
