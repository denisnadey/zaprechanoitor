using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zapret.Core.Native;

namespace Zapret.App;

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

public static class Icons
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? For(string exePath)
    {
        lock (Cache)
            if (Cache.TryGetValue(exePath, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            if (File.Exists(exePath))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (icon is not null)
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    img = bs;
                }
            }
        }
        catch
        {
            // no icon: the card shows the first letter instead
        }
        lock (Cache) Cache[exePath] = img;
        return img;
    }
}

public sealed record CatalogEntry(string Path, string Name, bool Running);

/// <summary>Programs for the picker: running windows and Start menu shortcuts.</summary>
public static class ProgramCatalog
{
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static List<CatalogEntry> Running()
    {
        var self = Environment.ProcessId;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CatalogEntry>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == self || p.MainWindowHandle == IntPtr.Zero) continue;
                var path = ProcessNative.ImagePath(p.Id);
                if (path is null || path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) || !seen.Add(path)) continue;
                var name = !string.IsNullOrWhiteSpace(p.MainModule?.FileVersionInfo.FileDescription)
                    ? p.MainModule!.FileVersionInfo.FileDescription!
                    : System.IO.Path.GetFileNameWithoutExtension(path);
                list.Add(new CatalogEntry(path, name.Trim(), true));
            }
            catch
            {
                // access denied etc.
            }
            finally
            {
                p.Dispose();
            }
        }
        return list.OrderBy(e => e.Name).ToList();
    }

    public static List<CatalogEntry> Installed()
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CatalogEntry>();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        foreach (var d in dirs.Where(Directory.Exists))
        {
            foreach (var lnk in Directory.EnumerateFiles(d, "*.lnk", opts))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(lnk);
                var lower = name.ToLowerInvariant();
                if (lower.Contains("uninstall") || lower.Contains("удал") || lower.Contains("readme") || lower.Contains("help")) continue;
                var target = ShortcutResolver.Resolve(lnk);
                if (target is null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (target.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(target) || !seen.Add(target)) continue;
                list.Add(new CatalogEntry(target, name, false));
            }
        }
        return list.OrderBy(e => e.Name).ToList();
    }

    /// <summary>Kills every running copy of the exe (same user) and starts it again.</summary>
    public static void Restart(string exePath)
    {
        foreach (var p in Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(exePath)))
        {
            try
            {
                if (string.Equals(ProcessNative.ImagePath(p.Id), exePath, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(5000);
                }
            }
            catch
            {
                // not ours to kill
            }
            finally
            {
                p.Dispose();
            }
        }
        Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(exePath) });
    }
}

public static class Ru
{
    public static readonly System.Globalization.CultureInfo Culture = new("ru-RU");

    /// <summary>Russian plural: Plural(5, "попытку", "попытки", "попыток").</summary>
    public static string Plural(long n, string one, string few, string many)
    {
        var n10 = n % 10;
        var n100 = n % 100;
        if (n10 == 1 && n100 != 11) return one;
        if (n10 is >= 2 and <= 4 && (n100 < 12 || n100 > 14)) return few;
        return many;
    }
}
