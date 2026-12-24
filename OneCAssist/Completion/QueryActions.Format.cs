using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OneCAssist.Completion;

internal sealed record QueryAction(string Title, string Text, bool Copy = false,
    string[]? Fields = null, Func<string[], string>? Select = null);

internal static partial class QueryActions
{
    private readonly record struct Token(string Value, int Start, int Depth)
    {
        public int End => Start + Value.Length;
        public string Key { get; } = Value.ToUpperInvariant();
        public bool Comment => Value.StartsWith("//", StringComparison.Ordinal);
        public bool Name => char.IsLetter(Value[0]) || Value[0] == '_';
    }

    // Treat literals and comments as opaque spans. Never try to repair an unfinished query.
    private static List<Token>? Tokens(string text)
    {
        var result = new List<Token>();
        int depth = 0;
        for (int i = 0; i < text.Length;)
        {
            int start = i;
            char c = text[i++];
            if (char.IsWhiteSpace(c)) continue;
            if (c == '/' && i < text.Length && text[i] == '/')
            {
                while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
            }
            else if (c is '"' or '\'')
            {
                while (true)
                {
                    int close = text.IndexOf(c, i);
                    if (close < 0) return null;
                    i = close + 1;
                    if (i == text.Length || text[i] != c) break;
                    i++;
                }
            }
            else if (c is '<' or '>' && i < text.Length && (text[i] == '=' || c == '<' && text[i] == '>')) i++;
            else if (char.IsLetterOrDigit(c) || c is '_' or '&')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            }
            if (c == ')' && --depth < 0) return null;
            result.Add(new(text[start..i], start, depth));
            if (c == '(') depth++;
        }
        return depth == 0 ? result : null;
    }

    private static string Newline(string text) => text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";

    private static readonly HashSet<string> Keywords = new(
        ("ВЫБРАТЬ РАЗЛИЧНЫЕ РАЗРЕШЕННЫЕ ПЕРВЫЕ ПОМЕСТИТЬ ИЗ КАК ГДЕ НЕ И ИЛИ В ИЕРАРХИИ МЕЖДУ " +
         "ПОДОБНО ЕСТЬ NULL ЛЕВОЕ ПРАВОЕ ВНУТРЕННЕЕ ПОЛНОЕ ВНЕШНЕЕ СОЕДИНЕНИЕ ПО " +
         "СГРУППИРОВАТЬ ИМЕЮЩИЕ УПОРЯДОЧИТЬ ВОЗР УБЫВ АВТОУПОРЯДОЧИВАНИЕ ОБЪЕДИНИТЬ ВСЕ " +
         "ИНДЕКСИРОВАТЬ УНИЧТОЖИТЬ ИТОГИ ОБЩИЕ ВЫБОР КОГДА ТОГДА ИНАЧЕ КОНЕЦ ИСТИНА ЛОЖЬ " +
         "НЕОПРЕДЕЛЕНО СУММА КОЛИЧЕСТВО МИНИМУМ МАКСИМУМ СРЕДНЕЕ ЕСТЬNULL ПРЕДСТАВЛЕНИЕ " +
         "ЗНАЧЕНИЕ ТИП ТИПЗНАЧЕНИЯ ВЫРАЗИТЬ ПОДСТРОКА НАЧАЛОПЕРИОДА КОНЕЦПЕРИОДА").Split(' '));

    // Restore spelling only when there is a single unambiguous source in this scope.
    private static void RestoreNames(List<Token> tokens, MetadataIndex md)
    {
        if (tokens.Count(t => t.Key == "ВЫБРАТЬ") != 1 || tokens.Any(t => t.Key == "СОЕДИНЕНИЕ")) return;
        int i = tokens.FindIndex(t => t.Key == "ИЗ") + 1;
        if (i == 0 || i + 2 >= tokens.Count || tokens[i + 1].Key != ".") return;
        string? cls = MetadataIndex.QueryClasses.FirstOrDefault(c => c.Equals(tokens[i].Value, StringComparison.OrdinalIgnoreCase));
        if (cls == null) return;
        string table = tokens[i + 2].Value;
        string? name = md.QueryTables(cls).FirstOrDefault(t => t.name.Equals(table, StringComparison.OrdinalIgnoreCase)).name;
        if (name == null || i + 3 < tokens.Count && tokens[i + 3].Key is "." or ",") return;
        tokens[i] = tokens[i] with { Value = cls };
        tokens[i + 2] = tokens[i + 2] with { Value = name };
        if (i + 4 >= tokens.Count || tokens[i + 3].Key != "КАК" || !tokens[i + 4].Name) return;
        var alias = tokens[i + 4];
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in md.QueryFields(cls + "." + name)) fields.TryAdd(f.name, f.name);
        for (int j = 0; j + 2 < tokens.Count; j++)
        {
            if (j == i || tokens[j].Key != alias.Key || tokens[j + 1].Key != "." ||
                j > 0 && tokens[j - 1].Key == ".") continue;
            if (!fields.TryGetValue(tokens[j + 2].Value, out var field)) continue;
            tokens[j] = tokens[j] with { Value = alias.Value };
            tokens[j + 2] = tokens[j + 2] with { Value = field };
        }
    }

    private static bool Comparison(string key) => key is "=" or "<" or ">" or "<=" or ">=" or "<>";

    public static string Format(string text, MetadataIndex? md = null)
    {
        if (Tokens(text) is not { Count: > 0 } tokens) return text;
        if (md != null) RestoreNames(tokens, md);
        var output = new StringBuilder();
        var levels = new Stack<int>();
        levels.Push(0);
        string nl = Newline(text);
        string prev = "";
        bool breakLine = false;
        int end = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            string key = prev == "." ? "" : t.Key;
            string next = i + 1 < tokens.Count ? tokens[i + 1].Key : "";
            bool closing = levels.Count > 1 && t.Depth < levels.Peek();
            if (closing) levels.Pop();
            if (key == "ВЫБРАТЬ" && t.Depth > levels.Peek()) levels.Push(t.Depth);
            bool top = levels.Peek() == t.Depth;
            bool clause = top && key is "ВЫБРАТЬ" or "ИЗ" or "ГДЕ" or "ПОМЕСТИТЬ" or "СГРУППИРОВАТЬ"
                or "УПОРЯДОЧИТЬ" or "ИМЕЮЩИЕ" or "ОБЪЕДИНИТЬ" or "ИНДЕКСИРОВАТЬ" or "ИТОГИ" or "УНИЧТОЖИТЬ";
            bool join = top && key is "ЛЕВОЕ" or "ПРАВОЕ" or "ПОЛНОЕ" or "ВНУТРЕННЕЕ";
            bool on = top && key == "ПО" && prev is not ("СГРУППИРОВАТЬ" or "УПОРЯДОЧИТЬ" or "ИНДЕКСИРОВАТЬ");
            var gap = text.AsSpan(end, t.Start - end);
            if (output.Length > 0)
            {
                if (breakLine || clause || join || on || closing || (t.Comment && gap.ContainsAny('\r', '\n')))
                {
                    int tabs = (levels.Count - 1) * 2 + (clause ? 0 : on ? 2 : 1);
                    output.Append(nl).Append('\t', Math.Min(64, tabs));
                }
                else if (key is not ("," or ";" or ")") && t.Value != "." && prev is not ("(" or ".")
                    && (!gap.IsEmpty || prev == "," || Comparison(key) || Comparison(prev))) output.Append(' ');
            }
            output.Append(Keywords.Contains(key) ? key : t.Value);
            breakLine = t.Comment || top && (key is "," or ";" or "ИЗ" or "ГДЕ" or "ИМЕЮЩИЕ" ||
                key == "ПО" && !on ||
                (key is "ВЫБРАТЬ" or "РАЗЛИЧНЫЕ" or "РАЗРЕШЕННЫЕ" || prev == "ПЕРВЫЕ")
                    && next is not ("ПЕРВЫЕ" or "РАЗЛИЧНЫЕ" or "РАЗРЕШЕННЫЕ"));
            end = t.End;
            prev = key;
        }
        if (text.EndsWith('\n') || text.EndsWith('\r')) output.Append(nl);
        return output.ToString();
    }
}
