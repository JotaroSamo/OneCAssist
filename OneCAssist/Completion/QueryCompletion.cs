using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OneCAssist.Metadata;

namespace OneCAssist.Completion;

/// <summary>
/// Completion inside query text (string literals with ВЫБРАТЬ ... ИЗ ...): keywords and functions of the query
/// language, table classes, metadata tables and fields (Справочник.Номенклатура.), fields through aliases
/// (Т.Номенклатура.Артикул), virtual tables of registers, &amp;parameters. Works without metadata too:
/// then fields come from what the query text already uses after the same alias.
/// </summary>
internal static class QueryCompletion
{
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex JoinTable = new($@"\b(?<keyword>ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\s+(?<class>{Id})\s*\.\s*(?<table>{Id})\s+(?:КАК|AS)\s+(?<alias>{Id})\b", RO | RegexOptions.NonBacktracking);
    private static readonly Regex JoinTail = new($@"^\s+(?:ПО|ON)\s+(?<alias>{Id})?\s*$", RO | RegexOptions.NonBacktracking);
    private static readonly Regex OnRx = new(@"\b(?:ПО|ON)\s+$", RO);
    private static readonly Regex SourceHead = new($@"\b(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\s+{Id}\s*\.\s*$", RO);
    private static readonly Regex PlainSource = new($@"\b(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\s+(?<src>{Id}\.(?<name>{Id}))\b(?!\s*(?:[.(]|(?:КАК|AS)\b))", RO);
    internal static bool AfterOn(string text) => OnRx.IsMatch(text);
    private static readonly Regex JoinScope = new(@"\b(?:ВЫБРАТЬ|SELECT)\b", RO);
    private static readonly Regex JoinOperators = new(@"\b(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\b", RO);
    private const string Id = @"[\p{L}_][\p{L}\p{Nd}_]*";
    private static readonly Regex QueryWordRx = new(@"\b(ВЫБРАТЬ|SELECT|ПОМЕСТИТЬ|УНИЧТОЖИТЬ)\b", RO);
    // Класс.Объект[.Вирт](параметры) КАК Псевдоним; the class of the first segment is checked in Aliases.
    private static readonly Regex SourceRx = new($@"(?<![\p{{L}}\p{{Nd}}_.])(?<src>{Id}(?:\s*\.\s*{Id}){{1,2}})\s*(?:\([^()]*(?:\([^()]*\)[^()]*)*\))?\s+(?:КАК|AS)\s+(?<a>{Id})(?!\s*\.)", RO);
    private static readonly Regex TempSourceRx = new($@"\b(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\s+(?<src>{Id})\s+(?:КАК|AS)\s+(?<a>{Id})(?!\s*\.)", RO);
    private static readonly Regex CommaSourceRx = new($@",\s*(?<src>{Id})\s+(?:КАК|AS)\s+(?<a>{Id})(?!\s*\.)", RO);
    private static readonly Regex TailWordsRx = new(@"(?:(?<w>\p{L}+)\s+)+$", RO);
    private static readonly Regex AliasUseRx = new($@"\b(?<a>{Id})\s*\.\s*(?<f>{Id})", RO);
    private static readonly Regex ParamRx = new($@"&(?<p>{Id})", RO);
    private static readonly Regex SetParamRx = new($@"УстановитьПараметр\s*\(\s*""(?<p>[^""]+)""", RO);
    private static readonly Regex TempTableRx = new($@"\b(?:ПОМЕСТИТЬ|INTO)\s+(?<t>{Id})", RO);
    private static readonly Regex DropRx = new($@"^\s*(?:УНИЧТОЖИТЬ|DROP)\s+(?<t>{Id})\b", RO);
    private static readonly Regex SelectRx = new(@"^\s*(?:ВЫБРАТЬ|SELECT)\b(?:\s+(?:РАЗРЕШЕННЫЕ|РАЗЛИЧНЫЕ|ALLOWED|DISTINCT|(?:ПЕРВЫЕ|TOP)\s+\d+)\b)*", RO);
    private static readonly Regex ProjectionRx = new($@"(?:\s+(?:КАК|AS)\s+|^\s*(?:{Id}\s*\.\s*)*)(?<name>{Id})\s*$", RO | RegexOptions.NonBacktracking);

