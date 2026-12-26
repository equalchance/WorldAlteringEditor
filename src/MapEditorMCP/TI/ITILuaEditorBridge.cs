namespace MapEditorMCP.TI;

/// <summary>
/// Optional UI bridge implemented by TSMapEditor so MCP tools can refuse to overwrite
/// unapplied edits in an open Lua window and refresh open windows after MCP changes.
/// </summary>
public interface ITILuaEditorBridge
{
    bool HasUnappliedLuaChanges { get; }
    void NotifyLuaScriptChanged(string newScript, string changeSummary);
    void NotifyTriggerOrganizationChanged();
}
