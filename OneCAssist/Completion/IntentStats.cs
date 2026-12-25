using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace OneCAssist.Completion;

/// <summary>One statement of a method. Code has string contents blanked; Text is the source. Both have the same length.</summary>
internal readonly record struct Statement(string Code, string Text, int Line);

/// <summary>
/// Counts which statement follows which in real modules. Variables become numbered slots, so
/// "Выборка = Р.Выбрать();" teaches the same thing whatever the variables are called.
/// Everything stays in memory on this computer.
/// </summary>
internal sealed class IntentStats
{
    private const char Slot = '\u0001', Fresh = '\u0002';
    private const int MaxContexts = 150_000, MaxLength = 140;
    private readonly Dictionary<string, Dictionary<string, int>> _next = new();
    internal int Statements { get; private set; }

    // ------------------------------------------------------------------ reading code

    /// <summary>Splits lines into statements: up to ';' or a block word that ends a line. Broken code gives fewer statements, never an error.</summary>
    internal static List<Statement> Split(IReadOnlyList<string> lines, int from, int to)
    {
        var res = new List<Statement>();
        var code = new StringBuilder();
        var text = new StringBuilder();
        int first = -1;
        bool str = false;
        void Flush()
        {
            string c = code.ToString();
            int a = 0, b = c.Length;
            while (a < b && char.IsWhiteSpace(c[a])) a++;
            while (b > a && char.IsWhiteSpace(c[b - 1])) b--;
            if (b > a) res.Add(new Statement(c[a..b], text.ToString(a, b - a), first));
            code.Clear(); text.Clear(); first = -1;
        }
        for (int li = Math.Max(0, from); li <= to && li < lines.Count; li++)
        {
            string line = lines[li], t = line.TrimStart(' ', '\t');
            if (str && t.StartsWith("//", StringComparison.Ordinal)) continue;
            if (str && t.Length == 0 && ModuleModel.StringGoesOn(lines, li)) continue;
            if (str && !t.StartsWith('|')) { str = false; Flush(); } // the quote was never closed
            if (!str && t.Length > 0 && t[0] is '#' or '&') { Flush(); continue; }
            if (code.Length > 0) { code.Append('\n'); text.Append('\n'); }
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (!str && c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
                if (!str && !CodeContext.IsIdentChar(c) && i > 0 && CodeContext.IsIdentChar(line[i - 1]) && BlockWords.Contains(LastWord(code)) &&
                    !LastWord(code).Equals("Экспорт", StringComparison.OrdinalIgnoreCase)) Flush(); // "Если А Тогда Возврат; КонецЕсли;"
                if (first < 0 && !char.IsWhiteSpace(c)) first = li;
                if (c == '"') str = !str;
                code.Append(str && c != '"' ? '_' : c);
                text.Append(c);
                if (!str && c == ';') Flush();
            }
            if (!str && (BlockWords.Contains(LastWord(code)) || EndsMethodLine(code))) Flush();
        }
        Flush();
        return res;
    }

    private static readonly HashSet<string> BlockWords = new(StringComparer.OrdinalIgnoreCase)
        { "Тогда", "Цикл", "Попытка", "Исключение", "Иначе", "Экспорт", "Then", "Do", "Try", "Except", "Else", "Export" };

    /// <summary>A method header with all its brackets closed, or the end of a method: neither has ';'.</summary>
    private static bool EndsMethodLine(StringBuilder s)
    {
        if (s.Length == 0 || s.Length > 4000) return false;
        string c = s.ToString().TrimStart();
        if (FirstWord(c).ToUpperInvariant() is "КОНЕЦПРОЦЕДУРЫ" or "КОНЕЦФУНКЦИИ" or "ENDPROCEDURE" or "ENDFUNCTION") return true;
        return IsHeader(c) && c.Contains('(') && c.Count(x => x == '(') == c.Count(x => x == ')');
    }

    private static string LastWord(StringBuilder s)
    {
        int e = s.Length;
        while (e > 0 && char.IsWhiteSpace(s[e - 1])) e--;
        int b = e;
        while (b > 0 && CodeContext.IsIdentChar(s[b - 1])) b--;
        return s.ToString(b, e - b);
    }

    internal static string FirstWord(string s)
    {
        int e = 0;
        while (e < s.Length && CodeContext.IsIdentChar(s[e])) e++;
        return s[..e];
    }

    /// <summary>Names a statement needs from its surroundings: not members, not keywords, not what follows Новый, not the variable it creates.</summary>
    internal static IEnumerable<(string name, bool call)> Needs(string code)
    {
        string previous = "";
        int index = 0;
        bool loop = FirstWord(code).ToUpperInvariant() is "ДЛЯ" or "FOR";
        foreach (var (at, w, head) in Words(code))
        {
            string before = previous;
            previous = w;
            int p = at - 1, n = at + w.Length;
            while (p >= 0 && char.IsWhiteSpace(code[p])) p--;
            while (n < code.Length && char.IsWhiteSpace(code[n])) n++;
            bool call = n < code.Length && code[n] == '(';
            if (char.IsDigit(w[0]) || p >= 0 && code[p] == '.' || ModuleModel.ReservedWords.Contains(w)) continue;
            if (before.ToUpperInvariant() is "НОВЫЙ" or "NEW") continue;
            bool target = index++ == 0 && !call && (loop || at == 0 && n < code.Length && code[n] == '=');
            if (!target) yield return (w, call);
        }
    }

