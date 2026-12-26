using MapEditorMCP.TI;
using TSMapEditor.UI.Windows;

namespace TSMapEditor.TI;

/// <summary>
/// Connects MapEditorMCP's TI tools to the live LuaScriptWindow and TriggersWindow on the game thread.
/// </summary>
internal sealed class TIMcpEditorBridge : ITILuaEditorBridge
{
    private readonly WindowController windowController;

    public TIMcpEditorBridge(WindowController windowController)
    {
        this.windowController = windowController;
    }

    public bool HasUnappliedLuaChanges => windowController?.LuaScriptWindow?.HasUnappliedChanges == true;

    public void NotifyLuaScriptChanged(string newScript, string changeSummary)
    {
        var luaWindow = windowController?.LuaScriptWindow;
        if (luaWindow != null && luaWindow.Visible)
            luaWindow.ApplyExternalMcpScript(newScript, changeSummary);
    }

    public void NotifyTriggerOrganizationChanged()
    {
        var triggersWindow = windowController?.TriggersWindow;
        if (triggersWindow != null && triggersWindow.Visible)
            triggersWindow.TI_RefreshFromExternalMetadataChange();
    }
}
