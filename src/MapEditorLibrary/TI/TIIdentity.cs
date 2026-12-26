namespace MapEditorLibrary.TI;

/// <summary>
/// Branding and version metadata for the Twisted Insurrection fork of WAE.
/// </summary>
public static class TIIdentity
{
    public const string TIVersion = "0.1";
    public const string EditorName = "TI Map Editor, based on WAE";
    public const string ShortName = "TI Map Editor";

    public static string VersionDisplay => $"TI {TIVersion} (WAE {Constants.Version})";
    public static string LogBanner => $"{EditorName} - {VersionDisplay}";

    public static string FormatWindowTitle(string mapPath) => $"{EditorName} - {mapPath}";
}
