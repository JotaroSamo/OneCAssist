using System;
using System.IO;
using System.Text.Json;

namespace OneCAssist.UI;

/// <summary>User settings in %APPDATA%\OneCAssist\settings.json.</summary>
internal sealed class Settings
{
    public string Theme { get; set; } = UI.Theme.All[0].Name;
    public float FontSize { get; set; } = 10f;
    public bool ShowDocs { get; set; } = true;
    public bool InsertParens { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool AcceptOnEnter { get; set; } = true;
    public bool ShowSignature { get; set; } = true;
    public bool DefinitionOnF12 { get; set; } // opt in to overriding the platform shortcut
    internal const string DefaultLetters = "FBUMERDGHJP";
    public string CommandLetters { get; set; } = DefaultLetters;

    internal static string ValidLetters(string? value)
    {
        if (value?.Length == DefaultLetters.Length - 1) value += value.Contains(DefaultLetters[^1]) ? '-' : DefaultLetters[^1]; // before 1.11
        if (value == null || value.Length != DefaultLetters.Length) return DefaultLetters;
        for (int i = 0; i < value.Length; i++)
            if (value[i] != '-' && (value[i] is < 'A' or > 'Z' || value.IndexOf(value[i]) != i))
                return DefaultLetters;
        return value;
    }

    internal static string Rebind(string letters, int index, char key)
    {
        var result = letters.ToCharArray();
        int previous = letters.IndexOf(key);
        if (key != '-' && previous >= 0) result[previous] = result[index];
        result[index] = key;
        return new string(result);
    }
    public bool RenameOnF2 { get; set; }
    public bool DoubleShiftSearch { get; set; } = true;
    public bool AutoSemicolon { get; set; }
    public bool AutoPairs { get; set; }
    public bool AutoBlocks { get; set; }
    public bool LineShortcuts { get; set; }
    public bool ExtractShortcuts { get; set; } = true;
    public bool ParameterHints { get; set; } = true;
    public bool PredictNext { get; set; } = true;    // guessed next statement after Enter, Tab inserts it
    public bool CheckUpdates { get; set; }
    public bool ShowTypeHints { get; set; } = true;
    public bool UnderlineErrors { get; set; } = true;
    public bool UnusedLocals { get; set; } = true;
    public bool PreferOwnListAfterDot { get; set; } = true;
    public bool LiveMetadata { get; set; } = true;
    public bool ShowProblemHint { get; set; } = true;  // problem of the caret line above it (Alt+Enter fixes)
    public string MetadataPath { get; set; } = "";   // folder of "Выгрузить конфигурацию в файлы", "" = none
    public bool Snippets { get; set; } = true;
    public int ListRows { get; set; } = 10;          // visible rows in the completion list
    public bool SidePanel { get; set; }              // panel beside the Configurator
    public bool PanelCollapsed { get; set; }
    public bool PanelProblems { get; set; }          // the tab "Проблемы" is open
    public bool ShowFooter { get; set; } = true;     // key hints line under the list
    public bool AlignAssignments { get; set; }       // formatter: line up '=' in blocks of assignments
    public bool KeywordCase { get; set; } = true;    // formatter: canonical case of keywords and global functions

    private static string PathName => AppPaths.Data("settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(PathName))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathName)) ?? new Settings();
                s.FontSize = float.IsFinite(s.FontSize) ? Math.Clamp(s.FontSize, 6f, 24f) : 10f; // hand-edited file
                s.ListRows = Math.Clamp(s.ListRows, 3, 30);
                s.CommandLetters = ValidLetters(s.CommandLetters);
                return s;
            }
        }
        catch (Exception ex) { Log.Write("settings: " + ex.Message); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("settings: " + ex.Message); }
    }
}