    private static readonly (string text, string desc)[] Keywords =
    {
        ("ВЫБРАТЬ", "Начало запроса: ВЫБРАТЬ [РАЗРЕШЕННЫЕ] [РАЗЛИЧНЫЕ] [ПЕРВЫЕ N] Поля ИЗ Источник"),
        ("РАЗРЕШЕННЫЕ", "Выбирать только записи, доступные пользователю по RLS."),
        ("РАЗЛИЧНЫЕ", "Убрать повторяющиеся строки."),
        ("ПЕРВЫЕ", "ПЕРВЫЕ N — ограничить число строк результата."),
        ("ИЗ", "Источники данных запроса."),
        ("ГДЕ", "Условие отбора строк."),
        ("КАК", "Псевдоним поля или таблицы."),
        ("И", "Логическое И."), ("ИЛИ", "Логическое ИЛИ."), ("НЕ", "Логическое отрицание."),
        ("В", "Проверка вхождения: Поле В (&Список) или В (вложенный запрос)."),
        ("В ИЕРАРХИИ", "Вхождение с учётом иерархии справочника."),
        ("МЕЖДУ", "Поле МЕЖДУ &Начало И &Конец."),
        ("ПОДОБНО", "Сравнение строки с шаблоном: % — любые символы, _ — один символ."),
        ("ЕСТЬ NULL", "Проверка на NULL (например, после левого соединения)."),
        ("ЛЕВОЕ СОЕДИНЕНИЕ", "Все строки левой таблицы + совпавшие из правой (иначе NULL)."),
        ("ВНУТРЕННЕЕ СОЕДИНЕНИЕ", "Только совпавшие строки обеих таблиц."),
        ("ПРАВОЕ СОЕДИНЕНИЕ", "Все строки правой таблицы + совпавшие из левой."),
        ("ПОЛНОЕ СОЕДИНЕНИЕ", "Все строки обеих таблиц."),
        ("ПО", "Условие соединения: … СОЕДИНЕНИЕ Т2 ПО Т1.Поле = Т2.Поле"),
        ("СГРУППИРОВАТЬ ПО", "Группировка строк; остальные поля — в агрегатных функциях."),
        ("ИМЕЮЩИЕ", "Условие на результат группировки."),
        ("УПОРЯДОЧИТЬ ПО", "Сортировка результата: Поле [ВОЗР|УБЫВ]."),
        ("УБЫВ", "Сортировка по убыванию."), ("ВОЗР", "Сортировка по возрастанию."),
        ("АВТОУПОРЯДОЧИВАНИЕ", "Автоматическое упорядочивание по полям-ссылкам."),
        ("ОБЪЕДИНИТЬ", "Объединение результатов запросов без дублей."),
        ("ОБЪЕДИНИТЬ ВСЕ", "Объединение результатов запросов со всеми строками."),
        ("ПОМЕСТИТЬ", "Сохранить результат во временную таблицу (нужен МенеджерВременныхТаблиц)."),
        ("ИНДЕКСИРОВАТЬ ПО", "Индекс временной таблицы."),
        ("УНИЧТОЖИТЬ", "Удалить временную таблицу."),
        ("ИТОГИ", "Итоги по группировкам: ИТОГИ СУММА(Поле) ПО ОБЩИЕ, Поле."),
        ("ДЛЯ ИЗМЕНЕНИЯ", "Блокировка читаемых данных до конца транзакции."),
        ("ВЫБОР", "ВЫБОР КОГДА Условие ТОГДА Значение [ИНАЧЕ Значение] КОНЕЦ"),
        ("КОГДА", "Ветка конструкции ВЫБОР."), ("ТОГДА", "Значение ветки ВЫБОР."), ("ИНАЧЕ", "Значение по умолчанию в ВЫБОР."), ("КОНЕЦ", "Конец конструкции ВЫБОР."),
        ("ИСТИНА", "Логическое значение."), ("ЛОЖЬ", "Логическое значение."), ("NULL", "Отсутствие значения."), ("НЕОПРЕДЕЛЕНО", "Значение Неопределено."),
        ("ССЫЛКА", "Проверка типа ссылки: Поле ССЫЛКА Справочник.Номенклатура."),
    };

