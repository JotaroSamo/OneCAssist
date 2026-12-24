using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OneCAssist.Metadata;

namespace OneCAssist.Completion;

/// <summary>A ready piece of code the programmer probably wants next. Body uses the template format of <see cref="Snippets"/>.</summary>
internal sealed record Intent(string Id, string Body, double Probability, string Why)
{
    public string FirstLine => Body.Split('\n')[0].Replace("$0", "").TrimEnd();
    public bool Several => Body.Contains('\n');
}

/// <summary>
/// Guesses the next statement without any AI: rules for typical 1C sequences (query, selection, table, object...)
/// plus how often one statement follows another in the user's own code. The answers of the user (taken or typed over)
/// move the probability. Worker thread only.
/// </summary>
internal sealed class IntentPredictor
{
    public const double Sure = 0.5; // shown at the caret without being asked
    private const double PriorWeight = 20;
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Id = @"[\p{L}_][\p{L}\p{Nd}_]*";
    private static readonly Regex AssignRx = new($@"^(?<v>{Id})\s*=\s*(?<r>.+?);?$", RO | RegexOptions.Singleline);
    private static readonly Regex MemberRx = new($@"^(?<v>{Id})\s*\.\s*(?<m>{Id})\s*(?<op>[=(.])", RO);
    private static readonly Regex NewRx = new($@"^Новый\s+(?<t>{Id})\s*(?<a>\(.*\))?$", RO | RegexOptions.Singleline);
    private static readonly Regex QueryParamRx = new($@"&(?<p>{Id})", RO);
    private static readonly Regex SetParamRx = new($@"\.\s*УстановитьПараметр\s*\(\s*""(?<p>[^""]*)""", RO);
    private static readonly Regex InsertRx = new($@"\.\s*Вставить\s*\(\s*""(?<k>[^""]*)""\s*,\s*(?<v>{Id})\s*\)", RO);
    private static readonly Regex FieldFromRx = new($@"^(?<v>{Id})\s*\.\s*(?<f>{Id})\s*=\s*(?<s>{Id})\s*\.\s*(?<g>{Id})\s*;?$", RO);

    private readonly UsageStats _usage;
    private ModuleModel? _learned;
    private IntentStats _own = new();
    internal volatile IntentStats? Config; // from the configuration dump, set by the loading thread

    internal IntentPredictor(UsageStats usage) => _usage = usage;

    internal void Taken(string id) => _usage.Record("+намерение:" + id);
    internal void Ignored(string id) => _usage.Record("-намерение:" + id);

    /// <summary>A habit is somebody's code: only its hash goes to usage.json.</summary>
    private static string HabitId(string shape) =>
        "привычка:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(shape.ToUpperInvariant())), 0, 8);

    /// <summary>Moves the probability by what the user did with this guess before.</summary>
    private double Learned(string id, double p)
    {
        int yes = _usage.Count("+намерение:" + id), no = _usage.Count("-намерение:" + id);
        return (p * PriorWeight + yes) / (PriorWeight + yes + no);
    }