    /// <summary>Words of a statement: position, text, and whether it can be a variable (not a member, a call or a keyword).</summary>
    private static IEnumerable<(int at, string word, bool head)> Words(string code)
    {
        for (int i = 0; i < code.Length; i++)
        {
            if (code[i] == '"') { while (++i < code.Length && code[i] != '"') { } continue; }
            if (!CodeContext.IsIdentChar(code[i])) continue;
            int b = i;
            while (i < code.Length && CodeContext.IsIdentChar(code[i])) i++;
            int p = b - 1, n = i;
            while (p >= 0 && char.IsWhiteSpace(code[p])) p--;
            while (n < code.Length && char.IsWhiteSpace(code[n])) n++;
            string w = code[b..i];
            yield return (b, w, !char.IsDigit(w[0]) && (p < 0 || code[p] is not ('.' or '&' or '~')) &&
                (n >= code.Length || code[n] != '(') && !ModuleModel.ReservedWords.Contains(w));
            i--;
        }
    }

    // ------------------------------------------------------------------ learning

    private static readonly HashSet<string> SkipNext = new(StringComparer.OrdinalIgnoreCase)
    {
        "КонецЕсли", "КонецЦикла", "КонецПопытки", "КонецПроцедуры", "КонецФункции", "Иначе", "ИначеЕсли", "Исключение", "Попытка",
        "Процедура", "Функция", "Асинх", "Перем", "Перейти",
        "EndIf", "EndDo", "EndTry", "EndProcedure", "EndFunction", "Else", "ElsIf", "Except", "Try", "Procedure", "Function", "Async", "Var", "Goto",
    };

    internal static bool IsHeader(string code) => FirstWord(code).ToUpperInvariant() is "ПРОЦЕДУРА" or "ФУНКЦИЯ" or "АСИНХ" or "PROCEDURE" or "FUNCTION" or "ASYNC";

    internal void Learn(IReadOnlyList<string> lines, int weight = 1)
    {
        var all = Split(lines, 0, lines.Count - 1);
        for (int i = 0; i < all.Count;)
        {
            if (!IsHeader(all[i].Code)) { i++; continue; }
            int end = i + 1;
            while (end < all.Count && !IsHeader(all[end].Code) &&
                   FirstWord(all[end].Code).ToUpperInvariant() is not ("КОНЕЦПРОЦЕДУРЫ" or "КОНЕЦФУНКЦИИ" or "ENDPROCEDURE" or "ENDFUNCTION")) end++;
            LearnMethod(all.GetRange(i, end - i), weight);
            i = Math.Max(end, i + 1);
        }
    }