    private static readonly (string name, string pars, string desc)[] Functions =
    {
        ("СУММА", "Выражение", "Сумма значений (агрегатная)."),
        ("КОЛИЧЕСТВО", "[РАЗЛИЧНЫЕ] Выражение", "Количество значений (агрегатная); КОЛИЧЕСТВО(*) — строк."),
        ("МАКСИМУМ", "Выражение", "Максимальное значение (агрегатная)."),
        ("МИНИМУМ", "Выражение", "Минимальное значение (агрегатная)."),
        ("СРЕДНЕЕ", "Выражение", "Среднее значение (агрегатная)."),
        ("ЕСТЬNULL", "Выражение, Замена", "Замена NULL на значение."),
        ("ПРЕДСТАВЛЕНИЕ", "Выражение", "Строковое представление значения."),
        ("ПРЕДСТАВЛЕНИЕССЫЛКИ", "Выражение", "Представление ссылки без лишнего соединения."),
        ("ЗНАЧЕНИЕ", "ПредопределенноеЗначение", "Предопределённое значение: ЗНАЧЕНИЕ(Перечисление.Виды.Товар)."),
        ("ТИП", "ИмяТипа", "Тип для сравнения: ТИПЗНАЧЕНИЯ(Поле) = ТИП(Справочник.Номенклатура)."),
        ("ТИПЗНАЧЕНИЯ", "Выражение", "Тип значения выражения."),
        ("ВЫРАЗИТЬ", "Выражение КАК Тип", "Приведение типа: ВЫРАЗИТЬ(Поле КАК СТРОКА(100))."),
        ("ПОДСТРОКА", "Строка, Начало, Длина", "Часть строки."),
        ("НАЧАЛОПЕРИОДА", "Дата, Период", "Начало периода: ДЕНЬ, НЕДЕЛЯ, МЕСЯЦ, КВАРТАЛ, ГОД…"),
        ("КОНЕЦПЕРИОДА", "Дата, Период", "Конец периода."),
        ("ДОБАВИТЬКДАТЕ", "Дата, Период, Количество", "Прибавить к дате N периодов."),
        ("РАЗНОСТЬДАТ", "Дата1, Дата2, Период", "Разность дат в периодах."),
        ("ДАТАВРЕМЯ", "Год, Месяц, День, [Час], [Минута], [Секунда]", "Литерал даты."),
        ("ГОД", "Дата", "Год даты."), ("КВАРТАЛ", "Дата", "Номер квартала."), ("МЕСЯЦ", "Дата", "Номер месяца."),
        ("ДЕНЬ", "Дата", "День месяца."), ("ДЕНЬНЕДЕЛИ", "Дата", "День недели (1 — понедельник)."), ("ДЕНЬГОДА", "Дата", "День года."),
        ("НЕДЕЛЯ", "Дата", "Номер недели года."), ("ЧАС", "Дата", "Час."), ("МИНУТА", "Дата", "Минута."), ("СЕКУНДА", "Дата", "Секунда."),
    };

    private static readonly string[] DefaultClasses =
    {
        "Справочник", "Документ", "Перечисление", "РегистрСведений", "РегистрНакопления", "РегистрБухгалтерии",
        "ПланВидовХарактеристик", "ПланСчетов", "ПланОбмена", "БизнесПроцесс", "Задача", "ЖурналДокументов", "Константа",
    };

    private static List<Candidate>? _base;
    private static ModuleModel? _paramModel;          // parameters set in the module, cached per model (worker thread only)
    private static List<string> _paramNames = new();

    /// <summary>Query text around the caret: <see cref="Before"/> ends at the caret, <see cref="Full"/> also has the rest of the query.</summary>
    internal sealed record QueryText(string Before, string Full);

    /// <summary>
    /// If the caret is inside a query string, returns the query text from the opening quote to the caret
    /// (continuation bars removed); otherwise null.
    /// </summary>
    public static string? Extract(string beforeNorm) => Extract(beforeNorm, null, false)?.Before;

    /// <summary>
    /// Query text around the caret. The editor gives only a short tail before the caret, so the module model
    /// (if it has the same text) supplies the beginning of a long query and the part after the caret
    /// (aliases are often declared below the field list).
    /// </summary>
    public static QueryText? Extract(string beforeNorm, ModuleModel? model, bool atDocumentStart)
    {
        var lines = beforeNorm.Split('\n');
        var parts = new List<string>();
        bool found = false, sawBar = false, truncated = false;
        for (int i = lines.Length - 1; i >= 0 && lines.Length - i <= 80; i--)
        {
            string line = lines[i], t = line.TrimStart(' ', '\t');
            if (t.StartsWith('|')) { parts.Insert(0, t[1..]); sawBar = true; continue; }
            int open = OpenQuote(line);
            if (open >= 0) { parts.Insert(0, line[(open + 1)..]); found = true; break; }
            // the first line of a cut tail is a continuation line whose bar was cut off
            if (i == 0 && i < lines.Length - 1 && !atDocumentStart) { parts.Insert(0, line); truncated = true; break; }
            return null;
        }
        if (!found && !sawBar) return null;

        var after = new List<string>();
        if (model != null)
        {
            try { FromModel(model, beforeNorm, atDocumentStart, lines, parts, after, ref truncated, ref found); }
            catch (Exception ex) { Log.Debug("query text from model: " + ex.Message); }
        }

        string text = string.Join("\n", parts).Replace("\"\"", "\"");
        string? before = StripComments(text, caretLine: true);
        if (before == null) return null; // the caret is in a query comment
        string full = before + (after.Count > 0 ? StripComments(string.Join("\n", after).Replace("\"\"", "\""), false) : "");

        // short tails can begin in the middle of a long query: accept typical query words as well
        if (QueryWordRx.IsMatch(before) || Regex.IsMatch(before, @"\b(ИЗ|ГДЕ|FROM|WHERE)\b", RO)
            || sawBar && Regex.IsMatch(full, @"\b(ВЫБРАТЬ|SELECT|ИЗ|FROM)\b", RO)
            || truncated && Regex.IsMatch(full, @"\b(КАК|AS)\b", RO)) // a cut tail of a field list
            return new QueryText(before, full);
        return found && before.Trim().Length == 0 ? new QueryText(before, full) : null; // `= "` + start typing: let keywords show
    }

