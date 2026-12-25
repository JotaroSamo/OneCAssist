using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

/// <summary>
/// Query text checked against the loaded metadata: a table that does not exist ("Справочник.Номенклатурa") is an
/// error; a field the table does not have ("Т.Артикл" where Т is Справочник.Номенклатура) is a warning. Only plain
/// sources (Класс.Объект) are checked for fields: virtual tables, nested queries and temporary tables are skipped.
/// </summary>
internal static class QueryChecks
{
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex StartRx = new(@"^\s*(?:ВЫБРАТЬ|SELECT|УНИЧТОЖИТЬ|DROP)(?![\p{L}\p{Nd}_])", RO);
    private static readonly Regex TableRx = new(
        @"(?<![\p{L}\p{Nd}_.&])(?<cls>[\p{L}_][\p{L}\p{Nd}_]*)\s*\.\s*(?<obj>[\p{L}_][\p{L}\p{Nd}_]*)", RO);
    private static readonly Regex FieldRx = new(
        @"(?<![\p{L}\p{Nd}_.&])(?<a>[\p{L}_][\p{L}\p{Nd}_]*)\.(?<f>[\p{L}_][\p{L}\p{Nd}_]*)", RO);
    private static readonly Regex AsRx = new(@"(?<![\p{L}\p{Nd}_])(?:КАК|AS)\s+(?<n>[\p{L}_][\p{L}\p{Nd}_]*)", RO);
    /// <summary>"Источник КАК Имя" or "(подзапрос) КАК Имя".</summary>
    private static readonly Regex NamedSourceRx = new(
        @"(?<src>\)|(?<=(?<![\p{L}\p{Nd}_])(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\s+|,\s*)[\p{L}_][\p{L}\p{Nd}_.]*)\s+(?:КАК|AS)\s+(?<a>[\p{L}_][\p{L}\p{Nd}_]*)", RO);
    private static readonly Regex SplitRx = new(@";|(?<![\p{L}\p{Nd}_])(?:ОБЪЕДИНИТЬ|UNION)(?![\p{L}\p{Nd}_])", RO);

