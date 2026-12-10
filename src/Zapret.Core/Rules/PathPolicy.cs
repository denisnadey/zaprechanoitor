using System.Text.RegularExpressions;

namespace Zapret.Core.Rules;

public enum ProtectionReason
{
    None,
    PartOfWindows,
    Zapretoinator,
    NotAnExe,
    NotFound,
}

/// <summary>
/// Decides what may be blocked and how wide the block is (single exe or whole install folder).
/// Pure logic, unit-tested on any OS by injecting folder paths.
/// </summary>
public sealed partial class PathPolicy
{
    private readonly string _windowsDir;
    private readonly string _selfDir;
    private readonly HashSet<string> _genericDirs;

    public PathPolicy(string windowsDir, string selfDir, IEnumerable<string> genericDirs)
    {
        _windowsDir = Normalize(windowsDir);
        _selfDir = Normalize(selfDir);
        _genericDirs = new HashSet<string>(genericDirs.Where(d => !string.IsNullOrWhiteSpace(d)).Select(Normalize), StringComparer.OrdinalIgnoreCase);
    }

    public static PathPolicy ForCurrentMachine(string? selfDir = null)
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var user = F(Environment.SpecialFolder.UserProfile);
        var generic = new List<string>
        {
            F(Environment.SpecialFolder.ProgramFiles),
            F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.CommonProgramFiles),
            F(Environment.SpecialFolder.CommonProgramFilesX86),
            F(Environment.SpecialFolder.CommonApplicationData),
            F(Environment.SpecialFolder.LocalApplicationData),
            F(Environment.SpecialFolder.ApplicationData),
            F(Environment.SpecialFolder.DesktopDirectory),
            F(Environment.SpecialFolder.CommonDesktopDirectory),
            F(Environment.SpecialFolder.MyDocuments),
            user,
            Path.Combine(user, "Downloads"),
            Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Temp"),
            Path.GetTempPath(),
            Path.GetDirectoryName(user) ?? "", // C:\Users
        };
        return new PathPolicy(
            F(Environment.SpecialFolder.Windows),
            selfDir ?? AppContext.BaseDirectory,
            generic);
    }

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var p = path.Trim().Trim('"').Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\')) p = p[..^1];
        return p;
    }

    public static bool IsUnder(string path, string dir)
    {
        path = Normalize(path);
        dir = Normalize(dir);
        if (dir.Length == 0) return false;
        if (path.Equals(dir, StringComparison.OrdinalIgnoreCase)) return true;
        var withSlash = dir.EndsWith('\\') ? dir : dir + "\\";
        return path.StartsWith(withSlash, StringComparison.OrdinalIgnoreCase);
    }

    public ProtectionReason Check(string exePath)
    {
        var p = Normalize(exePath);
        if (!p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return ProtectionReason.NotAnExe;
        if (IsUnder(p, _windowsDir)) return ProtectionReason.PartOfWindows;
        if (_selfDir.Length > 0 && IsUnder(p, _selfDir)) return ProtectionReason.Zapretoinator;
        return ProtectionReason.None;
    }

    public bool IsSystemShared(string exePath) => IsUnder(exePath, _windowsDir);

    public bool IsGenericDir(string dir)
    {
        var d = Normalize(dir);
        if (d.Length <= 3) return true; // drive root like C:\
        return _genericDirs.Contains(d) || IsUnder(d, _windowsDir);
    }

    [GeneratedRegex(@"^app-\d+(\.\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionedAppDir();

    [GeneratedRegex(@"^\d+(\.\d+){1,3}$")]
    private static partial Regex VersionDir();

    /// <summary>
    /// The folder whose executables are blocked together with the program, or null when the
    /// program sits directly in a shared place (Desktop, Downloads, Program Files root…).
    /// Electron/Squirrel layouts (Discord\app-1.0.9\Discord.exe) widen to the parent folder,
    /// so Update.exe is covered too.
    /// </summary>
    public string? ScopeFolderFor(string exePath)
    {
        var dir = Path.GetDirectoryName(Normalize(exePath));
        if (string.IsNullOrEmpty(dir)) return null;
        dir = Normalize(dir);
        var name = Path.GetFileName(dir);
        if (VersionedAppDir().IsMatch(name) || VersionDir().IsMatch(name))
        {
            var parent = Path.GetDirectoryName(dir);
            if (!string.IsNullOrEmpty(parent) && !IsGenericDir(parent)) dir = Normalize(parent);
        }
        return IsGenericDir(dir) ? null : dir;
    }

    public static string HumanMessage(ProtectionReason r) => r switch
    {
        ProtectionReason.PartOfWindows => "Это часть Windows. Если отрезать её от интернета, сломается сам компьютер, поэтому барсук так делать не будет.",
        ProtectionReason.Zapretoinator => "Это сам Запрещатороинатор. Барсук не может запретить интернет сам себе.",
        ProtectionReason.NotAnExe => "Это не программа. Перетащи ярлык программы или её .exe файл.",
        ProtectionReason.NotFound => "Барсук не нашёл такой файл. Возможно, программу удалили или переместили.",
        _ => "",
    };
}
