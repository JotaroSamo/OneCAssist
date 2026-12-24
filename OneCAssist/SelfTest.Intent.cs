using System;
using System.IO;
using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    /// <summary>What is guessed at | (an empty line of the method).</summary>
    private static (string code, string body, double p)[] Guess(string text, CompletionEngine? engine = null)
    {
        int at = text.IndexOf('|');
        // query texts contain '|' too: the caret is the one alone on its line
        while (at >= 0 && !(at + 1 < text.Length && text[at + 1] == '\n' && text[(text.LastIndexOf('\n', at) + 1)..at].Trim().Length == 0)) at = text.IndexOf('|', at + 1);
        string before = text[..at];
        engine ??= new CompletionEngine();
        engine.SetModel(new ModuleModel(text.Remove(at, 1)));
        bool start = before.Length < 400;
        return engine.PredictStatement(start ? before : before[^400..], start)
            .Select(s => (s.Candidate.Text, s.Candidate.Snippet!.Body, (s.Score - 200) / 100.0)).ToArray();
    }

    private static void IntentChecks()
    {
        void First(string name, string body, string expected, bool sure = true)
        {
            var g = Guess("Процедура Тест(Номенклатура, ДатаДокумента) Экспорт\n" + body + "\n\t|\nКонецПроцедуры\n");
            Check(g.Length > 0 && g[0].body.Replace("$0", "").StartsWith(expected, StringComparison.Ordinal) && g[0].p >= IntentPredictor.Sure == sure,
                $"предсказание: {name}{(g.Length > 0 ? $" ({g[0].code}, {g[0].p:0.00})" : " (пусто)")}");
        }
        const string query = "\tЗапрос = Новый Запрос(\"ВЫБРАТЬ Т.Ссылка ИЗ Справочник.Товары КАК Т ГДЕ Т.Ссылка = &Номенклатура И Т.Код = &Код\");";
        First("текст нового запроса", "\tЗапрос = Новый Запрос;", "Запрос.Текст =");
        First("параметры из текста запроса", query, "Запрос.УстановитьПараметр(\"Номенклатура\", Номенклатура);\nЗапрос.УстановитьПараметр(\"Код\", );");
        First("параметры многострочного текста", "\tЗапрос = Новый Запрос;\n\tЗапрос.Текст =\n\t\t\"ВЫБРАТЬ 1\n\t\t|ГДЕ &ДатаДокумента > 1\";", "Запрос.УстановитьПараметр(\"ДатаДокумента\", ДатаДокумента);");
        First("запрос готов", query + "\n\tЗапрос.УстановитьПараметр(\"Номенклатура\", Номенклатура);\n\tЗапрос.УстановитьПараметр(\"Код\", 1);",
            "Выборка = Запрос.Выполнить().Выбрать();\nПока Выборка.Следующий() Цикл");
        First("обход выборки", query + "\n\tВыборка = Запрос.Выполнить().Выбрать();", "Пока Выборка.Следующий() Цикл");
        First("структура из параметров", "\tОтбор = Новый Структура;", "Отбор.Вставить(\"Номенклатура\", Номенклатура);");
        First("следующий ключ структуры", "\tОтбор = Новый Структура;\n\tОтбор.Вставить(\"Номенклатура\", Номенклатура);", "Отбор.Вставить(\"ДатаДокумента\", ДатаДокумента);");
        First("колонки таблицы", "\tТаблица = Новый ТаблицаЗначений;", "Таблица.Колонки.Добавить(\"\");");
        First("транзакция", "\tНачатьТранзакцию();", "Попытка\n\t\n\tЗафиксироватьТранзакцию();");
        First("сообщение", "\tСообщение = Новый СообщениеПользователю;\n\tСообщение.Текст = \"А\";", "Сообщение.Сообщить();");
        const string rows = "\tТ = Новый ТаблицаЗначений;\n\tТ.Колонки.Добавить(\"Товар\");\n\tТ.Колонки.Добавить(\"Цена\");\n\tДля Каждого Строка Из Номенклатура Цикл\n\t\tНовая = Т.Добавить();";
        var row = Guess("Процедура Т(Номенклатура)\n" + rows + "\n\t\t|\n\tКонецЦикла;\nКонецПроцедуры");
        Check(row.Length > 0 && row[0].code == "ЗаполнитьЗначенияСвойств(Новая, Строка);", "предсказание: строка заполняется из цикла");
        row = Guess("Процедура Т(Номенклатура)\n" + rows + "\n\t\tНовая.Товар = Строка.Товар;\n\t\t|\n\tКонецЦикла;\nКонецПроцедуры");
        Check(row.Length > 0 && row[0].code == "Новая.Цена = Строка.Цена;", "предсказание: следующая колонка строки");
        var ret = Guess("Функция Т()\n\tРезультат = Новый Массив;\n\tДля Сч = 1 По 3 Цикл\n\t\tРезультат.Добавить(Сч);\n\tКонецЦикла;\n\t|\nКонецФункции");
        Check(ret.Length > 0 && ret[0].code == "Возврат Результат;", "предсказание: возврат результата функции");

        // nothing where a guess would be wrong
        Check(Guess("Процедура Т()\n\tВыборка = Запрос.Выбрать();\n\tСообщить(\"а\"\n\t|\n\t);\nКонецПроцедуры").Length == 0, "предсказание: внутри выражения молчит");
        Check(!Guess("Процедура Т()\n\tЗапрос = Новый Запрос;\n\t|\n\tЗапрос.Текст = \"ВЫБРАТЬ 1\";\nКонецПроцедуры").Any(g => g.code.StartsWith("Запрос.Текст")), "предсказание: сделанное ниже не повторяется");
        Check(Guess("А = 1;\n|\n").Length == 0, "предсказание: вне метода молчит");
        foreach (var broken in new[] { "Процедура Т(\n\t|\n", "Функция Т(А)\n\tЕсли А Тогда\n\t|\n", "Процедура Т()\n\tА = \"не закрыта;\n\t|\nКонецПроцедуры" }) Guess(broken);
        Check(true, "предсказание: недописанный код не роняет разбор");

        // habits: the same sequence with other variable names
        string habit = string.Concat(Enumerable.Range(1, 4).Select(i =>
            $"Процедура П{i}()\n\tФайл{i} = Новый Файл(\"п\");\n\tПроверитьФайл(Файл{i}, Истина);\nКонецПроцедуры\n\n"))
            + "Процедура ПроверитьФайл(Ф, Б, В)\nКонецПроцедуры\n\n";
        var learned = Guess(habit + "Процедура Новая()\n\tМой = Новый Файл(\"другой\");\n\t|\nКонецПроцедуры\n");
        Check(learned.Length > 0 && learned[0].code == "ПроверитьФайл(Мой, Истина);" && learned[0].p > .6, "предсказание: привычка модуля с другими именами");
        var other = Guess(habit.Replace("ПроверитьФайл(Файл", "ПроверитьФайл(Чужая, Файл") + "Процедура Новая()\n\tМой = Новый Файл(\"другой\");\n\t|\nКонецПроцедуры\n");
        Check(!other.Any(g => g.code.Contains("Файл1")), "предсказание: чужие переменные не подставляются");

        string folder = Directory.CreateTempSubdirectory("onecassist").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "Module.bsl"), habit + habit.Replace("ПроверитьФайл(Файл", "Сообщить(Файл").Replace(", Истина);", ".ПолноеИмя);"));
            var engine = new CompletionEngine();
            engine.Intents.Config = IntentStats.FromFolder(folder, () => false);
            const string mine = "Процедура Новая()\n\tМой = Новый Файл(\"другой\");\n\t|\nКонецПроцедуры\n";
            var g = Guess(mine, engine);
            Check(g.Length > 0 && g[0].code == "Сообщить(Мой.ПолноеИмя);", "предсказание: привычки из выгрузки");
            Check(!g.Any(x => x.code.Contains("ПроверитьФайл")), "предсказание: процедура другого модуля не предлагается");
            string id = engine.PredictStatement("Процедура Новая()\n\tМой = Новый Файл(\"другой\");\n\t", true)[0].Candidate.IntentId!;
            for (int i = 0; i < 12; i++) engine.Intents.Ignored(id);
            double less = Guess(mine, engine)[0].p;
            for (int i = 0; i < 40; i++) engine.Intents.Taken(id);
            Check(less < g[0].p && Guess(mine, engine)[0].p > less, "предсказание: ответы пользователя меняют вероятность");
        }
        finally { Directory.Delete(folder, true); }

        // a jump or a return only where it compiles
        string jumps = string.Concat(Enumerable.Range(1, 4).Select(i => $"Функция Ф{i}(М)\n\tДля Каждого Э Из М Цикл\n\t\tНайдено = Истина;\n\t\tПрервать;\n\tКонецЦикла;\n\tИтог = 1;\n\tВозврат Итог;\nКонецФункции\n\n"));
        Check(!Guess(jumps + "Процедура Н()\n\tНайдено = Истина;\n\t|\nКонецПроцедуры").Any(x => x.code == "Прервать;"), "предсказание: Прервать вне цикла не предлагается");
        Check(Guess(jumps + "Процедура Н(М)\n\tПока Истина Цикл\n\t\tНайдено = Истина;\n\t\t|\n\tКонецЦикла;\nКонецПроцедуры").Any(x => x.code == "Прервать;"), "предсказание: Прервать в цикле");
        Check(!Guess(jumps + "Процедура Н()\n\tИтог = 1;\n\t|\nКонецПроцедуры").Any(x => x.code.StartsWith("Возврат")), "предсказание: возврат значения из процедуры не предлагается");
        string inline = string.Concat(Enumerable.Range(1, 4).Select(i => $"Процедура И{i}(А)\n\tБ = А;\n\tЕсли Б Тогда Возврат; КонецЕсли;\nКонецПроцедуры\n\n"));
        var closed = Guess(inline + "Процедура Н(А)\n\tБ = А;\n\t|\nКонецПроцедуры");
        Check(closed.Length > 0 && closed.All(x => !x.body.Contains("Тогда") || x.body.EndsWith("КонецЕсли;")), "предсказание: блок в одной строке не теряет конец");

        // the same thing is already written below, or belongs to another query
        Check(Guess("Процедура Т()\n\tС = Новый СообщениеПользователю;\n\t|\n\tС.Текст = \"А\";\n\tС.Сообщить();\nКонецПроцедуры").Length == 0, "предсказание: текст сообщения ниже");
        Check(Guess("Процедура Т()\n\tТЗ = Новый ТаблицаЗначений;\n\t|\n\tТЗ.Колонки.Добавить(\"А\");\nКонецПроцедуры").Length == 0, "предсказание: колонки ниже");
        var two = Guess("Процедура Т(Дата1)\n\tЗапросОст = Новый Запрос(\"ВЫБРАТЬ &Дата1\");\n\tЗапросОст.УстановитьПараметр(\"Дата1\", Дата1);\n\tЗапрос = Новый Запрос(\"ВЫБРАТЬ &Дата1\");\n\t|\nКонецПроцедуры");
        Check(two.Length > 0 && two[0].code.StartsWith("Запрос.УстановитьПараметр(\"Дата1\""), "предсказание: параметр другого запроса не считается");
        Check(!Guess("Процедура Т()\n\tЗапрос = Новый Запрос(\"ВЫБРАТЬ 1 ГДЕ &Отбор\");\n\tЗапрос.Текст = СтрЗаменить(Запрос.Текст, \"&Отбор\", \"ИСТИНА\");\n\t|\nКонецПроцедуры").Any(x => x.code.Contains("УстановитьПараметр")), "предсказание: метка СтрЗаменить не параметр");
        var search = Guess("Процедура Т(Код)\n\tТЗ = Новый ТаблицаЗначений;\n\tТЗ.Колонки.Добавить(\"Код\");\n\tСтр = ТЗ.Найти(Код);\n\t|\nКонецПроцедуры");
        Check(search.Length > 0 && search[0].code.StartsWith("Если Стр <> Неопределено Тогда"), "предсказание: результат Найти проверяют");

        var list = new CompletionEngine();
        const string head = "Процедура Т(Код)\n\tОтбор = Новый Структура;\n\t";
        list.SetModel(new ModuleModel(head + "\nКонецПроцедуры"));
        Expect(list, head, "Отб", "Отбор.Вставить(\"Код\", Код);");
        list.PredictNext = false;
        NotExpect(list, head, "Отб", "Отбор.Вставить(\"Код\", Код);");

        var lone = Diagnostics.Check(new ModuleModel("Процедура Т()\n\tА = Новый Структура;   выф\n\tА.Вставить(\"К\", 1);\nКонецПроцедуры"), null);
        Check(lone.Any(p => p.Message == "Незаконченный оператор «выф»" && p.Fix == null) && !lone.Any(p => p.Message.Contains("Пропущена")), "одинокое слово: оператор не закончен, а не «нет ;»");
        lone = Diagnostics.Check(new ModuleModel("Процедура Т()\n\tА = 1\n\tБ = А;\nКонецПроцедуры"), null);
        Check(lone.Any(p => p.Message.Contains("Пропущена «;»")), "пропущенная ; по-прежнему находится");
    }

    /// <summary>Posting typed by Enter and Tab only: every guess is taken, in the module of the sample document.</summary>
    private static void IntentMovementChecks(CompletionEngine e, string dump)
    {
        string module = File.ReadAllText(Path.Combine(dump, "Documents", "ЗаказКлиента", "Ext", "ObjectModule.bsl")).Replace("\r\n", "\n");
        int from = module.IndexOf("\tДля Каждого", StringComparison.Ordinal), to = module.IndexOf("КонецПроцедуры", StringComparison.Ordinal);
        string head = module[..from], tail = "\n" + module[to..];
        string[] steps =
        {
            "Для Каждого ТекСтрокаТовары Из Товары Цикл", "Движение.ВидДвижения = ВидДвиженияНакопления.", "Движение.Период = Дата;",
            "Движение.Номенклатура = ТекСтрокаТовары.Номенклатура;", "Движение.Количество = ТекСтрокаТовары.Количество;",
        };
        string typed = "", end = "";
        foreach (string step in steps)
        {
            var g = Guess(head + typed + "\t|\n" + end + tail, e);
            bool ok = g.Length > 0 && g[0].code.TrimEnd('…', ' ').StartsWith(step, StringComparison.Ordinal) && g[0].p >= IntentPredictor.Sure;
            Check(ok, $"предсказание проведения: {step}{(g.Length > 0 ? $" ({g[0].code}, {g[0].p:0.00})" : " (пусто)")}");
            if (!ok) return;
            if (typed.Length == 0) { typed = "\tДля Каждого ТекСтрокаТовары Из Товары Цикл\n\t\tДвижение = Движения.ОстаткиТоваров.Добавить();\n\t"; end = "\tКонецЦикла;\n"; }
            else typed += "\t" + g[0].body.Replace("$0", step.EndsWith('.') ? "Расход" : "") + "\n\t";
        }
        Check(!Guess(head + typed + "\t|\n" + end + tail, e).Any(x => x.code.StartsWith("Движение.") && x.p >= IntentPredictor.Sure), "предсказание проведения: все поля заполнены");
    }
}
