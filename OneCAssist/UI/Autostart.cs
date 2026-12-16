using System;
using Microsoft.Win32;

namespace OneCAssist.UI;

/// <summary>
/// "Start with Windows" for the current user: HKCU\Software\Microsoft\Windows\CurrentVersion\Run\OneCAssist.
/// No admin rights needed. The registry value is the source of truth (the user may remove it elsewhere).
/// </summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OneCAssist";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string s && s.Length > 0;
            }
            catch { return false; }
        }
    }

    public static bool Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled) key.SetValue(ValueName, Command);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Write(enabled ? $"автозапуск включён: {Command}" : "автозапуск выключен");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("autostart: " + ex.Message);
            return false;
        }
    }

    /// <summary>The exe was moved or updated to another folder: point the entry at the running exe.</summary>
    public static void RefreshPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string s && s.Length > 0 && !string.Equals(s, Command, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(ValueName, Command);
                Log.Write($"автозапуск: путь обновлён на {Command}");
            }
        }
        catch (Exception ex) { Log.Debug("autostart refresh: " + ex.Message); }
    }
}
