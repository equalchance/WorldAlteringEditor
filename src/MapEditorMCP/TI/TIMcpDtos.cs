namespace MapEditorMCP.TI;

public sealed class TILuaDiagnosticDto
{
    public string Severity { get; init; }
    public int Line { get; init; }
    public string Code { get; init; }
    public string Message { get; init; }
}

public sealed class TILuaFunctionCallDto
{
    public string Name { get; init; }
    public int Line { get; init; }
    public int ParameterCount { get; init; }
    public List<string> CalledBy { get; init; } = new();
}

public sealed class TILuaScriptResult
{
    public bool HasScript { get; init; }
    public string Text { get; init; } = string.Empty;
    public string ContentHash { get; init; } = string.Empty;
    public int LineCount { get; init; }
    public bool CheckerAvailable { get; init; }
    public bool HasSyntaxError { get; init; }
    public List<TILuaDiagnosticDto> Problems { get; init; } = new();
    public List<TILuaFunctionCallDto> Functions { get; init; } = new();
}

public sealed class TILuaScriptEdit
{
    public string OldText { get; set; }
    public string NewText { get; set; }
}

public sealed class TILuaScriptWriteResult
{
    public bool Applied { get; init; }
    public string ContentHash { get; init; } = string.Empty;
    public int LineCount { get; init; }
    public string Summary { get; init; } = string.Empty;
    public List<TILuaDiagnosticDto> Problems { get; init; } = new();
    public List<TILuaFunctionCallDto> Functions { get; init; } = new();
}

public sealed class TILuaCheckScriptResult
{
    public bool IsValid { get; init; }
    public bool CheckerAvailable { get; init; }
    public bool HasSyntaxError { get; init; }
    public List<TILuaDiagnosticDto> Problems { get; init; } = new();
    public List<TILuaFunctionCallDto> Functions { get; init; } = new();
}

public sealed class TILuaFunctionInfoDto
{
    public string Name { get; init; }
    public string Group { get; init; }
    public string Signature { get; init; }
    public string Arguments { get; init; }
    public string Description { get; init; }
    public string Example { get; init; }
    public bool IsCallback { get; init; }
    public bool IsField { get; init; }
}

public sealed class TILuaFunctionsResult
{
    public bool CatalogLoaded { get; init; }
    public List<TILuaFunctionInfoDto> Functions { get; init; } = new();
}

public sealed class TILuaExampleSummaryDto
{
    public string FileName { get; init; }
    public string Title { get; init; }
    public string WhatItShows { get; init; }
    public string ChangeNotes { get; init; }
    public List<string> DefinedFunctions { get; init; } = new();
}

public sealed class TILuaExampleDetailDto
{
    public string FileName { get; init; }
    public string Title { get; init; }
    public string WhatItShows { get; init; }
    public string ChangeNotes { get; init; }
    public string Text { get; init; }
    public string InsertableCode { get; init; }
    public List<string> DefinedFunctions { get; init; } = new();
}

public sealed class TILuaExamplesResult
{
    public List<TILuaExampleSummaryDto> Examples { get; init; } = new();
    public TILuaExampleDetailDto Selected { get; init; }
}

public sealed class TIMissionTriggerOverviewDto
{
    public string Id { get; init; }
    public string Name { get; init; }
    public string Folder { get; init; }
    public string Note { get; init; }
    public bool Enabled { get; init; }
    public string RepeatType { get; init; }
    public string Difficulties { get; init; }
    public string Attachments { get; init; }
    public string Sentence { get; init; }
}

public sealed class TIMissionOverviewResult
{
    public int TotalTriggers { get; init; }
    public int MatchedTriggers { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages { get; init; }
    public List<string> Folders { get; init; } = new();
    public List<TIMissionTriggerOverviewDto> Triggers { get; init; } = new();
    public List<TILuaFunctionCallDto> LuaFunctions { get; init; } = new();
}

public sealed class TITriggerOrgEntryDto
{
    public string TriggerId { get; init; }
    public string TriggerName { get; init; }
    public string Folder { get; init; }
    public string Note { get; init; }
}

public sealed class TITriggerOrganizationResult
{
    public string ContentHash { get; init; }
    public List<string> Folders { get; init; } = new();
    public List<TITriggerOrgEntryDto> Triggers { get; init; } = new();
}

public sealed class TITriggerOrgAssignment
{
    public string TriggerId { get; set; }
    public string Folder { get; set; }
    public string Note { get; set; }
}

public sealed class TITriggerOrgFolderRename
{
    public string OldName { get; set; }
    public string NewName { get; set; }
}

public sealed class TITriggerOrganizationUpdateRequest
{
    public string ExpectedContentHash { get; set; }
    public List<string> AddFolders { get; set; }
    public List<string> RemoveFolders { get; set; }
    public List<TITriggerOrgFolderRename> RenameFolders { get; set; }
    public List<TITriggerOrgAssignment> Assignments { get; set; }
}

public sealed class TIMappingGuideFileDto
{
    public string FileName { get; init; }
    public string Title { get; init; }
    public List<string> Headings { get; init; } = new();
}

public sealed class TIMappingGuideResult
{
    public bool GuideDirectoryFound { get; init; }
    public List<TIMappingGuideFileDto> Files { get; init; } = new();
    public string FileName { get; init; }
    public string Heading { get; init; }
    public string Content { get; init; }
}
