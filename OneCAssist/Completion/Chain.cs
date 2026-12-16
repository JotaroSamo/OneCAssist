using System.Collections.Generic;
using System.Linq;

namespace OneCAssist.Completion;

/// <summary>One step of an access chain: Имя, Имя(...), Имя[...].</summary>
internal readonly record struct Seg(string Name, bool Call, bool Index);

/// <summary>Parses chains like Элементы.Товары.ТекущиеДанные or Запрос.Выполнить().Выбрать().</summary>
internal static class Chain
{
    /// <summary>Segments of the expression that ends right before s[dot] ('.'), or null.</summary>
    public static List<Seg>? Backward(string s, int dot)
    {
        var segs = new List<Seg>();
        int i = dot - 1;
        while (true)
        {
            while (i >= 0 && s[i] is ' ' or '\t') i--;
            bool call = false, index = false;
            while (i >= 0 && s[i] is ')' or ']')
            {
                if (s[i] == ')') call = true; else index = true;
                i = SkipBack(s, i);
                if (i < 0) return null;
                i--;
                while (i >= 0 && s[i] is ' ' or '\t') i--;
            }
            int end = i + 1;
            while (i >= 0 && CodeContext.IsIdentChar(s[i])) i--;
            if (end == i + 1) return null;
            string name = s[(i + 1)..end];
            if (char.IsDigit(name[0])) return null;
            segs.Insert(0, new Seg(name, call, index));

            int j = i;
            while (j >= 0 && s[j] is ' ' or '\t') j--;
            if (j >= 0 && s[j] == '.') { i = j - 1; continue; }
            return segs;
        }
    }

    /// <summary>Parses a whole expression that is a pure chain; null if it contains operators etc.</summary>
    public static List<Seg>? Forward(string e)
    {
        e = e.Trim().TrimEnd(';').Trim();
        var segs = new List<Seg>();
        int i = 0, n = e.Length;
        while (true)
        {
            int s = i;
            while (i < n && CodeContext.IsIdentChar(e[i])) i++;
            if (i == s || char.IsDigit(e[s])) return null;
            string name = e[s..i];
            bool call = false, index = false;
            while (true)
            {
                while (i < n && e[i] is ' ' or '\t') i++;
                if (i < n && e[i] is '(' or '[')
                {
                    if (e[i] == '(') call = true; else index = true;
                    i = SkipForward(e, i);
                    if (i < 0) return null;
                    i++;
                    continue;
                }
                break;
            }
            segs.Add(new Seg(name, call, index));
            if (i >= n) return segs;
            if (e[i] != '.') return null;
            i++;
            while (i < n && e[i] is ' ' or '\t') i++;
        }
    }

    public static string Key(IEnumerable<Seg> segs) =>
        string.Join(".", segs.Select(s => s.Name.ToLowerInvariant() + (s.Call ? "()" : "") + (s.Index ? "[]" : "")));

    private static int SkipBack(string s, int i)
    {
        int depth = 0; bool str = false;
        for (; i >= 0; i--)
        {
            char c = s[i];
            if (c == '"') { str = !str; continue; }
            if (str) continue;
            if (c is ')' or ']') depth++;
            else if (c is '(' or '[') { if (--depth == 0) return i; }
        }
        return -1;
    }

    private static int SkipForward(string s, int i)
    {
        int depth = 0; bool str = false;
        for (; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') { str = !str; continue; }
            if (str) continue;
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') { if (--depth == 0) return i; }
        }
        return -1;
    }
}
