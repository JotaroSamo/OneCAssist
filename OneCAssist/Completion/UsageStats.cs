using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OneCAssist.Completion;

/// <summary>
/// Remembers what the user accepts (count + last time) and boosts it, like Rider's ML-free ranking.
/// Stored in %APPDATA%\OneCAssist\usage.json.
/// </summary>
internal sealed class UsageStats // thread-safe: Save() is also called from the UI thread on exit
{
    public sealed class Entry { public int Count { get; set; } public DateTime Last { get; set; } }

    private readonly Dictionary<string, Entry> _data = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;
    private int _dirty;

    public UsageStats(string? path)
    {
        _path = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path));
            if (d != null) foreach (var (k, v) in d) _data[k] = v;
        }
        catch (Exception ex) { Log.Write("usage: " + ex.Message); }
    }

    public static string DefaultPath => AppPaths.Data("usage.json");

    public void Record(string text)
    {
        lock (_data)
        {
            if (!_data.TryGetValue(text, out var e)) _data[text] = e = new Entry();
            e.Count++;
            e.Last = DateTime.UtcNow;
            _dirty++;
        }
        if (_dirty >= 10) Save();
    }

    public int Count(string text) { lock (_data) return _data.TryGetValue(text, out var e) ? e.Count : 0; }

    /// <summary>0..60: frequency (log-ish) + recency.</summary>
    public int Boost(string text)
    {
        Entry? e;
        lock (_data) if (!_data.TryGetValue(text, out e)) return 0;
        int freq = e.Count switch { >= 30 => 30, >= 10 => 22, >= 4 => 15, _ => 8 };
        double minutes = (DateTime.UtcNow - e.Last).TotalMinutes;
        int recent = minutes < 5 ? 30 : minutes < 60 ? 18 : minutes < 60 * 24 ? 8 : 0;
        return freq + recent;
    }

    public void Save()
    {
        if (_path == null || _dirty == 0) return;
        try
        {
            string json;
            lock (_data)
            {
                if (_data.Count > 5000) Prune();
                json = JsonSerializer.Serialize(_data);
                _dirty = 0;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, json);
        }
        catch (Exception ex) { Log.Write("usage: " + ex.Message); }
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow.AddDays(-90);
        foreach (var k in new List<string>(_data.Keys))
            if (_data[k].Last < cutoff && _data[k].Count < 3) _data.Remove(k);
    }
}
