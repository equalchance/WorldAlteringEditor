using ModelContextProtocol;
using ModelContextProtocol.Server;
using Rampastring.Tools;
using System.ComponentModel;

namespace MapEditorMCP.TI;

[McpServerToolType]
internal sealed class TIMcpTools
{
    private readonly TIMcpFacade facade;
    private readonly GameThreadDispatcher gameThreadDispatcher;

    public TIMcpTools(TIMcpFacade facade, GameThreadDispatcher gameThreadDispatcher)
    {
        this.facade = facade;
        this.gameThreadDispatcher = gameThreadDispatcher;
    }

    [McpServerTool(Name = "get_map_problems", ReadOnly = true, OpenWorld = false)]
    [Description("List missing teams, missing reinforcement and attack wave waypoints, and preview moves for out-of-bounds objects. Review in Scripting > Map Problems. Never assume which team the mapper intended.")]
    public Task<string[]> GetMapProblems(CancellationToken cancellationToken = default) =>
        gameThreadDispatcher.InvokeAsync(facade.GetMapProblems, cancellationToken);

    [McpServerTool(Name = "get_lua_script", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Returns the map's embedded Lua script ([LuaScript]), its content hash, defined functions with callers, and any syntax errors, warnings, or save/load hints.")]
    public Task<TILuaScriptResult> GetLuaScript(CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(GetLuaScript)}");
        return gameThreadDispatcher.InvokeAsync(facade.GetLuaScript, cancellationToken);
    }

    [McpServerTool(Name = "check_lua_script", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Checks a Lua script text against the game's Lua 5.4 checker, API catalog, and current map entities without storing it in the map.")]
    public Task<TILuaCheckScriptResult> CheckLuaScript(
        [Description("Full Lua script source text to check.")] string text,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(CheckLuaScript)}");
        return gameThreadDispatcher.InvokeAsync(() => facade.CheckLuaScript(text), cancellationToken);
    }

    [McpServerTool(Name = "set_lua_script", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Replaces the map's embedded Lua script after checking syntax and line limits. Requires expectedContentHash from get_lua_script. " +
        "Refuses if the script has a syntax error or if the Lua Script window has unapplied user edits. Warnings and hints are returned in the result.")]
    public async Task<TILuaScriptWriteResult> SetLuaScript(
        [Description("Complete new Lua script text (pass empty string to clear the script).")] string text,
        [Description("Exact contentHash returned by get_lua_script.")] string expectedContentHash,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(SetLuaScript)}");
        try
        {
            return await gameThreadDispatcher.InvokeAsync(() => facade.SetLuaScript(text, expectedContentHash), cancellationToken);
        }
        catch (MapFacadeValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "edit_lua_script", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Applies exact search-and-replace edits to the map's embedded Lua script. Each oldText must occur exactly once. " +
        "Requires expectedContentHash from get_lua_script. Refuses if the result has a syntax error or if the Lua Script window has unapplied user edits.")]
    public async Task<TILuaScriptWriteResult> EditLuaScript(
        [Description("Ordered list of exact oldText/newText replacements; each oldText must occur once.")] List<TILuaScriptEdit> edits,
        [Description("Exact contentHash returned by get_lua_script.")] string expectedContentHash,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(EditLuaScript)}");
        try
        {
            return await gameThreadDispatcher.InvokeAsync(() => facade.EditLuaScript(edits, expectedContentHash), cancellationToken);
        }
        catch (MapFacadeValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_lua_functions", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Returns the game's Lua API functions, unit methods, fields, and callbacks from LuaFunctions.ini with descriptions and examples.")]
    public Task<TILuaFunctionsResult> GetLuaFunctions(
        [Description("Optional case-insensitive filter matched against name, group, description, and example.")] string filter = null,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(GetLuaFunctions)}");
        return gameThreadDispatcher.InvokeAsync(() => facade.GetLuaFunctions(filter), cancellationToken);
    }

    [McpServerTool(Name = "get_lua_examples", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists available Lua example templates from Config/LuaTemplates, or returns the full code of one example when name is supplied.")]
    public async Task<TILuaExamplesResult> GetLuaExamples(
        [Description("Optional file name or title of one example to retrieve in full.")] string name = null,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(GetLuaExamples)}");
        try
        {
            return await gameThreadDispatcher.InvokeAsync(() => facade.GetLuaExamples(name), cancellationToken);
        }
        catch (MapFacadeValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_mission_overview", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Returns a paginated plain-English overview of triggers (ID, folder, note, on/off, repeat type, difficulty, sentence) " +
        "plus all Lua script functions and who calls them. Use filter, folder, page, and pageSize on large missions.")]
    public async Task<TIMissionOverviewResult> GetMissionOverview(
        [Description("Optional case-insensitive text filter matched against trigger names, sentences, notes, teams, waypoints, and IDs.")] string filter = null,
        [Description("Optional folder name filter, or '(Ungrouped)' for triggers without a folder.")] string folder = null,
        [Description("1-based page number. Defaults to 1.")] int page = 1,
        [Description("Triggers per page (1 to 100). Defaults to 40.")] int pageSize = 40,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(GetMissionOverview)}");
        try
        {
            return await gameThreadDispatcher.InvokeAsync(() => facade.GetMissionOverview(filter, folder, page, pageSize), cancellationToken);
        }
        catch (MapFacadeValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_trigger_organization", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Returns trigger folders and per-trigger folder/note assignments stored in [TIEditorTriggers], along with a contentHash.")]
    public Task<TITriggerOrganizationResult> GetTriggerOrganization(CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(GetTriggerOrganization)}");
        return gameThreadDispatcher.InvokeAsync(facade.GetTriggerOrganization, cancellationToken);
    }

    [McpServerTool(Name = "set_trigger_organization", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Adds, renames, or removes trigger folders and updates trigger folder/note assignments in [TIEditorTriggers]. " +
        "Pass empty string for folder or note on an assignment to clear it; omit or pass null to leave unchanged.")]
    public async Task<TITriggerOrganizationResult> SetTriggerOrganization(
        [Description("Folders and per-trigger assignments to update.")] TITriggerOrganizationUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(SetTriggerOrganization)}");
        try
        {
            return await gameThreadDispatcher.InvokeAsync(() => facade.SetTriggerOrganization(request), cancellationToken);
        }
        catch (MapFacadeValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_mapping_guide", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists Markdown (.md) files in the TI Mapping folder or the standalone Mapping Guide folder, or returns one guide file or a single Markdown heading section from it.")]
    public Task<TIMappingGuideResult> GetMappingGuide(
        [Description("Optional plain .md file name from the list (no paths or '..'). Omit to list available guide files.")] string file = null,
        [Description("Optional Markdown heading title to return only that section of the file.")] string heading = null,
        CancellationToken cancellationToken = default)
    {
        Logger.Log($"{nameof(TIMcpTools)}.{nameof(GetMappingGuide)}");
        try
        {
            return Task.FromResult(facade.GetMappingGuide(file, heading));
        }
        catch (MapFacadeValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }
}
