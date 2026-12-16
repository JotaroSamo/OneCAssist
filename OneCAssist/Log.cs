using System;
using System.IO;

namespace OneCAssist;

internal static class Log
{
    public static bool Verbose;
    private static string? _file;
    private static readonly object Gate = new();

    /// <summary>%LOCALAPPDATA%\OneCAssist\onecassist.log — used when there is no console (started by double-click).</summary>
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneCAssist", "onecassist.log");

    public static void ToFile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 2_000_000) File.Delete(FilePath); // keep it small
            _file = FilePath;
        }
        catch { _file = null; }
    }

    public static void Write(string s)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} {s}";
        if (_file == null)
        {
            try { Console.WriteLine(line); } catch { } // console may be detached (double-click start)
            return;
        }
        lock (Gate)
        {
            try { File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}"); } catch { }
        }
    }

    public static void Debug(string s) { if (Verbose) Write(s); }
}
