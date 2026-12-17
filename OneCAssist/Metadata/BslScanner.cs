using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace OneCAssist.Metadata;

/// <summary>
/// Minimal standalone scanner of procedure/function headers in .bsl text (independent of the completion engine).
/// Survives unfinished code: a header without ')' is still reported, with parameters up to the scan limit.
/// </summary>
internal static class BslScanner
{
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline;
    private const int MaxParamsScan = 4000;

    private static readonly Regex HeaderRx = new(
        @"^[ \t]*(?:(?<async>Асинх|Async)[ \t]+)?(?<kind>Процедура|Функция|Procedure|Function)[ \t]+(?<name>[\p{L}_][\p{L}\p{Nd}_]*)[ \t]*\(", RO);
    private static readonly Regex ExportRx = new(@"\G\s*(?:Экспорт|Export)(?![\p{L}\p{Nd}_])", RO);
    private static readonly Regex SpacesRx = new(@"\s+", RegexOptions.CultureInvariant);

    public static string Normalize(string text) =>
        text.IndexOf('\r') < 0 ? text : text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>All method headers. <paramref name="exportOnly"/> keeps only methods marked Экспорт.</summary>
    public static List<MdMethod> Scan(string text, bool exportOnly)
    {
        var result = new List<MdMethod>();
        text = Normalize(text);
        List<int>? lineStarts = null;
        foreach (Match m in HeaderRx.Matches(text))
        {
            int open = m.Index + m.Length;          // position right after '('
            int close = FindClose(text, open);
            bool isExport = close >= 0 && ExportRx.IsMatch(text, close + 1);
            if (exportOnly && !isExport) continue;

            lineStarts ??= LineStarts(text);
            int line = LineOf(lineStarts, m.Index);
            string rawParams = close >= 0 ? text.Substring(open, close - open)
                                          : text.Substring(open, Math.Min(MaxParamsScan, text.Length - open));
            result.Add(new MdMethod
            {
                Name = m.Groups["name"].Value,
                Async = m.Groups["async"].Success,
                IsFunction = m.Groups["kind"].Value.Equals("Функция", StringComparison.OrdinalIgnoreCase)
                          || m.Groups["kind"].Value.Equals("Function", StringComparison.OrdinalIgnoreCase),
                ParamsText = SpacesRx.Replace(StripComments(rawParams), " ").Trim(),
                Line = line + 1,
                DocComment = DocCommentAbove(text, lineStarts, line),
            });
        }
        return result;
    }

    /// <summary>Set of all procedure/function names (case-insensitive).</summary>
    public static HashSet<string> MethodNames(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in HeaderRx.Matches(Normalize(text))) set.Add(m.Groups["name"].Value);
        return set;
    }

    // Finds ')' closing the parameter list; skips string literals and line comments. -1 if not found.
    private static int FindClose(string text, int from)
    {
        int depth = 0, end = Math.Min(text.Length, from + MaxParamsScan);
        for (int i = from; i < end; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                // BSL strings: "" is an escaped quote; a multi-line string continues on lines starting with '|'.
                i++;
                while (i < end && !(text[i] == '"' && (i + 1 >= end || text[i + 1] != '"')))
                {
                    if (text[i] == '"') i++;
                    i++;
                }
            }
            else if (c == '/' && i + 1 < end && text[i + 1] == '/')
            {
                while (i < end && text[i] != '\n') i++;
            }
            else if (c == '(') depth++;
            else if (c == ')')
            {
                if (depth == 0) return i;
                depth--;
            }
            else if (c == ';') return -1; // header never contains ';' outside strings: unfinished header
        }
        return -1;
    }

    private static string StripComments(string s)
    {
        if (!s.Contains("//")) return s;
        var sb = new StringBuilder(s.Length);
        bool inStr = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\n') inStr = false;
            if (c == '"') inStr = !inStr;
            if (!inStr && c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                sb.Append('\n');
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static List<int> LineStarts(string text)
    {
        var list = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++) if (text[i] == '\n') list.Add(i + 1);
        return list;
    }

    private static int LineOf(List<int> starts, int pos)
    {
        int idx = starts.BinarySearch(pos);
        return idx >= 0 ? idx : ~idx - 1;
    }

    private static string GetLine(string text, List<int> starts, int line)
    {
        int s = starts[line];
        int e = line + 1 < starts.Count ? starts[line + 1] - 1 : text.Length;
        return text.Substring(s, Math.Max(0, e - s));
    }

    // The block of '//' lines directly above the header (compilation directives like &НаСервере are skipped).
    private static string DocCommentAbove(string text, List<int> starts, int headerLine)
    {
        int l = headerLine - 1;
        while (l >= 0 && GetLine(text, starts, l).TrimStart().StartsWith("&", StringComparison.Ordinal)) l--;
        var lines = new List<string>();
        for (; l >= 0; l--)
        {
            string t = GetLine(text, starts, l).Trim();
            if (!t.StartsWith("//", StringComparison.Ordinal)) break;
            t = t.Substring(2);
            if (t.StartsWith(" ", StringComparison.Ordinal)) t = t.Substring(1);
            lines.Add(t.TrimEnd());
        }
        lines.Reverse();
        int a = 0, b = lines.Count;
        while (a < b && lines[a].Trim().Length == 0) a++;
        while (b > a && lines[b - 1].Trim().Length == 0) b--;
        return string.Join("\n", lines.GetRange(a, b - a));
    }
}
