using System;
using System.Collections.Generic;
using System.Linq;

namespace OneCAssist.Completion;

internal static partial class QueryActions
{
    private static bool Path(List<Token> part) => part.Count % 2 == 1 &&
        part.Select((t, i) => i % 2 == 0 ? t.Name : t.Value == ".").All(x => x);

    public static List<QueryAction> Get(string text, int caret, MetadataIndex? md)
    {
        var actions = new List<QueryAction>();
        if (string.IsNullOrWhiteSpace(text)) return actions;
        string nl = Newline(text);
        string literal = text.Replace("\"", "\"\"").ReplaceLineEndings(nl + "|");
        actions.Add(new("Скопировать как код встроенного языка",
            $"Запрос = Новый Запрос;{nl}Запрос.Текст = \"{literal}\";", Copy: true));

        if (Tokens(text) is not { } tokens) return actions;
        var top = tokens.Where(x => x.Depth == 0 && !x.Comment).ToList();
        if (top.Count > 0 && top[^1].Key == ";" && caret >= top[^1].End) caret = top[^1].Start;
        int start = top.FindLastIndex(t => t.Start < caret && t.Key == ";") + 1;
        var q = top.Skip(start).TakeWhile(t => t.Key != ";").ToList();
        if (q.Count == 0 || q[0].Key != "ВЫБРАТЬ" || q.Any(t => t.Key == "ОБЪЕДИНИТЬ")) return actions;
        int from = q.FindIndex(t => t.Key == "ИЗ");
        if (from < 2 || from + 1 >= q.Count) return actions;
        int temp = q.FindIndex(t => t.Key == "ПОМЕСТИТЬ");
        int end = temp > 0 ? temp : from;
        int first = 1;
        while (first < end && q[first].Key is "РАЗЛИЧНЫЕ" or "РАЗРЕШЕННЫЕ" or "ПЕРВЫЕ")
            first += q[first].Key == "ПЕРВЫЕ" ? 2 : 1;
        if (first >= end) return actions;
        string Insert(int at, string s) => text.Insert(at, s);
        var aliases = new List<(int at, string name)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var group = new List<string>();
        bool groupable = true, unique = true;
        string? filter = null;
        for (int i = first; i < end; i++)
        {
            int a = i;
            while (i < end && q[i].Key != ",") i++;
            var part = q.GetRange(a, i - a);
            bool aliased = part.Count >= 3 && part[^2].Key == "КАК" && part[^1].Name;
            if (aliased)
            {
                unique &= names.Add(part[^1].Value);
                part.RemoveRange(part.Count - 2, 2);
            }
            if (Path(part))
            {
                var last = part[^1];
                var path = string.Concat(part.Select(t => t.Value));
                group.Add(path);
                if (!aliased)
                {
                    unique &= names.Add(last.Value);
                    aliases.Add((last.End, last.Value));
                }
                if (caret >= part[0].Start && caret <= last.End)
                {
                    filter = $"{path} = &{last.Value}";
                    actions.Add(new("Обернуть в ЕСТЬNULL", Insert(last.End, ", 0)").Insert(part[0].Start, "ЕСТЬNULL(")));
                }
            }
            else if (part.Count < 3 || part[0].Key is not ("СУММА" or "КОЛИЧЕСТВО" or "СРЕДНЕЕ" or "МИНИМУМ" or "МАКСИМУМ")
                || part[1].Key != "(" || part[^1].Key != ")") groupable = false;
        }
        if (unique && aliases.Count > 0)
        {
            var result = new System.Text.StringBuilder(text);
            for (int i = aliases.Count - 1; i >= 0; i--)
                result.Insert(aliases[i].at, " КАК " + aliases[i].name);
            actions.Add(new("Добавить псевдонимы полям", result.ToString()));
        }
        int boundary = q.FindIndex(from + 1, t => t.Key is "СГРУППИРОВАТЬ" or "ИМЕЮЩИЕ" or "УПОРЯДОЧИТЬ"
            or "ИТОГИ" or "ИНДЕКСИРОВАТЬ" or "АВТОУПОРЯДОЧИВАНИЕ" or "ДЛЯ");
        int at = q[(boundary < 0 ? q.Count : boundary) - 1].End;
        if (groupable && group.Count > 0 && !q.Any(t => t.Key == "СГРУППИРОВАТЬ"))
            actions.Add(new("Сформировать СГРУППИРОВАТЬ ПО", Insert(at,
                nl + "СГРУППИРОВАТЬ ПО" + nl + "\t" + string.Join("," + nl + "\t", group.Distinct(StringComparer.OrdinalIgnoreCase)))));
        if (filter != null && !q.Any(t => t.Key == "ГДЕ"))
            actions.Add(new("Добавить условие отбора", Insert(at, nl + "ГДЕ" + nl + "\t" + filter)));
        if (temp < 0 && !tokens.Any(t => t.Key == "ВТРЕЗУЛЬТАТ"))
            actions.Add(new("Поместить во временную таблицу ВТРезультат",
                Insert(q[from].Start, "ПОМЕСТИТЬ ВТРезультат" + nl)));

        // A bare star has no unique owner in a join. Only expand a single, known source.
        if (end - first is not (1 or 3) || q[end - 1].Key != "*") return actions;
        int pos = from + 1;
        if (!q[pos].Name) return actions;
        string source = q[pos].Value;
        while (pos + 2 < q.Count && q[pos + 1].Value == "." && q[pos + 2].Name)
        {
            pos += 2;
            source += "." + q[pos].Value;
        }
        if (pos + 2 < q.Count && q[pos + 1].Key == "(" && q[pos + 2].Key == ")") pos += 2;
        string alias = "";
        if (pos + 2 < q.Count && q[pos + 1].Key == "КАК" && q[pos + 2].Name)
        {
            pos += 2;
            alias = q[pos].Value;
        }
        if (pos + 1 < q.Count && q[pos + 1].Key is not ("ГДЕ" or "УПОРЯДОЧИТЬ" or "ИНДЕКСИРОВАТЬ" or "АВТОУПОРЯДОЧИВАНИЕ")) return actions;
        if (end - first == 3 && (q[first + 1].Key != "." || !q[first].Value.Equals(alias, StringComparison.OrdinalIgnoreCase))) return actions;
        var available = md?.QueryFields(source) ?? MetadataIndex.StandardQueryFields(source);
        string[] fields = available.Where(f => !f.desc.StartsWith("Табличная часть", StringComparison.Ordinal))
            .Select(f => f.name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (fields.Length == 0) return actions;
        string prefix = alias.Length == 0 ? "" : alias + ".";
        string Replace(string[] selected)
        {
            if (selected.Length == 0) return text;
            string projection = string.Join("," + nl + "\t", selected.Select(f => $"{prefix}{f} КАК {f}"));
            return text[..q[first].Start] + projection + text[q[end - 1].End..];
        }
        if (md != null) actions.Insert(0, new("Развернуть * в список полей", Replace(fields)));
        actions.Insert(0, new(md == null ? "Выбрать поля (без XML только стандартные)" : "Выбрать поля таблицы",
            text, Fields: fields, Select: Replace));
        return actions;
    }
}