    /// <summary>Guesses for a new statement on this line, the most probable first.</summary>
    internal List<Intent> Predict(ModuleModel model, MethodInfo? method, int line)
    {
        var found = new List<Intent>();
        if (method == null || line <= method.StartLine || line > method.EndLine || method.EndLine - method.StartLine > 1500) return found;
        var before = IntentStats.Split(model.Lines, method.StartLine, line - 1);
        var after = IntentStats.Split(model.Lines, line + 1, method.EndLine);
        if (before.Count == 0 || !Finished(before[^1].Code)) return found;
        var ctx = new Context(model, method, before, after);
        Rules(ctx, found);
        Habits(ctx, model, found);

        var known = new HashSet<string>(before.Concat(after).Select(s => Squeeze(s.Text)), StringComparer.OrdinalIgnoreCase);
        return found.Where(f => !known.Contains(Squeeze(f.Body.Split('\n')[0].Replace("$0", ""))))
            .GroupBy(f => Squeeze(f.Body.Split('\n')[0]), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                // a rule and a habit that agree are independent evidence
                var best = g.OrderByDescending(f => f.Body.Length).First();
                // the open module is usually in the dump too: two habits are one piece of evidence
                double miss = 1;
                foreach (var kind in g.GroupBy(f => f.Id.StartsWith("привычка:", StringComparison.Ordinal))) miss *= 1 - kind.Max(f => f.Probability);
                string why = string.Join("; ", g.Select(f => f.Why).Distinct());
                return best with { Probability = Math.Min(0.97, Learned(best.Id, 1 - miss)), Why = why };
            })
            .Where(f => f.Probability >= 0.1)
            .OrderByDescending(f => f.Probability).Take(6).ToList();
    }

    private static string Squeeze(string s) => Regex.Replace(s, @"\s+", "");

    private static bool Finished(string code) => code.EndsWith(';') || IntentStats.IsHeader(code) ||
        Regex.IsMatch(code, @"(?<![\p{L}\p{Nd}_])(Тогда|Цикл|Попытка|Исключение|Иначе|Then|Do|Try|Except|Else)$", RO);

    // ------------------------------------------------------------------ habits

    private void Habits(Context c, ModuleModel model, List<Intent> found)
    {
        if (!ReferenceEquals(model, _learned) && model.LineCount <= 8000)
        {
            _own = new IntentStats();
            _own.Learn(model.Lines);
            _learned = model;
        }
        var vars = IntentStats.Variables(c.Before.Concat(c.After));
        foreach (var (stats, where) in new[] { (_own, "в этом модуле"), (Config, "в конфигурации") })
        {
            if (stats == null) continue;
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // the longer context answers first
            foreach (var (code, shape, share, count) in stats.After(c.Before, vars))
                if (taken.Add(code) && Fits(code, c)) found.Add(new Intent(HabitId(shape), Close(code, c), share, $"так продолжается {where}: {count} раз(а)"));
        }
    }

    /// <summary>The learned statement compiles here: jumps and returns are in place and every name is known in this module.</summary>
    private static bool Fits(string code, Context c)
    {
        string first = IntentStats.FirstWord(code).ToUpperInvariant();
        var open = c.Open().Select(s => IntentStats.FirstWord(s.Code).ToUpperInvariant()).ToList();
        if (first is "ВОЗВРАТ" or "RETURN" && code.TrimEnd(';', ' ').Length > first.Length != c.Method.IsFunction) return false;
        if (first is "ПРЕРВАТЬ" or "BREAK" or "ПРОДОЛЖИТЬ" or "CONTINUE" && !open.Any(w => w is "ДЛЯ" or "FOR" or "ПОКА" or "WHILE")) return false;
        if (first is "ВЫЗВАТЬИСКЛЮЧЕНИЕ" or "RAISE" && code.TrimEnd(';', ' ').Length == first.Length && !c.InExcept()) return false;
        if (!c.Method.Async && Regex.IsMatch(code, @"(?<![\p{L}\p{Nd}_.])(Ждать|Await)(?![\p{L}\p{Nd}_])", RO)) return false;
        var side = Directives.SideOf(c.Method, c.Model.IsFormModule);
        string bare = Regex.Replace(code, @"""[^""]*""", m => "\"" + new string('_', m.Length - 2) + "\"");
        foreach (Match t in Regex.Matches(bare, $@"(?<![\p{{L}}\p{{Nd}}_.])Новый\s+(?<t>{Id})", RO))
            if (side != ExecSide.Unknown && Directives.TypeMissing(t.Groups["t"].Value, side)) return false;
        foreach (var (name, call) in IntentStats.Needs(bare))
        {
            if (c.Model.Methods.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { if (call) continue; return false; }
            // a name this method already uses is known here
            if (!call && Regex.IsMatch(string.Join("\n", c.Before.Select(s => s.Code)), $@"(?<![\p{{L}}\p{{Nd}}_.]){name}(?![\p{{L}}\p{{Nd}}_])", RO)) continue;
            bool global = BslLibrary.Globals.TryGetValue(name, out var g) && g.IsMethod == call;
            if (global && side != ExecSide.Unknown && (call ? Directives.FunctionMissing(name, side)
                : Directives.IsClient(side) ? Directives.ServerOnlyGlobals.Contains(name) : Directives.ClientOnlyGlobals.Contains(name))) return false;
            if (global || !call && (c.Taken(name) || c.Model.Md?.ResolveHead(c.Model.Owner, name) != null)) continue;
            return false;
        }
        return true;
    }

    /// <summary>A block header needs its end; a plain statement ends where the caret goes.</summary>
    private static string Close(string code, Context c)
    {
        string end = Regex.IsMatch(code, @"\bТогда$", RO) ? "КонецЕсли;" : Regex.IsMatch(code, @"\bЦикл$", RO) ? "КонецЦикла;"
            : Regex.IsMatch(code, @"\bThen$", RO) ? "EndIf;" : Regex.IsMatch(code, @"\bDo$", RO) ? "EndDo;" : "";
        return end.Length == 0 ? code + "$0" : code + "\n\t$0\n" + end;
    }

    // ------------------------------------------------------------------ rules

    private sealed class Context
    {
        public readonly ModuleModel Model;
        public readonly MethodInfo Method;
        public readonly List<Statement> Before, After;
        public readonly string Code;       // the whole method, strings blanked
        public readonly Statement Last;
        public Context(ModuleModel model, MethodInfo method, List<Statement> before, List<Statement> after)
        {
            Model = model; Method = method; Before = before; After = after; Last = before[^1];
            Code = string.Join("\n", before.Concat(after).Select(s => s.Code));
        }

        /// <summary>"Имя.Член" is somewhere in the method.</summary>
        public bool Has(string v, string member) => Regex.IsMatch(Code, $@"(?<![\p{{L}}\p{{Nd}}_.]){v}\s*\.\s*(?:{member})(?![\p{{L}}\p{{Nd}}_])", RO);
        public string? TypeOf(string v) => Method.Vars.TryGetValue(v, out var i) ? Model.TypeOfVar(i)?.Name : null;
        public TypeRef? Ref(string v) => Method.Vars.TryGetValue(v, out var i) ? Model.TypeOfVar(i) : null;
        public bool Taken(string name) => Method.Vars.ContainsKey(name) || Model.ModuleVars.ContainsKey(name);
        public string Free(params string[] names)
        {
            foreach (var n in names) if (!Taken(n)) return n;
            for (int i = 2; ; i++) if (!Taken(names[0] + i)) return names[0] + i;
        }
        /// <summary>The variable is assigned before the caret (or is a parameter).</summary>
        public string? Visible(string name) => Method.Params.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name
            ?? Before.Select(s => AssignRx.Match(s.Code)).Where(m => m.Success && m.Groups["v"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Groups["v"].Value).FirstOrDefault();

        /// <summary>After "Исключение" of a Попытка that is still open.</summary>
        public bool InExcept()
        {
            var tries = new Stack<bool>();
            foreach (var s in Before)
                switch (IntentStats.FirstWord(s.Code).ToUpperInvariant())
                {
                    case "ПОПЫТКА" or "TRY": tries.Push(false); break;
                    case "ИСКЛЮЧЕНИЕ" or "EXCEPT": if (tries.TryPop(out _)) tries.Push(true); break;
                    case "КОНЕЦПОПЫТКИ" or "ENDTRY": tries.TryPop(out _); break;
                }
            return tries.Contains(true);
        }

        /// <summary>Block headers that are still open at the caret, the innermost last.</summary>
        public List<Statement> Open()
        {
            var open = new List<Statement>();
            foreach (var s in Before)
            {
                string w = IntentStats.FirstWord(s.Code).ToUpperInvariant();
                if (w is "ЕСЛИ" or "ДЛЯ" or "ПОКА" or "ПОПЫТКА" or "IF" or "FOR" or "WHILE" or "TRY") open.Add(s);
                else if (w is "КОНЕЦЕСЛИ" or "КОНЕЦЦИКЛА" or "КОНЕЦПОПЫТКИ" or "ENDIF" or "ENDDO" or "ENDTRY" && open.Count > 0) open.RemoveAt(open.Count - 1);
            }
            return open;
        }
    }

    private static void Rules(Context c, List<Intent> res)
    {
        void Add(string id, double p, string why, string body) => res.Add(new Intent(id, body.Contains("$0") ? body : body + "$0", p, why));
        string code = c.Last.Code;

        if (Regex.IsMatch(code, @"^НачатьТранзакцию\s*\(\s*\)\s*;$", RO) && !Regex.IsMatch(c.Code, @"ЗафиксироватьТранзакцию", RO))
        {
            Add("транзакция", .92, "транзакцию нужно зафиксировать или отменить",
                "Попытка\n\t$0\n\tЗафиксироватьТранзакцию();\nИсключение\n\tОтменитьТранзакцию();\n\tВызватьИсключение;\nКонецПопытки;");
            return;
        }

        var assign = AssignRx.Match(code);
        var member = MemberRx.Match(code);
        string v = assign.Success ? assign.Groups["v"].Value : member.Success ? member.Groups["v"].Value : "";
        string m = member.Success ? member.Groups["m"].Value.ToUpperInvariant() : "";
        string type = v.Length > 0 ? c.TypeOf(v) ?? "" : "";
        var made = assign.Success ? NewRx.Match(assign.Groups["r"].Value.Trim()) : Match.Empty;
        string created = made.Success ? made.Groups["t"].Value.ToUpperInvariant() : "";
        bool noArgs = made.Success && made.Groups["a"].Value.Trim('(', ')', ' ').Length == 0;

        if (Movements(c, v, assign.Success, Add)) return;
        if (IntentStats.IsHeader(code))
        {
            var p = c.Method.Params.FirstOrDefault(x => x.Default == null);
            if (p != null) Add("проверка параметра", .25, "проверка параметра в начале метода",
                $"Если Не ЗначениеЗаполнено({p.Name}) Тогда\n\tВозврат{(c.Method.IsFunction ? " Неопределено" : "")};\nКонецЕсли;");
        }
        else if (type == "Запрос" && (created == "ЗАПРОС" || m is "ТЕКСТ" or "УСТАНОВИТЬПАРАМЕТР")) Query(c, v, created == "ЗАПРОС" && noArgs, Add);
        else if (assign.Success && type == "РезультатЗапроса" && !c.Has(v, "Выбрать|Выгрузить"))
        {
            string s = c.Free("Выборка", "ВыборкаДетальныеЗаписи");
            Add("выборка", .6, "результат запроса обходят выборкой", $"{s} = {v}.Выбрать();\nПока {s}.Следующий() Цикл\n\t$0\nКонецЦикла;");
            if (!c.Has(v, "Пустой")) Add("пустой результат", .35, "запрос мог ничего не вернуть",
                $"Если {v}.Пустой() Тогда\n\tВозврат{(c.Method.IsFunction ? " Неопределено" : "")};$0\nКонецЕсли;");
        }
        else if (assign.Success && type == "ВыборкаИзРезультатаЗапроса" && !c.Has(v, "Следующий"))
        {
            Add("обход выборки", .8, "выборка ещё не обходится", $"Пока {v}.Следующий() Цикл\n\t$0\nКонецЦикла;");
            Add("первая запись", .15, "нужна только первая запись", $"Если {v}.Следующий() Тогда\n\t$0\nКонецЕсли;");
        }
        else if (type == "Структура" && (created == "СТРУКТУРА" && noArgs || m == "ВСТАВИТЬ")) Fill(c, v, created == "СТРУКТУРА", Add);
        else if (type == "ТаблицаЗначений" && created == "ТАБЛИЦАЗНАЧЕНИЙ" && !c.Has(v, "Колонки"))
            Add("колонка", .85, "у новой таблицы ещё нет колонок", $"{v}.Колонки.Добавить(\"$0\");");
        else if (type == "ТаблицаЗначений" && m == "КОЛОНКИ")
        {
            Add("ещё колонка", .45, "колонки обычно добавляют подряд", $"{v}.Колонки.Добавить(\"$0\");");
            if (!c.Has(v, "Добавить")) Add("новая строка", .3, "таблицу начинают заполнять", $"{c.Free("НоваяСтрока", "СтрокаТаблицы")} = {v}.Добавить();");
        }
        else if (type == "СтрокаТаблицыЗначений") 
        {
            string from = assign.Success ? assign.Groups["r"].Value : "";
            if (!assign.Success || Regex.IsMatch(from, @"\.\s*(?:Добавить|Вставить)\s*\([^()]*\)$", RO)) Row(c, v, assign.Success, Add);
            else if (Regex.IsMatch(from, @"\.\s*Найти\s*\(.*\)$", RO | RegexOptions.Singleline) && !Regex.IsMatch(c.Code, $@"{v}\s*(?:=|<>)\s*Неопределено", RO))
                Add("строка найдена", .6, "Найти возвращает Неопределено, если строки нет", $"Если {v} <> Неопределено Тогда\n\t$0\nКонецЕсли;");
        }
        else if (created == "МАССИВ" && noArgs && !c.Has(v, "Добавить")) Add("элемент массива", .6, "новый массив пуст", $"{v}.Добавить($0);");
        else if (created == "СООБЩЕНИЕПОЛЬЗОВАТЕЛЮ" && !c.Has(v, "Текст")) Add("текст сообщения", .9, "у сообщения нет текста", $"{v}.Текст = \"$0\";");
        else if (type == "СообщениеПользователю" && !c.Has(v, "Сообщить")) Add("вывести сообщение", .75, "сообщение ещё не выведено", $"{v}.Сообщить();");
        else if (created == "ЗАПИСЬТЕКСТА" && !c.Has(v, "ЗаписатьСтроку|Записать")) Add("запись строки", .6, "файл открыт для записи", $"{v}.ЗаписатьСтроку($0);");
        else if (type == "ЗаписьТекста" && m is "ЗАПИСАТЬ" or "ЗАПИСАТЬСТРОКУ" && !c.Has(v, "Закрыть")) Add("закрыть файл", .45, "файл ещё не закрыт", $"{v}.Закрыть();");
        else if (assign.Success || member.Success && member.Groups["op"].Value == "=") Object(c, v, assign.Success, Add);

        Return(c, v, Add);
    }

    private delegate void Adder(string id, double p, string why, string body);

    private static void Query(Context c, string v, bool empty, Adder add)
    {
        if (empty && !c.Has(v, "Текст"))
        {
            add("текст запроса", .9, "у запроса нет текста", $"{v}.Текст =\n\t\"ВЫБРАТЬ\n\t|\t$0\n\t|ИЗ\n\t|\t\";");
            return;
        }
        var own = new Regex($@"^{v}\s*(?:=|\.\s*Текст\s*=)", RO);
        string text = string.Join("\n", c.Before.Where(s => own.IsMatch(s.Code)).Select(s => s.Text));
        // a text built elsewhere: its parameters are unknown, so "all are set" is not certain either
        bool known = text.Contains('"');
        var set = c.Before.Concat(c.After).Where(s => Regex.IsMatch(s.Code, $@"^{v}\s*\.\s*УстановитьПараметр\s*\(", RO))
            .SelectMany(s => SetParamRx.Matches(s.Text).Select(x => x.Groups["p"].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var other in c.Before.Concat(c.After)) // "&Отбор" replaced in the text is not a parameter
            foreach (Match r in Regex.Matches(other.Text, $@"(?:СтрЗаменить|StrReplace)\s*\([^""]*""&(?<p>{Id})""", RO)) set.Add(r.Groups["p"].Value);
        var missing = QueryParamRx.Matches(Regex.Replace(text, @"//.*", "")).Select(x => x.Groups["p"].Value).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !set.Contains(p)).ToList();
        if (missing.Count > 0)
        {
            bool caret = false;
            var lines = missing.Select(p =>
            {
                if (c.Visible(p) is { } value) return $"{v}.УстановитьПараметр(\"{p}\", {value});";
                string line = $"{v}.УстановитьПараметр(\"{p}\", {(caret ? "" : "$0")});";
                caret = true;
                return line;
            }).ToList();
            // a line without a value would not compile: offer the lines up to the first unknown value only
            int stop = lines.FindIndex(l => l.Contains("$0"));
            add("параметры запроса", .92, $"в тексте запроса есть &{string.Join(", &", missing)}", string.Join("\n", stop < 0 ? lines : lines.Take(stop + 1)));
            return;
        }
        if (c.Has(v, "Выполнить|ВыполнитьПакет")) return;
        double k = known ? 1 : .6;
        string s = c.Free("Выборка", "ВыборкаДетальныеЗаписи");
        add("выполнить и обойти", .58 * k, "запрос готов, но не выполнен", $"{s} = {v}.Выполнить().Выбрать();\nПока {s}.Следующий() Цикл\n\t$0\nКонецЦикла;");
        add("выполнить", .3 * k, "запрос готов, но не выполнен", $"{c.Free("РезультатЗапроса", "Результат")} = {v}.Выполнить();");
        add("выгрузить", .25 * k, "результат нужен таблицей", $"{c.Free("Таблица", "ТаблицаДанных")} = {v}.Выполнить().Выгрузить();");
    }

    /// <summary>Отбор.Вставить("Номенклатура", Номенклатура): the next parameter of the method that is not there yet.</summary>
    private static void Fill(Context c, string v, bool fresh, Adder add)
    {
        var pairs = c.Before.Where(s => Regex.IsMatch(s.Code, $@"^{v}\s*\.\s*Вставить", RO)).Select(s => InsertRx.Match(s.Text)).ToList();
        var keys = c.Before.Concat(c.After).Where(s => Regex.IsMatch(s.Code, $@"^{v}\s*\.\s*Вставить", RO))
            .Select(s => Regex.Match(s.Text, @"""([^""]*)""").Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = pairs.Where(x => x.Success).Select(x => x.Groups["v"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = c.Method.Params.FirstOrDefault(p => !keys.Contains(p.Name) && !used.Contains(p.Name));
        bool same = pairs.Count > 0 && pairs[^1].Success && pairs[^1].Groups["k"].Value.Equals(pairs[^1].Groups["v"].Value, StringComparison.OrdinalIgnoreCase);
        if (next != null) add("ключ из параметра", fresh ? .55 : same ? .6 : .2, "параметр метода ещё не в структуре", $"{v}.Вставить(\"{next.Name}\", {next.Name});");
        else if (fresh && keys.Count == 0) add("ключ структуры", .55, "структура пуста", $"{v}.Вставить(\"$0\", );");
    }

    /// <summary>A new row of a value table: the columns that have no value yet, from the row of the surrounding loop.</summary>
    private static void Row(Context c, string v, bool fresh, Adder add)
    {
        var columns = c.Ref(v)?.Extra;
        if (columns == null || columns.Count == 0) return;
        var done = c.Before.Concat(c.After).Select(s => MemberRx.Match(s.Code))
            .Where(x => x.Success && x.Groups["op"].Value == "=" && x.Groups["v"].Value.Equals(v, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Groups["m"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = columns.Where(x => !done.Contains(x)).ToList();
        string? source = null;
        foreach (var s in c.Open())
            if (Regex.Match(s.Code, $@"^(?:Для\s+Каждого\s+(?<s>{Id})\s+Из\b|Пока\s+(?<s>{Id})\s*\.\s*Следующий)", RO) is { Success: true } loop) source = loop.Groups["s"].Value;
        if (fresh && source != null && !Regex.IsMatch(c.Code, $@"ЗаполнитьЗначенияСвойств\s*\(\s*{v}\b", RO))
            add("заполнить строку", .55, "строка заполняется из текущей строки цикла", $"ЗаполнитьЗначенияСвойств({v}, {source});");
        if (left.Count == 0) return;
        var last = FieldFromRx.Match(c.Last.Code);
        if (!fresh && last.Success && last.Groups["f"].Value.Equals(last.Groups["g"].Value, StringComparison.OrdinalIgnoreCase))
            add("следующая колонка", .7, "колонка ещё не заполнена", $"{v}.{left[0]} = {last.Groups["s"].Value}.{left[0]};");
        else if (c.Visible(left[0]) is { } value) add("колонка из переменной", .65, "есть переменная с именем колонки", $"{v}.{left[0]} = {value};");
        else add("колонка строки", fresh ? .5 : .6, "колонка ещё не заполнена", $"{v}.{left[0]} = $0;");
    }

    private static readonly Regex MoveSetRx = new($@"^Движения\s*\.\s*(?<r>{Id})\s*\.\s*(?:Записывать\s*=\s*Истина|Очистить\s*\(\s*\))\s*;$", RO);
    private static readonly Regex MoveAddRx = new($@"Движения\s*\.\s*(?<r>{Id})\s*\.\s*(?<how>Добавить|ДобавитьПриход|ДобавитьРасход)\s*\(\s*\)", RO);
    private static readonly Regex LoopRx = new($@"^Для\s+Каждого\s+(?<s>{Id})\s+Из\b", RO);

    /// <summary>Posting of a document: the loop over the rows, a new record, then its fields from the register's metadata.</summary>
    private static bool Movements(Context c, string v, bool fresh, Adder add)
    {
        var owner = c.Model.Owner?.Kind == "Object" ? c.Model.Owner : null;
        var on = MoveSetRx.Match(c.Last.Code);
        if (on.Success)
        {
            string r = on.Groups["r"].Value;
            if (c.Has("Движения", $@"{r}\s*\.\s*Добавить\w*")) return true;
            var tables = owner?.Object?.TabularSections;
            string body = $"Для Каждого {(tables is { Count: > 0 } ? "ТекСтрока" + tables[0].Name + " Из " + tables[0].Name : "ТекСтрока Из $0")} Цикл\n\t";
            add("цикл по строкам документа", tables is { Count: 1 } ? .65 : .4, "движения делают по строкам табличной части",
                tables is { Count: > 0 } ? body + $"{c.Free("Движение")} = Движения.{r}.Добавить();$0\nКонецЦикла;" : body + "\nКонецЦикла;");
            return true;
        }
        var loop = LoopRx.Match(c.Last.Code);
        if (loop.Success)
        {
            var regs = c.Before.Select(s => MoveSetRx.Match(s.Code)).Where(m => m.Success).Select(m => m.Groups["r"].Value)
                .Where(r => !c.Has("Движения", $@"{r}\s*\.\s*Добавить\w*")).ToList();
            if (regs.Count == 0) return false;
            add("новое движение", .65, "набор включён для записи, но движений ещё нет", $"{c.Free("Движение")} = Движения.{regs[0]}.Добавить();");
            return true;
        }
        if (v.Length == 0) return false;
        var birth = c.Before.Select(s => AssignRx.Match(s.Code)).LastOrDefault(a => a.Success && a.Groups["v"].Value.Equals(v, StringComparison.OrdinalIgnoreCase));
        var made = birth == null ? Match.Empty : MoveAddRx.Match(birth.Groups["r"].Value);
        if (!made.Success || !TypeRegistry.TryGet(c.TypeOf(v), out var record)) return false;

        // Движения.X.Добавить() in the module of a document, or Док.Движения.X.Добавить() anywhere
        string path = birth!.Groups["r"].Value.Trim();
        bool ofThis = owner?.Object?.Kind == MdKind.Document && path.StartsWith("Движения", StringComparison.OrdinalIgnoreCase);
        string other = Regex.Match(path, $@"^(?<d>{Id})\s*\.\s*Движения\s*\.", RO).Groups["d"].Value;
        if (other.Equals("ЭтотОбъект", StringComparison.OrdinalIgnoreCase)) other = "";
        // only the fields set after this record was created: the same variable may be used for several records
        int from = c.Before.FindLastIndex(s => AssignRx.Match(s.Code) is { Success: true } a && a.Groups["v"].Value.Equals(v, StringComparison.OrdinalIgnoreCase));
        var done = c.Before.Skip(from).Concat(c.After).Select(s => MemberRx.Match(s.Code))
            .Where(x => x.Success && x.Groups["op"].Value == "=" && x.Groups["v"].Value.Equals(v, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Groups["m"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        done.UnionWith(new[] { "Регистратор", "НомерСтроки", "Активность" });
        string? row = c.Open().Select(s => LoopRx.Match(s.Code)).LastOrDefault(x => x.Success)?.Groups["s"].Value;
        TypeDef? rowType = row != null && TypeRegistry.TryGet(c.TypeOf(row), out var rt) ? rt : null;
        // the order of the standard 1C constructor of movements: the kind first
        foreach (var field in record.Members.Values.Where(f => !f.IsMethod && !done.Contains(f.Name)).OrderByDescending(f => f.Name == "ВидДвижения"))
        {
            if (field.Name == "ВидДвижения")
            {
                if (made.Groups["how"].Value.Length > "Добавить".Length) continue;
                add("вид движения", .75, "у движения не указан вид", $"{v}.ВидДвижения = ВидДвиженияНакопления.$0;");
            }
            else if (field.Name == "Период") add("период движения", ofThis ? .8 : .6, "у движения не заполнен период",
                $"{v}.Период = {(ofThis ? "Дата" : other.Length > 0 ? other + ".Дата" : "$0")};");
            else if (rowType?.Members.TryGetValue(field.Name, out var same) == true && !same.IsMethod)
                add("поле движения", .8, "такая же колонка есть в строке документа", $"{v}.{field.Name} = {row}.{field.Name};");
            else if (ofThis && owner!.Object!.Attributes.Any(a => a.Name.Equals(field.Name, StringComparison.OrdinalIgnoreCase)))
                add("реквизит в движение", .75, "такой же реквизит есть у документа", $"{v}.{field.Name} = {field.Name};");
            else add("пустое поле движения", .55, "поле движения не заполнено", $"{v}.{field.Name} = $0;");
            return true;
        }
        return false;
    }

    private static void Object(Context c, string v, bool fresh, Adder add)
    {
        var birth = c.Before.Select(s => AssignRx.Match(s.Code)).LastOrDefault(a => a.Success && a.Groups["v"].Value.Equals(v, StringComparison.OrdinalIgnoreCase));
        if (birth == null) return;
        string how = Regex.Match(birth.Groups["r"].Value, @"\.\s*(СоздатьЭлемент|СоздатьГруппу|СоздатьДокумент|СоздатьМенеджерЗаписи|ПолучитьОбъект)\s*\(\s*\)$", RO).Groups[1].Value.ToUpperInvariant();
        if (how.Length == 0 || c.Has(v, "Записать")) return;
        if (fresh)
        {
            if (how is "СОЗДАТЬЭЛЕМЕНТ" or "СОЗДАТЬГРУППУ" && !c.Has(v, "Наименование")) add("наименование", .6, "у нового элемента нет наименования", $"{v}.Наименование = $0;");
            if (how == "СОЗДАТЬДОКУМЕНТ" && !c.Has(v, "Дата")) add("дата документа", .65, "у нового документа нет даты", $"{v}.Дата = ТекущаяДатаСеанса();");
        }
        else add("записать", .4, "объект изменён, но не записан", $"{v}.Записать();");
    }

    private static void Return(Context c, string v, Adder add)
    {
        if (!c.Method.IsFunction || c.After.Any(s => !IntentStats.FirstWord(s.Code).StartsWith("Конец", StringComparison.OrdinalIgnoreCase)) || c.Open().Count > 0) return;
        if (c.Before.Any(s => IntentStats.FirstWord(s.Code).ToUpperInvariant() is "ВОЗВРАТ" or "RETURN" && s.Line == c.Last.Line)) return;
        var named = c.Before.Select(s => AssignRx.Match(s.Code)).Where(a => a.Success).Select(a => a.Groups["v"].Value).ToList();
        if (named.Count == 0) return;
        string? result = named.FirstOrDefault(n => n.StartsWith("Результат", StringComparison.OrdinalIgnoreCase) && c.TypeOf(n) != "РезультатЗапроса");
        string value = result ?? named[^1];
        bool ended = IntentStats.FirstWord(c.Last.Code).StartsWith("Конец", StringComparison.OrdinalIgnoreCase);
        add("возврат", result != null && ended ? .7 : result != null ? .4 : .2, "функция должна вернуть значение", $"Возврат {value};");
    }
}
