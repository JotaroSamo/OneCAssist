using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OneCAssist.Metadata;

internal sealed class WorkspaceIndex
{
    internal readonly record struct Hit(string File, int Row, string Name, string Owner, bool Call, string Preview, string Context = "", string? Receiver = null);
    private readonly record struct Position(int Row, string Owner, bool Call, string? Receiver);
    private sealed record Entry(long Time, long Size, int Length, HashSet<string> Methods, string File, (string name, int row)[] Headers,
        string[] Lines, Dictionary<string, Position[]> Matches, Dictionary<string, (string name, Position pos)[]> Calls);
    private static readonly Regex Token = new(
        @"//.*|""(?:""""|[^""])*""?|[\p{L}_][\p{L}\p{Nd}_]*|\S",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly Dictionary<string, Entry> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Entry>> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Entry>> _methods = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Entry> _shadowed = new(ReferenceEqualityComparer.Instance);
    private WorkspaceIndex? _disk;
    internal int Changed { get; private set; }

    internal bool TryMethods(string path, out HashSet<string> methods, out int length)
    {
        if (_files.TryGetValue(path, out var entry))
        {
            methods = entry.Methods;
            length = entry.Length;
            return true;
        }
        methods = new(StringComparer.OrdinalIgnoreCase);
        length = 0;
        return false;
    }

    internal static WorkspaceIndex Load(string root, WorkspaceIndex? previous = null, Func<bool>? cancelled = null)
    {
        var index = new WorkspaceIndex();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(root, "*.bsl", options))
        {
            if (cancelled?.Invoke() == true) break;
            try
            {
                var file = new FileInfo(path);
                long time = file.LastWriteTimeUtc.Ticks, size = file.Length;
                if (previous == null || !previous._files.TryGetValue(path, out var entry)
                    || time != entry.Time || size != entry.Size)
                {
                    var text = BslScanner.Normalize(File.ReadAllText(path));
                    entry = Parse(Path.GetRelativePath(root, path), text, time, size);
                    index.Changed++;
                }
                index.Add(path, entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Log.Debug($"Индекс: {ex.Message}"); }
        }
        return index;
    }

    private static Entry Parse(string relative, string text, long time, long size)
    {
        var lines = text.Split('\n');
        var headers = new List<(string, int)>();
        var matches = Scan(relative, lines, headers).GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(h => new Position(h.Row, h.Owner, h.Call, h.Receiver)).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase);
        var calls = matches.SelectMany(kv => kv.Value.Where(p => p.Call).Select(p => (name: kv.Key, pos: p)))
            .GroupBy(x => x.pos.Owner, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.pos.Row).ToArray(), StringComparer.OrdinalIgnoreCase);
        return new Entry(time, size, text.Length, BslScanner.MethodNames(text), relative, headers.ToArray(), lines, matches, calls);
    }

    private void Add(string path, Entry entry)
    {
        _files.Add(path, entry);
        foreach (var method in entry.Methods) Append(_methods, method);
        foreach (var name in entry.Matches.Keys) Append(_names, name);

        void Append(Dictionary<string, List<Entry>> map, string key)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = new();
            list.Add(entry);
        }
    }

    // Per-search overlay: never mutate the index shared with the metadata loader.
    internal static WorkspaceIndex WithEditors(WorkspaceIndex? disk,
        IEnumerable<(string path, string label, string text)> editors)
    {
        var result = new WorkspaceIndex { _disk = disk };
        foreach (var (path, label, text) in editors)
        {
            if (disk != null && disk._files.TryGetValue(path, out var original)) result._shadowed.Add(original);
            result.Add(path, Parse(label, BslScanner.Normalize(text), 0, 0));
        }
        return result;
    }

    private Entry? FileAt(string path) => _files.GetValueOrDefault(path) ?? _disk?._files.GetValueOrDefault(path);

    private IEnumerable<Entry> Entries(string name, bool methods)
    {
        if ((methods ? _methods : _names).TryGetValue(name, out var local))
            foreach (var file in local) yield return file;
        if (_disk != null && (methods ? _disk._methods : _disk._names).TryGetValue(name, out var stored))
            foreach (var file in stored)
                if (!_shadowed.Contains(file)) yield return file;
    }

    internal IEnumerable<(string file, string name, int row, string[] lines)> Headers(Func<bool> cancelled)
    {
        var entries = _disk == null ? _files.Values.AsEnumerable() :
            _files.Values.Concat(_disk._files.Values.Where(f => !_shadowed.Contains(f)));
        foreach (var file in entries)
        {
            if (cancelled()) yield break;
            foreach (var (name, row) in file.Headers) yield return (file.File, name, row, file.Lines);
        }
    }

    private static IEnumerable<Hit> Scan(string path, string[] lines, List<(string, int)> headers)
    {
        string owner = "";
        string? receiver = null;
        Hit? pending = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line[0] is '|' or '#' or '&') continue;
            bool header = false;
            foreach (Match m in Token.Matches(line))
            {
                string name = m.Value;
                if (name.StartsWith("//", StringComparison.Ordinal)) break;
                string? prefix = receiver;
                receiver = null;
                if (name == ".")
                    receiver = pending is not { } prev || prev.Receiver == "" ? "" :
                        prev.Receiver == null ? prev.Name : prev.Receiver.Contains('.') ? "" : prev.Receiver + "." + prev.Name;
                if (pending != null)
                {
                    bool call = name == "(" && pending.Value.Name.ToUpperInvariant() is not
                        ("ЕСЛИ" or "IF" or "ИНАЧЕЕСЛИ" or "ELSIF" or "ПОКА" or "WHILE" or "ВОЗВРАТ" or "RETURN"
                        or "И" or "AND" or "ИЛИ" or "OR" or "НЕ" or "NOT" or "НОВЫЙ" or "NEW");
                    yield return pending.Value with { Call = call, Receiver = call ? pending.Value.Receiver : null };
                    pending = null;
                }
                if (!char.IsLetter(name[0]) && name[0] != '_') continue;
                switch (name.ToUpperInvariant())
                {
                    case "ПРОЦЕДУРА": case "ФУНКЦИЯ": case "FUNCTION": case "PROCEDURE":
                        header = true; continue;
                    case "КОНЕЦПРОЦЕДУРЫ": case "КОНЕЦФУНКЦИИ": case "ENDFUNCTION": case "ENDPROCEDURE":
                        owner = ""; continue;
                }
                if (header) { owner = name; header = false; headers.Add((name, i)); yield return new(path, i, name, owner, false, line); }
                else pending = new(path, i, name, owner, false, line, Receiver: prefix);
            }
        }
        if (pending != null) yield return pending.Value;
    }

    private static IEnumerable<(string name, Position pos)> Positions(Entry file, string name, bool outgoing)
    {
        if (outgoing)
        {
            if (file.Calls.TryGetValue(name, out var calls))
                foreach (var call in calls) yield return call;
        }
        else foreach (var pos in file.Matches[name]) yield return (name, pos);
    }

    // An unresolved object member is a leaf. Never expand it into every method with that spelling.
    private Entry? Resolve(Entry from, string name, string? receiver, Func<string[], string?>? resolveModule)
    {
        if (receiver != null)
        {
            if (receiver.Length == 0) return null;
            if (receiver.ToUpperInvariant() is "ЭТОТОБЪЕКТ" or "ЭТАФОРМА" or "THISOBJECT" or "THISFORM") return from;
            return resolveModule?.Invoke(receiver.Split('.')) is { } path ? FileAt(path) : null;
        }
        if (from.Methods.Contains(name)) return from;
        using var matches = Entries(name, true).GetEnumerator();
        if (!matches.MoveNext()) return null;
        var first = matches.Current;
        return matches.MoveNext() ? null : first;
    }

    internal IEnumerable<(Hit hit, int depth)> Find(string word, bool callers, bool outgoing = false,
        string? sourcePath = null, Func<string[], string?>? resolveModule = null,
        Func<Hit, int, bool>? include = null, Func<bool>? cancelled = null)
    {
        var queue = new Queue<(string name, int depth, Entry? source)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var source = sourcePath == null ? null : FileAt(sourcePath);
        if (sourcePath != null && source == null) yield break;
        if (source != null) visited.Add(source.File + "\0" + word);
        queue.Enqueue((word, 0, source));
        while (queue.TryDequeue(out var next))
        {
            var candidates = outgoing && next.source != null ? new[] { next.source } : Entries(next.name, false);
            foreach (var file in candidates)
            foreach (var (name, pos) in Positions(file, next.name, outgoing))
            {
                if (cancelled?.Invoke() == true) yield break;
                if (callers && !pos.Call) continue;
                var target = outgoing || callers && next.source != null ? Resolve(file, name, pos.Receiver, resolveModule) : null;
                if (callers && next.source != null && target != next.source) continue;
                var hit = new Hit(file.File, pos.Row, name, pos.Owner, pos.Call, file.Lines[pos.Row].Trim());
                if (include == null || include(hit, next.depth))
                {
                    int start = Math.Max(0, pos.Row - 3);
                    int end = Math.Min(file.Lines.Length, pos.Row + 4);
                    string context = string.Join("\n", Enumerable.Range(start, end - start).Select(i =>
                        $"{(i == pos.Row ? "›" : " ")} {i + 1}  {file.Lines[i][..Math.Min(180, file.Lines[i].Length)]}"));
                    yield return (hit with { Context = context }, next.depth);
                }
                string follow = outgoing ? name : hit.Owner;
                var destination = outgoing ? target : file;
                if ((!callers && !outgoing) || follow.Length == 0 || destination == null) continue;
                if (source == null && follow.Equals(word, StringComparison.OrdinalIgnoreCase)) continue;
                if (visited.Add(destination.File + "\0" + follow))
                    queue.Enqueue((follow, next.depth + 1, destination));
            }
        }
    }
}
