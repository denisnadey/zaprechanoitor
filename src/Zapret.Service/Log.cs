using Zapret.Core.Rules;

namespace Zapret.Service;

/// <summary>Tiny file logger: %ProgramData%\Zapretoinator\service.log (rotated at 2 MB).</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string PathName => System.IO.Path.Combine(JsonStore.DataDir, "service.log");

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? e = null) => Write("ERROR", e is null ? msg : $"{msg}: {e}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(JsonStore.DataDir);
                var fi = new FileInfo(PathName);
                if (fi.Exists && fi.Length > 2_000_000)
                {
                    File.Copy(PathName, PathName + ".1", true);
                    File.WriteAllText(PathName, "");
                }
                File.AppendAllText(PathName, line + Environment.NewLine);
            }
            catch
            {
                // logging must never break blocking
            }
        }
        if (Environment.UserInteractive) Console.WriteLine(line);
    }
}
