using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Zapret.Core.Shell;

public static class ShortcutResolver
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
    }

    /// <summary>Returns the target of a .lnk file, or null.</summary>
    public static string? Resolve(string lnkPath)
    {
        try
        {
            var link = new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            Marshal.FinalReleaseComObject(link);
            var target = sb.ToString();
            return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Turns whatever the user dropped (exe, lnk) into an exe path and a display name.</summary>
    public static (string Path, string? Name)? ToExe(string dropped)
    {
        if (dropped.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var t = Resolve(dropped);
            return t is null ? null : (t, System.IO.Path.GetFileNameWithoutExtension(dropped));
        }
        return (dropped, null);
    }
}

/// <summary>
/// Executables that have their own Start menu shortcut, i.e. programs the user runs on their own
/// (browsers, mail, office). A blocked program that opens one of them (a link in the browser) must
/// not drag it into the block.
/// </summary>
public sealed class IndependentApps
{
    private HashSet<string> _set = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _loadedUtc = DateTime.MinValue;
    private readonly object _gate = new();

    public static IEnumerable<string> StartMenuDirs()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        var users = ProfilesDirectory();
        IEnumerable<string> profiles;
        try { profiles = Directory.EnumerateDirectories(users); } catch { profiles = Array.Empty<string>(); }
        foreach (var p in profiles)
            yield return Path.Combine(p, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs");
    }

    public static string ProfilesDirectory()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            if (k?.GetValue("ProfilesDirectory") is string v) return Environment.ExpandEnvironmentVariables(v);
        }
        catch { }
        return @"C:\Users";
    }

    public void Refresh()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        foreach (var dir in StartMenuDirs())
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", opts))
                {
                    var t = ShortcutResolver.Resolve(lnk);
                    if (t is not null && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) set.Add(Rules.PathPolicy.Normalize(t));
                }
            }
            catch
            {
                // unreadable profile
            }
        }
        lock (_gate)
        {
            _set = set;
            _loadedUtc = DateTime.UtcNow;
        }
    }

    public bool IsStale { get { lock (_gate) return (DateTime.UtcNow - _loadedUtc).TotalMinutes > 5; } }

    public bool Contains(string exe)
    {
        lock (_gate) return _set.Contains(Rules.PathPolicy.Normalize(exe));
    }
}