    internal static HashSet<string> Variables(IEnumerable<Statement> method)
    {
        var vars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in method)
        {
            if (IsHeader(s.Code))
            {
                foreach (var (_, w, head) in Words(s.Code)) if (head) vars.Add(w);
                continue;
            }
            var words = Words(s.Code).Take(3).ToList();
            if (words.Count == 0) continue;
            string first = words[0].word.ToUpperInvariant();
            if (first is "ДЛЯ" or "FOR") { foreach (var (_, w, head) in words.Skip(1)) if (head) { vars.Add(w); break; } }
            else if (first is "ПЕРЕМ" or "VAR") foreach (var (_, w, head) in Words(s.Code)) { if (head) vars.Add(w); }
            else if (words[0].head && s.Code.AsSpan(words[0].at + words[0].word.Length).TrimStart().StartsWith("=")) vars.Add(words[0].word);
        }
        return vars;
    }

    private void LearnMethod(List<Statement> method, int weight)
    {
        var vars = Variables(method);
        for (int i = 1; i < method.Count; i++)
        {
            Statements++;
            var next = method[i];
            if (next.Code.Contains('\n') || next.Code.Length > MaxLength || SkipNext.Contains(FirstWord(next.Code))) continue;
            foreach (int depth in new[] { 1, 2 })
            {
                if (i < depth) break;
                var slots = new List<string>();
                if (Key(method, i, depth, vars, slots) is not { } key || Shape(next, vars, slots) is not { } shape) continue;
                if (!_next.TryGetValue(key, out var seen))
                {
                    if (_next.Count >= MaxContexts) { Prune(); if (_next.Count >= MaxContexts * 3 / 4) continue; }
                    _next[key] = seen = new(StringComparer.OrdinalIgnoreCase);
                }
                if (seen.Count < 32 || seen.ContainsKey(shape)) seen[shape] = seen.GetValueOrDefault(shape) + weight;
            }
        }
    }

    /// <summary>Drops what was seen once: it is never offered.</summary>
    private void Prune()
    {
        foreach (var key in _next.Where(x => x.Value.Values.All(n => n < 2)).Select(x => x.Key).ToList()) _next.Remove(key);
    }

    /// <summary>The statements before position i as a context key; fills the slots with the variables in order.</summary>
    private static string? Key(IReadOnlyList<Statement> method, int i, int depth, HashSet<string> vars, List<string> slots)
    {
        var sb = new StringBuilder();
        for (int k = i - depth; k < i; k++)
        {
            var s = method[k];
            if (IsHeader(s.Code)) return null; // parameters of another method say nothing
            if (FirstWord(s.Code).ToUpperInvariant() is "КОНЕЦЕСЛИ" or "КОНЕЦЦИКЛА" or "КОНЕЦПОПЫТКИ" or "ENDIF" or "ENDDO" or "ENDTRY") return null;
            if (s.Code.Length > 4000) return null;
            int from = 0;
            void Raw(int to)
            {
                bool str = false;
                foreach (char c in s.Code.AsSpan(from, to - from))
                {
                    if (c == '"') { str = !str; sb.Append(c); }
                    else if (!str && !char.IsWhiteSpace(c)) sb.Append(char.ToUpperInvariant(c));
                }
            }
            foreach (var (at, w, head) in Words(s.Code))
            {
                if (!head || !vars.Contains(w)) continue;
                Raw(at);
                sb.Append(Slot).Append((char)('0' + SlotOf(slots, w)));
                from = at + w.Length;
            }
            Raw(s.Code.Length);
            sb.Append('\n');
        }
        return sb.Length > 400 ? null : sb.ToString();
    }

    private static int SlotOf(List<string> slots, string w)
    {
        int n = slots.FindIndex(s => s.Equals(w, StringComparison.OrdinalIgnoreCase));
        if (n < 0) { n = slots.Count; slots.Add(w); }
        return n;
    }

    /// <summary>The next statement with slots; null when it reads a variable the context does not mention.</summary>
    private static string? Shape(Statement s, HashSet<string> vars, List<string> slots)
    {
        var sb = new StringBuilder();
        int from = 0;
        bool first = true;
        bool loop = FirstWord(s.Code).ToUpperInvariant() is "ДЛЯ" or "FOR";
        foreach (var (at, w, head) in Words(s.Code))
        {
            bool target = first && (loop ? head : at == 0);
            if (head) first = false;
            if (!head || !vars.Contains(w)) continue;
            int n = slots.FindIndex(x => x.Equals(w, StringComparison.OrdinalIgnoreCase));
            if (n < 0 && !(target && (loop || s.Code.AsSpan(w.Length).TrimStart().StartsWith("=")))) return null;
            sb.Append(s.Text, from, at - from);
            if (n < 0) sb.Append(Fresh).Append(w).Append(Fresh);
            else sb.Append(Slot).Append((char)('0' + n));
            from = at + w.Length;
        }
        return sb.Append(s.Text, from, s.Text.Length - from).ToString();
    }

    // ------------------------------------------------------------------ asking

    /// <summary>What usually follows these statements, with this method's variables: (code, shape, share, times seen).</summary>
    internal IEnumerable<(string code, string shape, double share, int count)> After(IReadOnlyList<Statement> before, HashSet<string> vars)
    {
        foreach (int depth in new[] { 2, 1 })
        {
            if (before.Count < depth) continue;
            var slots = new List<string>();
            if (Key(before, before.Count, depth, vars, slots) is not { } key || !_next.TryGetValue(key, out var seen)) continue;
            int total = seen.Values.Sum();
            foreach (var (shape, n) in seen.OrderByDescending(x => x.Value).Take(4))
                if (n >= 2 && Fill(shape, slots, vars) is { } code) yield return (code, shape, n / (total + 1.5), n);
        }
    }

    private static string? Fill(string shape, List<string> slots, HashSet<string> vars)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < shape.Length; i++)
        {
            if (shape[i] == Slot)
            {
                int n = shape[++i] - '0';
                if (n >= slots.Count) return null;
                sb.Append(slots[n]);
            }
            else if (shape[i] == Fresh)
            {
                int e = shape.IndexOf(Fresh, i + 1);
                string name = shape[(i + 1)..e];
                if (vars.Contains(name)) return null; // the name is already taken by something else here
                sb.Append(name);
                i = e;
            }
            else sb.Append(shape[i]);
        }
        return sb.ToString();
    }

    /// <summary>Reads the modules of the configuration dump. Own low-priority thread; stops by time and by cancel.</summary>
    internal static IntentStats FromFolder(string root, Func<bool> cancelled, int seconds = 30)
    {
        var stats = new IntentStats();
        var time = Stopwatch.StartNew();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(root, "*.bsl", options))
        {
            if (cancelled() || time.Elapsed.TotalSeconds > seconds) break;
            try
            {
                if (new FileInfo(path).Length > 4_000_000) continue;
                stats.Learn(File.ReadAllLines(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Debug("привычки: " + ex.Message); }
        }
        stats.Prune();
        stats._next.TrimExcess();
        return stats;
    }
}
