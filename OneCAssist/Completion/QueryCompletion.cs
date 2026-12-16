using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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
    private const string Id = @"[\p{L}_][\p{L}\p{Nd}_]*";
    private static readonly Regex QueryWordRx = new(@"\b(ВЫБРАТЬ|SELECT|ПОМЕСТИТЬ|УНИЧТОЖИТЬ)\b", RO);
    private static readonly Regex SourceRx = new($@"(?<src>{Id}(?:\s*\.\s*{Id}){{1,2}})\s*(?:\([^()]*(?:\([^()]*\)[^()]*)*\))?\s+(?:КАК|AS)\s+(?<a>{Id})", RO);
    private static readonly Regex TempSourceRx = new($@"\b(?:ИЗ|FROM|СОЕДИНЕНИЕ|JOIN)\s+(?<src>{Id})\s+(?:КАК|AS)\s+(?<a>{Id})", RO);
    private static readonly Regex AliasUseRx = new($@"\b(?<a>{Id})\s*\.\s*(?<f>{Id})", RO);
    private static readonly Regex ParamRx = new($@"&(?<p>{Id})", RO);
    private static readonly Regex SetParamRx = new($@"УстановитьПараметр\s*\(\s*""(?<p>[^""]+)""", RO);
    private static readonly Regex TempTableRx = new($@"\b(?:ПОМЕСТИТЬ|INTO)\s+(?<t>{Id})", RO);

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

    /// <summary>
    /// If the caret is inside a query string, returns the query text from the opening quote to the caret
    /// (continuation bars removed); otherwise null.
    /// </summary>
    public static string? Extract(string beforeNorm)
    {
        var lines = beforeNorm.Split('\n');
        var parts = new List<string>();
        bool found = false, sawBar = false;
        for (int i = lines.Length - 1; i >= 0 && lines.Length - i <= 80; i--)
        {
            string line = lines[i], t = line.TrimStart(' ', '\t');
            if (t.StartsWith('|')) { parts.Insert(0, t[1..]); sawBar = true; continue; }
            // opening line: find the quote that starts the still-open string
            int open = -1; bool inStr = false;
            for (int k = 0; k < line.Length; k++)
            {
                char c = line[k];
                if (c == '"') { inStr = !inStr; if (inStr) open = k; }
                else if (!inStr && c == '/' && k + 1 < line.Length && line[k + 1] == '/') break;
            }
            if (!inStr || open < 0) return null;
            parts.Insert(0, line[(open + 1)..]);
            found = true;
            break;
        }
        if (!found && !sawBar) return null;
        string text = string.Join("\n", parts).Replace("\"\"", "\"");
        // short tails can begin in the middle of a long query: accept typical query words as well
        if (QueryWordRx.IsMatch(text) || Regex.IsMatch(text, @"\b(ИЗ|ГДЕ|FROM|WHERE)\b", RO)) return text;
        return found && text.Trim().Length == 0 ? text : null; // `= "` + start typing: let keywords show
    }

    public static List<Candidate> Pool(string queryText, ModuleModel? model, MetadataIndex? md)
    {
        var ctx = CodeContext.Parse(queryText);
        var list = new List<Candidate>();

        if (ctx.Sigil == '&')
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in ParamRx.Matches(queryText)) if (m.Groups["p"].Value != ctx.Prefix) names.Add(m.Groups["p"].Value);
            if (model != null) foreach (Match m in SetParamRx.Matches(model.Text)) names.Add(m.Groups["p"].Value);
            foreach (var n in names)
                list.Add(new Candidate(n, CandidateKind.Param) { Detail = "параметр", Bonus = 40, Doc = () => new DocInfo { Title = "&" + n, Subtitle = "Параметр запроса", Body = $"Установите значение: Запрос.УстановитьПараметр(\"{n}\", Значение);" } });
            return list;
        }

        if (ctx.AfterDot)
        {
            var segs = Chain.Backward(queryText, ctx.DotIndex);
            if (segs == null) return list;
            var names = segs.Select(s => s.Name).ToList();
            var aliases = Aliases(queryText);
            string cls = ClassName(names[0], md);

            if (cls.Length > 0 && names.Count == 1)
            {
                if (md != null)
                    foreach (var (n, syn) in md.QueryTables(cls))
                        list.Add(new Candidate(n, CandidateKind.QueryTable) { Detail = cls, Bonus = 50, Doc = () => new DocInfo { Title = $"{cls}.{n}", Subtitle = "Таблица запроса", Body = syn } });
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

            // alias chain: Т.Поле.Поле.
            if (aliases.TryGetValue(names[0], out var src))
            {
                string? path = md != null && ClassName(src.Split('.')[0], md).Length > 0 ? src : null;
                for (int i = 1; i < names.Count && path != null; i++)
                {
                    var f = md!.QueryFields(path).FirstOrDefault(x => x.name.Equals(names[i], StringComparison.OrdinalIgnoreCase));
                    if (f.name == null) { path = null; break; }
                    path = f.type.Length > 0 ? MetadataIndex.QueryPathOfRef(f.type) : path.Split('.').Length == 2 ? path + "." + f.name : null;
                }
                if (path != null)
                {
                    foreach (var (f, type, desc) in md!.QueryFields(path)) list.Add(FieldCandidate(f, type, desc, path));
                    return list;
                }
            }
            // no metadata: fields already used after the same alias
            if (names.Count == 1)
                foreach (var f in AliasUseRx.Matches(queryText).Cast<Match>()
                             .Where(m => m.Groups["a"].Value.Equals(names[0], StringComparison.OrdinalIgnoreCase))
                             .Select(m => m.Groups["f"].Value).Where(f => f != ctx.Prefix).Distinct(StringComparer.OrdinalIgnoreCase))
                    list.Add(new Candidate(f, CandidateKind.QueryField) { Detail = "поле", Bonus = 40, Doc = () => new DocInfo { Title = $"{names[0]}.{f}", Subtitle = "Поле, уже используемое в тексте запроса" } });
            return list;
        }

        // plain word: aliases, temp tables, keywords, functions, table classes
        foreach (var (alias, source) in Aliases(queryText))
            list.Add(new Candidate(alias, CandidateKind.Local) { Detail = MetadataIndex.Short(source), Bonus = 60, Doc = () => new DocInfo { Title = alias, Subtitle = "Псевдоним таблицы", Body = source } });
        foreach (Match m in TempTableRx.Matches(queryText))
        {
            string tt = m.Groups["t"].Value;
            list.Add(new Candidate(tt, CandidateKind.QueryTable) { Detail = "врем. таблица", Bonus = 55, Doc = () => new DocInfo { Title = tt, Subtitle = "Временная таблица (ПОМЕСТИТЬ)" } });
        }
        list.AddRange(Base());
        return list;
    }

    private static Candidate FieldCandidate(string name, string type, string desc, string path) =>
        new(name, CandidateKind.QueryField)
        {
            Detail = type.Length > 0 ? ": " + MetadataIndex.Short(type) : "", Bonus = 50,
            Doc = () => new DocInfo { Sig = new SigParts { Name = name, Returns = type }, Subtitle = "Поле · " + path, Body = desc },
        };

    private static string ClassName(string word, MetadataIndex? md)
    {
        var classes = md != null ? MetadataIndex.QueryClasses : DefaultClasses;
        return classes.FirstOrDefault(c => c.Equals(word, StringComparison.OrdinalIgnoreCase)) ?? "";
    }

    /// <summary>alias -> source ("Справочник.Номенклатура", "РегистрНакопления.Остатки.Остатки", "ВТ").</summary>
    public static Dictionary<string, string> Aliases(string queryText)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SourceRx.Matches(queryText))
            res[m.Groups["a"].Value] = Regex.Replace(m.Groups["src"].Value, @"\s+", "");
        foreach (Match m in TempSourceRx.Matches(queryText))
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