    private static void FromModel(ModuleModel model, string beforeNorm, bool atDocumentStart, string[] lines,
        List<string> parts, List<string> after, ref bool truncated, ref bool found)
    {
        if (model.LocateCaretLine(beforeNorm, atDocumentStart) is not int cl) return;
        var ml = model.Lines;
        if (cl < 0 || cl >= ml.Length) return;

        // beginning of the query above the tail
        if (truncated)
        {
            int top = cl - (lines.Length - 1);
            if (top >= 0 && ml[top].EndsWith(lines[0], StringComparison.Ordinal))
            {
                var up = new List<string>();
                bool ok = false;
                for (int j = top; j >= 0 && top - j < 500; j--)
                {
                    string line = ml[j], t = line.TrimStart(' ', '\t');
                    if (t.StartsWith('|')) { up.Insert(0, t[1..]); continue; }
                    int open = OpenQuote(line);
                    if (open >= 0) { up.Insert(0, line[(open + 1)..]); ok = true; }
                    break;
                }
                if (ok)
                {
                    parts[0] = up[^1];
                    up.RemoveAt(up.Count - 1);
                    parts.InsertRange(0, up);
                    truncated = false; found = true;
                }
            }
        }

        // the rest of the query after the caret: rest of the caret line, then continuation lines up to the closing quote
        string cur = lines[^1], mcur = ml[cl];
        bool closed = false;
        after.Add("");
        if (mcur.Length > cur.Length && mcur.StartsWith(cur, StringComparison.Ordinal))
        {
            closed = TakeUntilClose(mcur[cur.Length..], out var rest);
            after[0] = rest;
        }
        for (int j = cl + 1; !closed && j < ml.Length && j - cl < 500; j++)
        {
            string t = ml[j].TrimStart(' ', '\t');
            if (!t.StartsWith('|')) break;
            closed = TakeUntilClose(t[1..], out var piece);
            after.Add(piece);
        }
        if (after.Count == 1 && after[0].Length == 0) after.Clear();
    }

    /// <summary>Text up to the closing quote of the string ("" is an escaped quote); true if the quote was found.</summary>
    private static bool TakeUntilClose(string s, out string piece)
    {
        for (int k = 0; k < s.Length; k++)
        {
            if (s[k] != '"') continue;
            if (k + 1 < s.Length && s[k + 1] == '"') { k++; continue; }
            piece = s[..k];
            return true;
        }
        piece = s;
        return false;
    }

    /// <summary>Position of the quote that opens a string still open at the end of the line (code line), or -1.</summary>
    private static int OpenQuote(string line)
    {
        int open = -1; bool inStr = false;
        for (int k = 0; k < line.Length; k++)
        {
            char c = line[k];
            if (c == '"') { inStr = !inStr; if (inStr) open = k; }
            else if (!inStr && c == '/' && k + 1 < line.Length && line[k + 1] == '/') break;
        }
        return inStr ? open : -1;
    }

