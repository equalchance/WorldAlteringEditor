using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MapEditorLibrary.TI;

public readonly struct TILuaCheckItem
{
    public char Kind { get; init; }
    public int Line { get; init; }
    public int Number { get; init; }
    public string Text { get; init; }
}

public sealed class TILuaCheckResult
{
    public bool IsAvailable { get; init; }
    public bool HasSyntaxError => SyntaxError != null;
    public TILuaCheckItem? SyntaxError { get; init; }
    public List<TILuaCheckItem> Functions { get; } = new();
    public List<TILuaCheckItem> GlobalReads { get; } = new();
    public List<TILuaCheckItem> GlobalAssignments { get; } = new();
    public List<TILuaCheckItem> MethodCalls { get; } = new();
}

/// <summary>
/// Safe P/Invoke wrapper for LuaCheck.dll (x64, Lua 5.4.9).
/// Never throws if LuaCheck.dll is missing; reports IsAvailable = false instead.
/// </summary>
public static class TILuaCheckNative
{
    private const string LibraryName = "LuaCheck";
    private static readonly object SyncLock = new();
    private static bool resolverRegistered;
    private static bool? cachedAvailable;

    static TILuaCheckNative()
    {
        EnsureResolverRegistered();
    }

    private static void EnsureResolverRegistered()
    {
        lock (SyncLock)
        {
            if (resolverRegistered)
                return;

            resolverRegistered = true;
            NativeLibrary.SetDllImportResolver(typeof(TILuaCheckNative).Assembly, ResolveLibrary);
        }
    }

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        foreach (string candidate in GetCandidatePaths())
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate) &&
                NativeLibrary.TryLoad(candidate, out IntPtr handle))
            {
                return handle;
            }
        }

        if (NativeLibrary.TryLoad("LuaCheck.dll", assembly, searchPath, out IntPtr fallback))
            return fallback;

        return IntPtr.Zero;
    }

    private static IEnumerable<string> GetCandidatePaths()
    {
        string baseDir = AppContext.BaseDirectory;
        string curDir = Environment.CurrentDirectory;

        yield return Path.Combine(baseDir, "LuaCheck.dll");
        yield return Path.Combine(baseDir, "TI", "LuaCheck.dll");
        yield return Path.Combine(curDir, "LuaCheck.dll");
        yield return Path.Combine(curDir, "TI", "LuaCheck.dll");

        // Development / unit-test relative path from bin/<Config>/net8.0-windows
        string devPath = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "TSMapEditor", "TI", "LuaCheck.dll"));
        yield return devPath;
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "LuaCheck")]
    private static extern int LuaCheckRaw(byte[] text, int length, byte[] answer, int size);

    public static bool IsAvailable
    {
        get
        {
            if (cachedAvailable.HasValue)
                return cachedAvailable.Value;

            var probe = Check(string.Empty);
            return probe.IsAvailable;
        }
    }

    public static TILuaCheckResult Check(string scriptText)
    {
        EnsureResolverRegistered();

        if (cachedAvailable == false)
            return new TILuaCheckResult { IsAvailable = false };

        byte[] utf8 = Encoding.UTF8.GetBytes(scriptText ?? string.Empty);
        byte[] buffer = new byte[16384];

        try
        {
            int needed = LuaCheckRaw(utf8, utf8.Length, buffer, buffer.Length);
            cachedAvailable = true;

            if (needed < 0)
            {
                return new TILuaCheckResult
                {
                    IsAvailable = true,
                    SyntaxError = new TILuaCheckItem { Kind = 'E', Line = 0, Number = 0, Text = "Not enough memory to check this script." }
                };
            }

            if (needed > buffer.Length)
            {
                buffer = new byte[needed];
                needed = LuaCheckRaw(utf8, utf8.Length, buffer, buffer.Length);
                if (needed < 0 || needed > buffer.Length)
                    return new TILuaCheckResult { IsAvailable = true };
            }

            string rawAnswer = needed == 0 ? string.Empty : Encoding.UTF8.GetString(buffer, 0, needed);
            return ParseAnswer(rawAnswer);
        }
        catch (DllNotFoundException)
        {
            cachedAvailable = false;
            return new TILuaCheckResult { IsAvailable = false };
        }
        catch (BadImageFormatException)
        {
            cachedAvailable = false;
            return new TILuaCheckResult { IsAvailable = false };
        }
        catch (EntryPointNotFoundException)
        {
            cachedAvailable = false;
            return new TILuaCheckResult { IsAvailable = false };
        }
    }

    public static TILuaCheckResult ParseAnswer(string rawAnswer)
    {
        var result = new TILuaCheckResult { IsAvailable = true };
        if (string.IsNullOrEmpty(rawAnswer))
            return result;

        foreach (string line in rawAnswer.Split('\n'))
        {
            if (string.IsNullOrEmpty(line))
                continue;

            string[] parts = line.Split('\t', 4);
            if (parts.Length < 4 || parts[0].Length == 0)
                continue;

            char kind = parts[0][0];
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lineNum);
            int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num);
            string text = parts[3].TrimEnd('\r');

            var item = new TILuaCheckItem
            {
                Kind = kind,
                Line = lineNum,
                Number = num,
                Text = text
            };

            switch (kind)
            {
                case 'E':
                    return new TILuaCheckResult { IsAvailable = true, SyntaxError = item };
                case 'F':
                    result.Functions.Add(item);
                    break;
                case 'G':
                    result.GlobalReads.Add(item);
                    break;
                case 'A':
                    result.GlobalAssignments.Add(item);
                    break;
                case 'M':
                    result.MethodCalls.Add(item);
                    break;
            }
        }

        return result;
    }
}
