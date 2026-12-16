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

    private static void CheckPart(string text, int from, int to, Literal lit, MetadataIndex md, List<Problem> res)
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

        var aliases = QueryCompletion.Aliases(part);
        foreach (Match f in FieldRx.Matches(part))
        {
            string a = f.Groups["a"].Value, field = f.Groups["f"].Value;
            if (!aliases.TryGetValue(a, out var path)) continue;
            var segs = path.Split('.');
            if (segs.Length != 2 || StandardFields.Contains(field) || md.CommonAttributeNames.Contains(field)) continue;
            var fields = md.QueryFields(path);
            if (fields.Count == 0 || fields.Any(x => x.name.Equals(field, StringComparison.OrdinalIgnoreCase))) continue;
            if (!reported.Add(a + "." + field)) continue;
            var (line, col) = lit.Pos[from + f.Groups["f"].Index];
            res.Add(new Problem(line, col, Severity.Warning, $"У «{path}» нет поля «{field}»"));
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