    /// <summary>
    /// Removes query comments (// outside query string literals). With <paramref name="caretLine"/> a comment on
    /// the last line means the caret is inside it: returns null.
    /// </summary>
    private static string? StripComments(string text, bool caretLine)
    {
        if (text.IndexOf("//", StringComparison.Ordinal) < 0) return text;
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string l = lines[i];
            bool inStr = false;
            for (int k = 0; k + 1 < l.Length; k++)
            {
                if (l[k] == '"') inStr = !inStr;
                else if (!inStr && l[k] == '/' && l[k + 1] == '/')
                {
                    if (caretLine && i == lines.Length - 1) return null;
                    lines[i] = l[..k];
                    break;
                }
            }
        }
        return string.Join("\n", lines);
    }

    public static List<Candidate> Pool(string queryText, ModuleModel? model, MetadataIndex? md) => Pool(queryText, queryText, model, md);

    private const string EnumStart = @"\b(?:ЗНАЧЕНИЕ|VALUE)\s*\(\s*Перечисление\s*\.\s*";
    private static readonly Regex EnumHead = new(EnumStart + $@"(?:(?<name>{Id})\s*\.\s*)?\z", RO | RegexOptions.NonBacktracking);
    private static readonly Regex EnumUse = new(EnumStart + $@"(?<name>{Id})\s*\.\s*(?<value>{Id})\s*\)", RO | RegexOptions.NonBacktracking);

    internal static string? EnumContext(string before, CodeContext ctx) =>
        ctx.AfterDot && !ctx.InStringOrComment && EnumHead.Match(before[..^ctx.Prefix.Length]) is { Success: true } head
            ? head.Groups["name"].Value : null;

    // Inside VALUE only enum constants are legal, not query fields such as Ссылка or Порядок.
    private static List<Candidate> EnumCandidates(string text, int caret, string name, MetadataIndex? md, LiveCatalog? catalog)
    {
        var result = new List<Candidate>();
        bool names = name.Length == 0;
        if (md != null)
        {
            if (names)
                foreach (var (n, synonym) in md.QueryTables("Перечисление"))
                    result.Add(new(n, CandidateKind.QueryTable) { Detail = "перечисление", Doc = () => new DocInfo { Title = n, Body = synonym } });
            else if (md.Config.Find(MdKind.Enum, name) is { } obj)
                foreach (string value in obj.EnumValues)
                    result.Add(new(value, CandidateKind.Field) { Detail = "значение " + obj.Name });
            return result;
        }
        if (names && catalog != null) result.AddRange(catalog.Members("Перечисления"));
        if (!names && catalog != null)
            foreach (string value in catalog.EnumValues(name))
                result.Add(new(value, CandidateKind.Field) { Detail = "дерево 1С" });
        var known = new HashSet<string>(result.Select(c => c.Text), StringComparer.OrdinalIgnoreCase);
        foreach (Match use in EnumUse.Matches(text))
        {
            if (use.Index < caret && caret < use.Index + use.Length) continue;
            if (!names && !name.Equals(use.Groups["name"].Value, StringComparison.OrdinalIgnoreCase)) continue;
            string item = use.Groups[names ? "name" : "value"].Value;
            if (known.Add(item)) result.Add(new(item, names ? CandidateKind.QueryTable : CandidateKind.Field) { Detail = "из запроса" });
        }
        return result;
    }

    /// <param name="queryText">query text up to the caret</param>
    /// <param name="fullText">the whole query (for aliases, temporary tables and parameters declared after the caret)</param>
    public static List<Candidate> Pool(string queryText, string fullText, ModuleModel? model, MetadataIndex? md, bool console = false, LiveCatalog? catalog = null)
    {
        var ctx = CodeContext.Parse(queryText);
        if (console && EnumContext(queryText, ctx) is { } enumName)
            return EnumCandidates(fullText, queryText.Length, enumName, md, catalog);
        var list = new List<Candidate>();

        if (ctx.Sigil == '&')
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in ParamRx.Matches(fullText)) if (m.Groups["p"].Value != ctx.Prefix) names.Add(m.Groups["p"].Value);
            foreach (var p in ModuleParams(model)) names.Add(p);
            foreach (var n in names)
                list.Add(new Candidate(n, CandidateKind.Param) { Detail = "параметр", Bonus = 40, Doc = () => new DocInfo { Title = "&" + n, Subtitle = "Параметр запроса", Body = $"Установите значение: Запрос.УстановитьПараметр(\"{n}\", Значение);" } });
            return list;
        }

        var (statement, start, tables) = Batch(fullText, queryText.Length);
        var aliases = Aliases(statement, console);
        if (console && md != null && !ctx.AfterDot && AfterOn(queryText[..^ctx.Prefix.Length]))
            OfferJoin(list, queryText[start..^ctx.Prefix.Length], statement, md, true);
        foreach (Match source in CommaSourceRx.Matches(statement))
            if (tables.ContainsKey(source.Groups["src"].Value))
                aliases.TryAdd(source.Groups["a"].Value, source.Groups["src"].Value);
        if (ctx.AfterDot)
        {
            var segs = Chain.Backward(queryText, ctx.DotIndex);
            if (segs == null) return list;
            var names = segs.Select(s => s.Name).ToList();
            if (names.Count == 1 && tables.TryGetValue(aliases.GetValueOrDefault(names[0], names[0]), out var fields))
                foreach (string field in fields)
                    list.Add(FieldCandidate(field, "", "Поле временной таблицы", names[0]));

            // alias chain first (an alias may be named like a table class: ... КАК Документ): Т.Поле.Поле.
            if (aliases.TryGetValue(names[0], out var src))
            {
                if (console && md == null && names.Count == 1)
                    foreach (var (f, type, desc) in MetadataIndex.StandardQueryFields(src))
                    {
                        var candidate = FieldCandidate(f, type, desc + ". Без XML доступны только стандартные и ранее использованные поля.", src);
                        candidate.Detail = "стандартное · без XML";
                        list.Add(candidate);
                    }
                string? path = md != null && ClassName(src.Split('.')[0], md).Length > 0 ? src : null;
                for (int i = 1; i < names.Count && path != null; i++)
                {
                    var f = md!.QueryFields(path).FirstOrDefault(x => x.name.Equals(names[i], StringComparison.OrdinalIgnoreCase));
                    if (f.name == null) { path = null; break; }
                    if (f.type.Length > 0) path = MetadataIndex.QueryPathOfRef(f.type);
                    else if (path.Split('.').Length == 2 && f.desc.StartsWith("Табличная часть", StringComparison.Ordinal)) path = path + "." + f.name;
                    else path = null; // a field without a known type (Регистратор, ВидДвижения...): nothing to offer
                }
                if (path != null)
                {
                    if (names.Count == 1 && ctx.DotIndex > start)
                        OfferJoin(list, queryText[start..ctx.DotIndex], statement, md!, console);
                    foreach (var (f, type, desc) in md!.QueryFields(path)) list.Add(FieldCandidate(f, type, desc, path));
                    return list;
                }
                if (md != null && names.Count > 1) return list;
            }
            else
            {
                string cls = ClassName(names[0], md);
                if (cls.Length > 0 && names.Count == 1)
                {
                    if (md != null)
                    {
                        bool suggestAlias = console && SourceHead.IsMatch(queryText[..^ctx.Prefix.Length])
                            && !Regex.IsMatch(fullText[queryText.Length..], @"^(?:[\w.]|\s*(?:КАК|AS)\b)", RO);
                        foreach (var (n, syn) in md.QueryTables(cls))
                        {
                            list.Add(new Candidate(n, CandidateKind.QueryTable) { Detail = cls, Bonus = 50, Doc = () => new DocInfo { Title = $"{cls}.{n}", Subtitle = "Таблица запроса", Body = syn } });
                            if (suggestAlias && (!aliases.ContainsKey(n) || n.Equals(ctx.Prefix, StringComparison.OrdinalIgnoreCase)))
                                list.Add(new Candidate($"{n} КАК {n}", CandidateKind.QueryTable) { Detail = "с псевдонимом", Bonus = 49 });
                        }
                    }
                    return list;
                }
                if (cls.Length > 0 && names.Count == 2 && md != null)
                {
                    if (cls.Equals("Перечисление", StringComparison.OrdinalIgnoreCase) && TypeRegistry.TryGet("ПеречислениеМенеджер." + names[1], out var en))
                        foreach (var v in en.Members.Values.Where(m => !m.IsMethod))
                            list.Add(new Candidate(v.Name, CandidateKind.Field) { Detail = "значение", Bonus = 50, Doc = () => new DocInfo { Title = $"Перечисление.{names[1]}.{v.Name}", Subtitle = "Значение перечисления" } });
                    foreach (var (n, desc) in md.QuerySubTables(cls, names[1]))
                        list.Add(new Candidate(n, CandidateKind.QueryTable) { Detail = desc.StartsWith("вирт") ? "вирт. таблица" : "табл. часть", Bonus = 75, Doc = () => new DocInfo { Title = $"{cls}.{names[1]}.{n}", Subtitle = desc } });
                    foreach (var (f, type, desc) in md.QueryFields(cls + "." + names[1]))
                        list.Add(FieldCandidate(f, type, desc, $"{cls}.{names[1]}"));
                    return list;
                }
            }
            // no metadata: fields already used after the same alias
            if (names.Count == 1)
                foreach (var f in AliasUseRx.Matches(statement).Cast<Match>()
                             .Where(m => m.Index + start > ctx.DotIndex || m.Index + start + m.Length <= ctx.DotIndex)
                             .Where(m => m.Groups["a"].Value.Equals(names[0], StringComparison.OrdinalIgnoreCase))
                             .Select(m => m.Groups["f"].Value).Where(f => f != ctx.Prefix)
                             .Except(list.Select(c => c.Text), StringComparer.OrdinalIgnoreCase))
                    list.Add(new Candidate(f, CandidateKind.QueryField) { Detail = "поле", Bonus = 40, Doc = () => new DocInfo { Title = $"{names[0]}.{f}", Subtitle = "Поле, уже используемое в тексте запроса" } });
            return list;
        }

        // plain word: aliases, temp tables, keywords, functions, table classes
        foreach (var (alias, source) in aliases)
            list.Add(new Candidate(alias, CandidateKind.Local) { Detail = MetadataIndex.Short(source), Bonus = 60, Doc = () => new DocInfo { Title = alias, Subtitle = "Псевдоним таблицы", Body = source } });
        foreach (var tt in tables.Keys)
            list.Add(new Candidate(tt, CandidateKind.QueryTable) { Detail = "врем. таблица", Bonus = 55, Doc = () => new DocInfo { Title = tt, Subtitle = "Временная таблица (ПОМЕСТИТЬ)" } });
        AddKeywords(list, queryText, ctx.Prefix);
        return list;
    }

    /// <summary>
    /// Base candidates; a multi-word keyword (ЛЕВОЕ СОЕДИНЕНИЕ) is offered only when it starts with the prefix, or when
    /// the words typed before the prefix are its first words: then it inserts only the missing tail (ЛЕВОЕ СОЕ → СОЕДИНЕНИЕ).
    /// </summary>
    private static void AddKeywords(List<Candidate> list, string queryText, string prefix)
    {
        string pl = prefix.ToLowerInvariant();
        string? swapped = Translit.IsLatin(prefix) ? Translit.SwapLayout(pl) : null;
        string[]? typed = null;
        foreach (var c in Base())
        {
            if (c.Text.IndexOf(' ') < 0) { list.Add(c); continue; }
            if (c.Lower.StartsWith(pl, StringComparison.Ordinal) || swapped != null && c.Lower.StartsWith(swapped, StringComparison.Ordinal))
            {
                list.Add(c);
                continue;
            }
            typed ??= TypedWords(queryText, prefix.Length);
            var words = c.Text.Split(' ');
            for (int n = Math.Min(words.Length - 1, typed.Length); n >= 1; n--)
            {
                bool match = true;
                for (int w = 0; w < n && match; w++)
                    match = typed[typed.Length - n + w].Equals(words[w], StringComparison.OrdinalIgnoreCase);
                if (!match || !words[n].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new Candidate(c.Text, c.Kind) { Detail = c.Detail, Bonus = c.Bonus + 10, Doc = c.Doc, Insert = string.Join(" ", words[n..]),
                    MatchFrom = string.Join(" ", words[..n]).Length + 1 });
                break;
            }
        }
    }

    /// <summary>Words separated only by whitespace right before the prefix (last at the end).</summary>
    private static string[] TypedWords(string queryText, int prefixLen)
    {
        string head = queryText[..Math.Max(0, queryText.Length - prefixLen)];
        if (head.Length > 200) head = head[^200..];
        var m = TailWordsRx.Match(head);
        return m.Success ? m.Groups["w"].Captures.Select(x => x.Value).ToArray() : Array.Empty<string>();
    }

    private static IEnumerable<string> ModuleParams(ModuleModel? model)
    {
        if (model == null) return Array.Empty<string>();
        if (!ReferenceEquals(model, _paramModel))
        {
            _paramNames = SetParamRx.Matches(model.Text).Select(m => m.Groups["p"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _paramModel = model;
        }
        return _paramNames;
    }

    // Only completed statements before the caret contribute temporary tables.
    // Keep positions intact while masking quoted values and nested expressions.
    private static (string statement, int start, Dictionary<string, HashSet<string>> tables) Batch(string full, int caret)
    {
        var tables = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (!full.Contains(';')) return (full, 0, tables);
        int start = 0, depth = 0;
        bool quoted = false;
        var mask = full.ToCharArray();
        for (int i = 0; i < full.Length; i++)
        {
            char c = full[i];
            if (c == '"') quoted = !quoted;
            if (quoted || c == '"') { mask[i] = '#'; continue; }
            if (c == '(') depth++;
            if (depth > 0)
            {
                mask[i] = '#';
                if (c == ')') depth--;
                continue;
            }
            if (c != ';') continue;
            if (i >= caret) return (full[start..i], start, tables);
            string text = new(mask, start, i - start);
            start = i + 1;
            TrackTempTable(text, tables, false);
        }
        return (full[start..], start, tables);
    }

    internal static void TrackTempTable(string text, Dictionary<string, HashSet<string>> tables, bool strict)
    {
        if (DropRx.Match(text) is { Success: true } drop)
            tables.Remove(drop.Groups["t"].Value);
        if (TempTableRx.Match(text) is not { Success: true } temp) return;
        string table = temp.Groups["t"].Value;
        if (strict) tables.Remove(table);
        if (SelectRx.Match(text) is not { Success: true } select || temp.Index < select.Length) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string expr in text[select.Length..temp.Index].Split(','))
        {
            if (ProjectionRx.Match(expr) is { Success: true } field)
                names.Add(field.Groups["name"].Value);
            else if (strict) return; // Wildcards and unnamed expressions leave the schema open.
        }
        tables[table] = names;
    }

    private static HashSet<string> TempTables(string queryText) =>
        new(TempTableRx.Matches(queryText).Select(m => m.Groups["t"].Value), StringComparer.OrdinalIgnoreCase);

    private static Candidate FieldCandidate(string name, string type, string desc, string path) =>
        new(name, CandidateKind.QueryField)
        {
            Detail = type.Length > 0 ? ": " + MetadataIndex.Short(type) : "", Bonus = 50,
            Doc = () => new DocInfo { Sig = new SigParts { Name = name, Returns = type }, Subtitle = "Поле · " + path, Body = desc },
        };

    // Restrict predicates to the direct ON clause of the latest join. The normal
    // field pool remains available even when scopes or reference types conflict.
    private static void OfferJoin(List<Candidate> list, string head, string statement, MetadataIndex md, bool console)
    {
        if (statement.Length > 24000 || statement.Contains('"') || JoinScope.Count(statement) != 1) return;
        var matches = JoinTable.Matches(head);
        if (matches.Count < 2 || matches.Count != JoinOperators.Count(head)) return;
        var last = matches[^1];
        if (last.Groups["keyword"].Value.ToUpperInvariant() is not ("СОЕДИНЕНИЕ" or "JOIN") ||
            JoinTail.Match(head[(last.Index + last.Length)..]) is not { Success: true } tail) return;
        string alias = tail.Groups["alias"].Value;
        if (alias.Length == 0 && !console) return;
        var tables = new Dictionary<string, MdObject>(StringComparer.OrdinalIgnoreCase);
        foreach (Match source in matches)
        {
            string cls = source.Groups["class"].Value;
            string name = source.Groups["table"].Value;
            var group = md.Config.Objects.FirstOrDefault(g => MetadataIndex.KindTitle(g.Key).Equals(cls, StringComparison.OrdinalIgnoreCase));
            if (group.Value == null || !group.Value.TryGetValue(name, out var obj) ||
                !tables.TryAdd(source.Groups["alias"].Value, obj)) return;
        }
        string joined = last.Groups["alias"].Value;
        bool whole = alias.Length == 0;
        if (whole) alias = joined;
        if (!tables.TryGetValue(alias, out var left)) return;
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match source in JoinTable.Matches(statement))
            if (!known.Add(source.Groups["alias"].Value)) return;
        foreach (Match source in TempSourceRx.Matches(statement))
            if (!known.Add(source.Groups["a"].Value)) return;
        var conditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (other, right) in tables)
        {
            if (other.Equals(alias, StringComparison.OrdinalIgnoreCase) || left == right ||
                !(joined.Equals(alias, StringComparison.OrdinalIgnoreCase) || other == joined)) continue;
            foreach (string field in References(left, right)) conditions.Add($"{field} = {other}.Ссылка");
            foreach (string field in References(right, left)) conditions.Add($"Ссылка = {other}.{field}");
        }
        if (!console && conditions.Count != 1) return;
        foreach (string condition in conditions)
            list.Add(new Candidate(whole ? alias + "." + condition : condition, CandidateKind.QueryField)
            {
                Bonus = 85, Detail = "условие связи",
                Doc = () => new DocInfo { Title = alias + "." + condition, Subtitle = "Соединение по типу ссылки из метаданных" },
            });

        static IEnumerable<string> References(MdObject source, MdObject target)
        {
            string path = MetadataIndex.KindTitle(target.Kind) + "." + target.Name;
            foreach (var field in source.Attributes.Concat(source.Dimensions).Concat(source.Resources))
                if (field.Types.Count == 1 && string.Equals(MetadataIndex.QueryPathOfRef(field.Types[0]), path, StringComparison.OrdinalIgnoreCase))
                    yield return field.Name;
        }
    }

    private static string ClassName(string word, MetadataIndex? md)
    {
        var classes = md != null ? MetadataIndex.QueryClasses : DefaultClasses;
        return classes.FirstOrDefault(c => c.Equals(word, StringComparison.OrdinalIgnoreCase)) ?? "";
    }

    /// <summary>
    /// Table alias -> source ("Справочник.Номенклатура", "РегистрНакопления.Остатки.Остатки", "ВТ"). Only real sources:
    /// a table class as the first segment, or a single name after ИЗ / СОЕДИНЕНИЕ (or after a comma, if it is a
    /// temporary table). Field aliases (Т.Артикул КАК Арт, ВЫРАЗИТЬ(Х КАК Справочник.Y)) are not table aliases.
    /// </summary>
    public static Dictionary<string, string> Aliases(string queryText, bool implicitNames = false)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SourceRx.Matches(queryText))
        {
            string src = Regex.Replace(m.Groups["src"].Value, @"\s+", "");
            if (ClassName(src.Split('.')[0], null).Length > 0) res[m.Groups["a"].Value] = src;
        }
        if (implicitNames)
            foreach (Match m in PlainSource.Matches(queryText))
                if (ClassName(m.Groups["src"].Value.Split('.')[0], null).Length > 0)
                    res.TryAdd(m.Groups["name"].Value, m.Groups["src"].Value);
        foreach (Match m in TempSourceRx.Matches(queryText))
            res.TryAdd(m.Groups["a"].Value, m.Groups["src"].Value);
        HashSet<string>? temps = null;
        foreach (Match m in CommaSourceRx.Matches(queryText))
            if ((temps ??= TempTables(queryText)).Contains(m.Groups["src"].Value))
                res.TryAdd(m.Groups["a"].Value, m.Groups["src"].Value);
        return res;
    }

    private static List<Candidate> Base()
    {
        if (_base != null) return _base;
        var list = new List<Candidate>();
        foreach (var (t, d) in Keywords)
            list.Add(new Candidate(t, CandidateKind.QueryKeyword) { Bonus = 25, Doc = () => new DocInfo { Title = t, Subtitle = "Язык запросов · ключевое слово", Body = d } });
        foreach (var (n, p, d) in Functions)
            list.Add(new Candidate(n, CandidateKind.GlobalFunction)
            {
                Detail = "функция", Bonus = 20, Insert = n + "(",
                Doc = () => new DocInfo { Sig = new SigParts { Name = n, Params = SigParts.ParseParams(p) }, Subtitle = "Язык запросов · функция", Body = d },
            });
        foreach (var c in DefaultClasses)
            list.Add(new Candidate(c, CandidateKind.QueryTable) { Detail = "таблицы", Bonus = 22, Insert = c + ".", Doc = () => new DocInfo { Title = c, Subtitle = "Класс таблиц запроса", Body = $"{c}.<Имя> — таблица объекта." } });
        return _base = list;
    }
}
