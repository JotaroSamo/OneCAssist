using System;
using System.IO;

namespace OneCAssist;

/// <summary>Where user data lives. The --e2e robot redirects it so tests never touch the user's settings and statistics.</summary>
internal static class AppPaths
{
    internal const string OverrideVariable = "ONECASSIST_DATA";
    private static readonly string? Override = Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } v ? v : null;

    internal static bool Isolated => Override != null;
    internal static string Data(string file) => Path.Combine(Override ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneCAssist"), file);
}