    /// <summary>Standard fields: present in every table of their kind, not always listed by the metadata.</summary>
    private static readonly HashSet<string> StandardFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ссылка", "Представление", "ВерсияДанных", "ИмяПредопределенныхДанных", "Родитель", "Владелец", "ЭтоГруппа",
        "Предопределенный", "ПометкаУдаления", "Код", "Наименование", "Номер", "Дата", "Проведен", "Порядок", "Период",
        "Регистратор", "НомерСтроки", "Активность", "ВидДвижения", "МоментВремени", "ПредставлениеСсылки",
        "ТипЗначения", "Вид", "Забалансовый", "ЭтотУзел", "НомерОтправленного", "НомерПринятого",
        "Стартован", "Завершен", "ВедущаяЗадача", "Выполнена", "БизнесПроцесс", "ТочкаМаршрута",
    };
    /// <summary>A table name stands here (not a field "Документ.Дата" of the only source without an alias).</summary>
    private static readonly Regex SourcePosRx = new(
        @"(?:(?<![\p{L}\p{Nd}_])(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN|ССЫЛКА|REFS|КАК|AS)|(?<![\p{L}\p{Nd}_])(?:ЗНАЧЕНИЕ|VALUE|ТИП|TYPE)\s*\()\s*$", RO);

    /// <summary>A query literal: its text and, for every character, where it is in the module.</summary>
    internal sealed class Literal
    {
        public readonly StringBuilder Text = new();
        public readonly List<(int line, int col)> Pos = new();
        public void Add(char c, int line, int col) { Text.Append(c); Pos.Add((line, col)); }
    }

    public static void Check(ModuleModel m, MetadataIndex md, List<Problem> res)
    {
        foreach (var lit in Literals(m))
        {
            string text = lit.Text.ToString();
            if (!StartRx.IsMatch(text)) continue;
            int from = 0;
            foreach (Match sep in SplitRx.Matches(text + ";"))
            {
                CheckPart(text, from, sep.Index, lit, md, res);
                from = sep.Index + sep.Length;
            }
        }
    }

    internal static string Mask(string text)
    {
        var buffer = text.ToCharArray();
        bool quoted = false, comment = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n' or '\r') { comment = quoted = false; continue; }
            if (!quoted && text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/') comment = true;
            if (!comment && text[i] == '"') quoted = !quoted;
            if (quoted || comment || text[i] == '"') buffer[i] = ' ';
        }
        return new string(buffer);
    }

    public static List<Problem> Console(string full, MetadataIndex? md)
    {
        string text = Mask(full);
        var res = new List<Problem>();
        var lit = new Literal();
        var opens = new Stack<int>();
        int line = 0, col = 0;
        foreach (char c in text)
        {
            lit.Pos.Add((line, col));
            if (c == '(') opens.Push(lit.Pos.Count - 1);
            if (c == ')' && !opens.TryPop(out _))
                res.Add(new Problem(line, col, Severity.Warning, "Лишняя закрывающая скобка"));
            if (c == '\n') { line++; col = 0; } else col++;
        }
        foreach (int i in opens)
        {
            var pos = lit.Pos[i];
            res.Add(new Problem(pos.line, pos.col, Severity.Warning, "Не закрыта скобка"));
        }

        var temps = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        int start = 0;
        foreach (Match sep in SplitRx.Matches(text + ";"))
        {
            string part = text[start..sep.Index];
            if (Regex.Count(part, @"\b(?:ВЫБРАТЬ|SELECT)\b", RO) == 1)
            {
                if (md != null) CheckPart(text, start, sep.Index, lit, md, res, true);
                CheckSimpleSelect(part, start, lit, res, temps, md);
            }
            if (sep.Value == ";") QueryCompletion.TrackTempTable(part, temps, true);
            start = sep.Index + sep.Length;
        }
        return res.OrderBy(p => p.Line).ThenBy(p => p.Col).ToList();
    }

    // Restrict alias and grouping checks to simple projections with fully identified sources.
    private static void CheckSimpleSelect(string part, int start, Literal lit, List<Problem> res,
        Dictionary<string, HashSet<string>> temps, MetadataIndex? md)
    {
        var from = Regex.Match(part, @"\b(?:ИЗ|FROM)\b", RO);
        if (!from.Success) return;
        var aliases = QueryCompletion.Aliases(part, true);
        if (aliases.Count == 0) return;
        var source = Regex.Split(part[from.Index..], @"\b(?:ГДЕ|WHERE|СГРУППИРОВАТЬ|GROUP|УПОРЯДОЧИТЬ|ORDER|ИТОГИ|TOTALS)\b", RO)[0];
        if (source.Contains(',') || aliases.Count != Regex.Count(source, @"\b(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\b", RO)) return;
        var groups = Regex.Match(part, @"\b(?:СГРУППИРОВАТЬ\s+ПО|GROUP\s+BY)\s+(?<keys>.+?)(?=\b(?:ИМЕЮЩИЕ|HAVING|УПОРЯДОЧИТЬ|ORDER|ИТОГИ|TOTALS)\b|$)", RO | RegexOptions.Singleline);
        var keys = groups.Groups["keys"].Value.Split(',', StringSplitOptions.TrimEntries);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (md != null)
            foreach (string path in aliases.Values)
                known.UnionWith(md.QueryFields(path).Select(f => f.name));
        int depth = 0, cursor = 0;
        foreach (Match field in FieldRx.Matches(part[..from.Index]))
        {
            for (; cursor < field.Index; cursor++)
                depth += part[cursor] == '(' ? 1 : part[cursor] == ')' ? -1 : 0;
            string name = field.Groups["a"].Value;
            var (line, col) = lit.Pos[start + field.Index];
            if (!aliases.TryGetValue(name, out string? path))
            {
                if (!known.Contains(name) && !StandardFields.Contains(name) &&
                    aliases.Values.All(s => s.Contains('.')) &&
                    (md != null ? known.Count > 0 : name.Length == 1) &&
                    !MetadataIndex.QueryClasses.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                    !SourcePosRx.IsMatch(part[..field.Index]))
                    res.Add(new Problem(line, col, Severity.Warning, $"Псевдоним «{name}» не объявлен"));
                continue;
            }
            if (temps.TryGetValue(path, out var fields) && !fields.Contains(field.Groups["f"].Value))
                res.Add(new Problem(line, col, Severity.Warning, $"У временной таблицы «{path}» нет поля «{field.Groups["f"].Value}»"));
            if (depth != 0 || !groups.Success || keys.Any(k => k.Contains('(') || k.Length == 0) ||
                !Regex.IsMatch(part[..field.Index], @"(?:\bВЫБРАТЬ|\bSELECT|,)\s*$", RO) ||
                !Regex.IsMatch(part[(field.Index + field.Length)..], @"^\s*(?:,|\b(?:ИЗ|FROM|КАК|AS)\b)", RO)) continue;
            if (keys.All(k => !k.Equals(field.Value, StringComparison.OrdinalIgnoreCase) &&
                    !k.Equals(field.Groups["f"].Value, StringComparison.OrdinalIgnoreCase) &&
                    !k.Equals(name + ".Ссылка", StringComparison.OrdinalIgnoreCase)))
                res.Add(new Problem(line, col, Severity.Hint, $"Проверьте группировку поля «{field.Value}»"));
        }
    }

    private static readonly Regex ClauseRx = new(@"[()]|(?<![\p{L}\p{Nd}_.&])(?:(?<from>ИЗ|FROM)|ВЫБРАТЬ|SELECT|ГДЕ|WHERE|СГРУППИРОВАТЬ|GROUP|ИМЕЮЩИЕ|HAVING|УПОРЯДОЧИТЬ|ORDER|ИТОГИ|TOTALS)(?![\p{L}\p{Nd}_])", RO);

    /// <summary>The position (for a closing bracket: the bracket pair) stands in the ИЗ part of its own query level.</summary>
    private static bool InSources(string part, int at)
    {
        var levels = new Stack<bool>();
        bool from = false;
        foreach (Match m in ClauseRx.Matches(part))
        {
            if (m.Index > at) break;
            if (m.Value == "(") { levels.Push(from); from = false; }
            else if (m.Value == ")") from = levels.TryPop(out bool outer) && outer;
            else from = m.Groups["from"].Success;
        }
        return from;
    }

    private static void CheckPart(string text, int from, int to, Literal lit, MetadataIndex md, List<Problem> res, bool console = false)
    {
        if (to <= from) return;
        string part = text[from..to];
        var names = new HashSet<string>(AsRx.Matches(part).Select(x => x.Groups["n"].Value), StringComparer.OrdinalIgnoreCase);
        var classes = MetadataIndex.QueryClasses;
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match t in TableRx.Matches(part))
        {
            string cls = t.Groups["cls"].Value, obj = t.Groups["obj"].Value;
            string? canon = classes.FirstOrDefault(c => c.Equals(cls, StringComparison.OrdinalIgnoreCase));
            if (canon == null || names.Contains(cls)) continue; // "Документ.Номер" where Документ is an alias
            if (!SourcePosRx.IsMatch(part[..t.Index])) continue;    // only where a table must stand
            if (md.QueryTables(canon).Any(o => o.name.Equals(obj, StringComparison.OrdinalIgnoreCase))) continue;
            if (!reported.Add(canon + "." + obj)) continue;
            var (line, col) = lit.Pos[from + t.Index];
            res.Add(new Problem(line, col, Severity.Warning, $"«{canon}.{obj}» нет в выгрузке конфигурации"));
        }

        if (part.Count(c => c == '(') != part.Count(c => c == ')')) return; // cut inside a nested ОБЪЕДИНИТЬ: names of different levels are mixed
        var aliases = QueryCompletion.Aliases(part, console);
        // nested queries may reuse a name for another source: which one is meant is not known here
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match s in NamedSourceRx.Matches(part))
        {
            if (!InSources(part, s.Index)) continue; // "СУММА(Т.Цена) КАК Цена" names a field
            string name = s.Groups["a"].Value, source = s.Groups["src"].Value;
            if (source == ")" || sources.TryGetValue(name, out var other) && !other.Equals(source, StringComparison.OrdinalIgnoreCase)) ambiguous.Add(name);
            sources[name] = source;
        }
        foreach (Match f in FieldRx.Matches(part))
        {
            string a = f.Groups["a"].Value, field = f.Groups["f"].Value;
            if (!aliases.TryGetValue(a, out var path) || ambiguous.Contains(a)) continue;
            var segs = path.Split('.');
            if (segs.Length != 2 || StandardFields.Contains(field) || md.CommonAttributeNames.Contains(field)) continue;
            var fields = md.QueryFields(path);
            if (fields.Count == 0 || fields.Any(x => x.name.Equals(field, StringComparison.OrdinalIgnoreCase))) continue;
            if (!reported.Add(a + "." + field)) continue;
            var (line, col) = lit.Pos[from + f.Groups["f"].Index];
            QuickFix? fix = null;
            if (console && field.Length is >= 3 and <= 128)
            {
                var matches = fields.Where(x => Math.Abs(x.name.Length - field.Length) <= 1 &&
                    Diagnostics.Distance(field.ToLowerInvariant(), x.name.ToLowerInvariant(), 1) == 1).Take(2).ToList();
                if (matches.Count == 1)
                    fix = new QuickFix($"Исправить на «{matches[0].name}»", line, col, col + field.Length, matches[0].name);
            }
            res.Add(new Problem(line, col, Severity.Warning, $"У «{path}» нет поля «{field}»", fix));
        }
    }

    /// <summary>String literals of the module (multi-line ones joined with \n), with positions of their characters.</summary>
    internal static List<Literal> Literals(ModuleModel m)
    {
        var res = new List<Literal>();
        Literal? cur = null;
        for (int li = 0; li < m.LineCount; li++)
        {
            string raw = m.Lines[li];
            int i = 0;
            if (cur != null)
            {
                string t = raw.TrimStart(' ', '\t');
                if (t.StartsWith("//")) continue; // comment line inside a multi-line string
                if (t.Length == 0 && ModuleModel.StringGoesOn(m.Lines, li)) continue;
                if (!t.StartsWith('|')) { res.Add(cur); cur = null; } // unterminated string: stop here
                else { i = raw.Length - t.Length + 1; cur.Add('\n', li, i); }
            }
            for (; i < raw.Length; i++)
            {
                char c = raw[i];
                if (cur == null)
                {
                    if (c == '/' && i + 1 < raw.Length && raw[i + 1] == '/') break;
                    if (c == '"') cur = new Literal();
                    continue;
                }
                if (c == '"')
                {
                    if (i + 1 < raw.Length && raw[i + 1] == '"') { cur.Add('"', li, i); i++; continue; }
                    res.Add(cur);
                    cur = null;
                    continue;
                }
                cur.Add(c, li, i);
            }
        }
        if (cur != null) res.Add(cur);
        return res;
    }
}
