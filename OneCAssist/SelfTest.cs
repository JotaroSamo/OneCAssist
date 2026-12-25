using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

/// <summary>Engine checks without 1C: `OneCAssist --selftest`. Exit code = number of failures.</summary>
internal static partial class SelfTest
{
    internal const string Module = @"
Перем КэшНастроек Экспорт; // кэш на сеанс

&НаКлиенте
Процедура ТоварыКоличествоПриИзменении(Элемент)
	Элементы.Товары.ТекущиеДанные.Сумма = Элементы.Товары.ТекущиеДанные.Количество * Элементы.Товары.ТекущиеДанные.Цена;
КонецПроцедуры

// Заполняет табличную часть по заказу.
//
// Параметры:
//   ДокументОбъект - ДокументОбъект.Заказ - заполняемый документ
//   Отбор - Структура - отбор строк
//
&НаСервере
Процедура ЗаполнитьТовары(ДокументОбъект, Знач Отбор = Неопределено) Экспорт
	Запрос = Новый Запрос;
	Запрос.Текст = ""ВЫБРАТЬ
	|	Товары.Номенклатура КАК Номенклатура,
	|	Товары.Количество
	|ИЗ
	|	Документ.Заказ.Товары КАК Товары"";
	Выборка = Запрос.Выполнить().Выбрать();
	Параметры = Новый Структура(""Склад, Организация"", Неопределено);
	Параметры.Вставить(""Валюта"");
	Таблица = Новый ТаблицаЗначений;
	Таблица.Колонки.Добавить(""Артикул"");
	Для Каждого СтрокаТЧ Из ДокументОбъект.Товары Цикл
		СтрокаТЧ.Сумма = 0;
	КонецЦикла;
	Для Индекс = 0 По 10 Цикл
	КонецЦикла;
	// СуммаКомментарий
КонецПроцедуры

&НаСервере
Функция ДругаяФункция()
	ЧужаяПеременная = 1;
	Возврат ЧужаяПеременная;
КонецФункции
";

    private static int _fail;

    public static int Run()
    {
        var model = new ModuleModel(Module);
        var e = new CompletionEngine();
        e.SetModel(model);

        // caret inside ЗаполнитьТовары, just before "// СуммаКомментарий"
        string bodyStart = Module[..Module.IndexOf("\t// СуммаКомментарий", StringComparison.Ordinal)];

        Expect(e, bodyStart, "сооб", "Сообщить");
        Expect(e, bodyStart, "soob", "Сообщить");
        Expect(e, bodyStart, "Cjj", "Сообщить");
        Expect(e, bodyStart, "зз", "ЗначениеЗаполнено");
        Expect(e, bodyStart, "Зап", "Запрос");                       // local first
        Expect(e, bodyStart, "Отб", "Отбор");                         // parameter
        Expect(e, bodyStart, "СтрокаТ", "СтрокаТЧ");                  // loop variable
        Expect(e, bodyStart, "Кэш", "КэшНастроек");                   // module variable
        Expect(e, bodyStart, "ЗаполнитьТ", "ЗаполнитьТовары");        // module method
        NotExpect(e, bodyStart, "Чуж", "ЧужаяПеременная");            // local of another method
        NotExpect(e, bodyStart, "СуммаК", "СуммаКомментарий");        // comment text
        Expect(e, bodyStart, "Выборка.След", "Следующий");
        NotExpect(e, bodyStart, "Выборка.Тов", "Товары");               // table alias is not a field
        Expect(e, bodyStart, "Параметры.", "Вставить");                   // used method ranks first, as a method                // type inference through chain
        Expect(e, bodyStart, "Выборка.Ном", "Номенклатура");          // query field
        Expect(e, bodyStart, "Параметры.", "Склад");                  // structure keys from constructor
        Expect(e, bodyStart, "Параметры.Ва", "Валюта");               // ...and from Вставить
        Expect(e, bodyStart, "Параметры.Вст", "Вставить");            // Структура methods
        Expect(e, bodyStart, "Таблица.Св", "Свернуть");
        Expect(e, bodyStart, "Таблица.Добавить().Арт", "Артикул");    // row columns
        Expect(e, bodyStart, "Элементы.Товары.ТекущиеДанные.", "Количество"); // seen after the same chain
        Expect(e, bodyStart, "СтрокаТЧ.", "Сумма");
        Expect(e, bodyStart, "Новый ТаблицаЗ", "ТаблицаЗначений");
        Expect(e, bodyStart, "&НаСерв", "НаСервере");
        Expect(e, bodyStart, "#Обл", "Область");

        var doc = First(e, bodyStart, "Отб")?.Doc;
        Check(doc?.Body.Contains("Структура") == true, $"doc параметра из комментария: '{doc?.Body}'");
        doc = First(e, bodyStart, "СтрНай")?.Doc;
        Check(doc?.HeaderText.StartsWith("СтрНайти(") == true, $"doc функции: '{doc?.HeaderText}'");
        doc = First(e, bodyStart, "СтрокаТ")?.Doc;
        Check(doc?.Subtitle.StartsWith("Переменная цикла") == true, $"doc цикла: '{doc?.Subtitle}'");

        // parameter info
        var sig = e.Signature(Tail(bodyStart + "Поз = СтрНайти(Запрос.Текст, "), false);
        Check(sig?.Sig.Name == "СтрНайти" && sig.Active == 1, $"подсказка параметров СтрНайти, параметр 2: {sig?.Sig.Name}#{sig?.Active}");
        sig = e.Signature(Tail(bodyStart + "ЗаполнитьТовары(Объект, "), false);
        Check(sig?.Sig.Name == "ЗаполнитьТовары" && sig.ActiveDoc?.Contains("Структура") == true, $"подсказка параметров метода модуля: {sig?.ActiveDoc}");
        sig = e.Signature(Tail(bodyStart + "С = Новый Структура("), false);
        Check(sig?.Sig.Prefix == "Новый " && sig.Active == 0, "подсказка параметров конструктора");
        Check(e.Signature(Tail(bodyStart + "СтрНайти(А, Б)"), false) == null, "после ) подсказки нет");

        // half-typed code must not break the model below the caret
        RobustCase("незакрытая строка", @"
Процедура А()
	Текст = ""незакрыт
КонецПроцедуры

Процедура Б()
	ЛокальнаяБ = 1;
	// КАРЕТКА
КонецПроцедуры", "Лок", "ЛокальнаяБ");
        RobustCase("метод без КонецПроцедуры", @"
Процедура Новая()
	Моя = 1;

Процедура А()
	ЛокальнаяА = 1;
	// КАРЕТКА
КонецПроцедуры", "Лок", "ЛокальнаяА");
        RobustCase("заголовок с незакрытой скобкой", @"
Процедура Новая(Пар

Процедура А()
	ЛокальнаяА = 1;
	// КАРЕТКА
КонецПроцедуры", "Лок", "ЛокальнаяА");
        var m2 = new ModuleModel("Процедура Новая()\n\tМоя = 1;\n\nПроцедура А()\n\tЧужая = 1;\nКонецПроцедуры");
        Check(m2.Methods.Count == 2 && !m2.Methods[0].Vars.ContainsKey("Чужая"), "метод без конца не забирает переменные следующего");

        Check(CodeContext.Parse("\tА = \"текст Соо").InStringOrComment, "в строке");
        Check(!CodeContext.Parse("\t|ИЗ Т\"; Запрос.Вып").InStringOrComment, "после закрытия многострочной строки — код");
        Check(CodeContext.Parse("\t// Соо").InStringOrComment, "в комментарии");

        SnippetAndQueryChecks();
        FormatterChecks();
        NavigationChecks();
        WorkspaceChecks();
        RenameChecks();
        SyntaxChecks();
        LiveChecks();
        SemanticDiagnosticsChecks();
        SafetyChecks();
        Diag14Checks();
        PanelChecks();
        AwaitChecks(); IntentChecks();
        Nav14Checks();
        Infer16Checks();
        Live16Checks();
        Search17Checks();
        Typing17Checks();
        Hints17Checks();
        Edits18Checks();
        Extraction19Checks();
        Navigation20Checks();
        Quality18Checks();
        CorpusChecks();
        Settings18Checks();
        Join18Checks();
        Check(Assistant.StableTag("v1.8.0") == new Version(1, 8, 0) && Assistant.StableTag("v1.8.1-beta") == null &&
            Assistant.StableTag("v1.2") == null, "обновления: стабильный тег");
        var arg = new SignatureInfo { Sig = new SigParts { Params = SigParts.ParseParams("Знач Путь, [Код = 0]") } };
        Check(UI.ParameterForm.Label(arg, "\nА") == "Путь" && UI.ParameterForm.Label(arg, "текст") == null,
            "параметр у каретки: свободная область строки");
        arg.Active = 1;
        Check(UI.ParameterForm.Label(arg, "") == "Код", "параметр у каретки: значение по умолчанию");
        Check(UI.ParameterForm.Label(arg, ");\r\n") == "Код" && UI.ParameterForm.Label(arg, ") + Х") == null,
            "параметр у каретки: подпись за закрывающей скобкой");
        Types14Checks();
        Check(ModuleDoc.Example("Описание\nПример: Тест();\nВозвращаемое значение: Число") == "Тест();" &&
              ModuleDoc.Returns("Возвращаемое значение: Число\nПример: Тест();") == "Число", "карточка метода: отдельный пример");
        DiagnosticsChecks();
        EditingChecks();
        DirectiveChecks();
        MetadataChecks();

        Console.WriteLine(_fail == 0 ? "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : $"ПРОВАЛЕНО: {_fail}");
        return _fail;
    }

    private const string Plain = "Процедура Тест()\n\tА = 1;\n\t// КАРЕТКА\nКонецПроцедуры\n";

    private static string Caret(string module) => module[..module.IndexOf("\t// КАРЕТКА", StringComparison.Ordinal)] + "\t";

    private static void SnippetAndQueryChecks()
    {
        var e = new CompletionEngine();
        e.SetModel(new ModuleModel(Plain));
        string b = Caret(Plain);
        Expect(e, b, "Есл", "Если…");
        Expect(e, b, "Попыт", "Попытка…");
        NotExpect(e, b, "Б = Есл", "Если…");                  // templates only at statement start
        NotExpect(e, b, "И = 2 +\n\t\tЕсл", "Если…");          // continuation of an expression
        NotExpect(e, b, "Ф(А,\n\t\tЕсл", "Если…");
        Expect(e, b, "Если А Тогда\n\t\tЕсл", "Если…");
        Expect(e, b, "// комментарий\n\n\tЕсл", "Если…");       // comments and empty lines are skipped
        Expect(e, "&НаСервере\nПроцедура П()\n\t", "Есл", "Если…");
        var lines = Snippets.Lines(Snippets.All.First(x => x.Name == "Если…").Body);
        Check(lines.Count == 3 && lines[0].caret == 5 && lines[1].indent == 1 && lines[2].text == "КонецЕсли;", "разбор шаблона Если");
        Check(Snippets.All.All(x => x.Body.Split("$0").Length == 2), "у каждого шаблона ровно один $0");
        var user = Snippets.ParseUser(Snippets.UserFileSample + "\n== Мой | Описание\nЕсли А Тогда\n    Б = 1;\nКонецЕсли;\n\n== Пустой\n\n== Два$ | x\nА = $0;\nБ = $0;\n== Обл\n#Область $0\n#КонецОбласти\n");
        Check(user.Count == 5 && user[4].Body == "#Область $0\n#КонецОбласти" && user[2].Name == "Мой" && user[2].Body == "Если А Тогда\n\tБ = 1;\nКонецЕсли;$0" && user[3].Body == "А = $0;\nБ = ;"
              && user.All(x => x.Body.Split("$0").Length == 2), "разбор своих шаблонов: " + string.Join(" | ", user.Select(x => x.Name + "=" + x.Body)));
        e.SetUserSnippets(user);
        Expect(e, b, "Мо", "Мой");
        Expect(e, b, "МенеджерЗ", "МенеджерЗаписи…");
        e.SetUserSnippets(Array.Empty<Snippets.Snippet>());
        NotExpect(e, b, "Мо", "Мой");

        // query text without metadata
        string q = b + "Запрос.Текст = \"ВЫБРАТЬ\n\t|\tТ.Количество,\n\t|\tТ.Цена\n\t|ИЗ\n\t|\tРегистрНакопления.Х КАК Т\n\t|";
        Expect(e, q, "ЛЕВ", "ЛЕВОЕ СОЕДИНЕНИЕ");
        Expect(e, q, "ГДЕ Т.", "Количество");                   // fields already used after the alias
        Expect(e, q, "ГДЕ ЕстьN", "ЕСТЬNULL");
        Expect(e, q, "СГР", "СГРУППИРОВАТЬ ПО");
        // multi-word keywords: the words already typed are not inserted again
        var lj = Find(e, q, "ЛЕВОЕ СОЕ", "ЛЕВОЕ СОЕДИНЕНИЕ");
        Check(lj?.Candidate.Insert == "СОЕДИНЕНИЕ", $"'ЛЕВОЕ СОЕ' вставляет только хвост: '{lj?.Candidate.Insert}'");
        Check(Find(e, q, "ЛЕВ", "ЛЕВОЕ СОЕДИНЕНИЕ")?.Candidate.Insert == null, "'ЛЕВ' вставляет ключевое слово целиком");
        Check(Find(e, q, "СГРУППИРОВАТЬ П", "СГРУППИРОВАТЬ ПО")?.Candidate.Insert == "ПО", "'СГРУППИРОВАТЬ П' вставляет ПО");
        NotExpect(e, q, "ЛЕВОЕ СОЕ", "ПОЛНОЕ СОЕДИНЕНИЕ");
        NotExpect(e, q, "СОЕ", "ЛЕВОЕ СОЕДИНЕНИЕ");               // the middle of a phrase is not a prefix
        NotExpect(e, q, "// ГДЕ Т.", "Количество");                // the caret is in a query comment
        var al = QueryCompletion.Aliases("ВЫБРАТЬ Т.Артикул КАК Арт, ВЫРАЗИТЬ(Т.Х КАК Справочник.Y) КАК Z ИЗ Справочник.Номенклатура КАК Т");
        Check(al.Count == 1 && al.GetValueOrDefault("Т") == "Справочник.Номенклатура", "псевдонимы полей не считаются псевдонимами таблиц: " + string.Join(",", al.Keys));
        al = QueryCompletion.Aliases("ВЫБРАТЬ 1 ПОМЕСТИТЬ ВТ2; ВЫБРАТЬ А.Поле КАК П, Б.Поле ИЗ ВТ1 КАК А, ВТ2 КАК Б");
        Check(al.GetValueOrDefault("А") == "ВТ1" && al.GetValueOrDefault("Б") == "ВТ2" && !al.ContainsKey("П"), "временные таблицы через запятую: " + string.Join(",", al.Keys));
        NotExpect(e, b, "А = \"просто текст Сооб", "Сообщить");  // ordinary strings: nothing
        Check(QueryCompletion.Extract("А = \"просто текст") == null, "обычная строка — не запрос");
        Check(QueryCompletion.Extract("Т = \"ВЫБРАТЬ\n|\tПоле\n|ИЗ") != null, "многострочный запрос распознан");
    }

    private static void Same(string actual, string expected, string what)
    {
        bool ok = actual == expected;
        if (!ok) _fail++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
        if (!ok)
        {
            var a = actual.Split('\n'); var b = expected.Split('\n');
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                string x = i < a.Length ? a[i] : "<нет>", y = i < b.Length ? b[i] : "<нет>";
                if (x != y) Console.WriteLine($"     стр. {i + 1}: получено «{x.Replace("\t", "→")}», ожидалось «{y.Replace("\t", "→")}»");
            }
        }
    }

    private static void FormatterChecks()
    {
        Same(Formatter.Format(
            "процедура Тест(а,б)\nесли а=1 тогда\nсообщить(\"x\" ,1);\n   иначеесли б<>-2 тогда\nДля каждого Стр из Т цикл\n" +
            "Стр.Сумма=Стр.Цена*Стр.Количество;\nконеццикла;\nиначе\nЗапрос.Текст = \"ВЫБРАТЬ\n|  Поле  \n|ИЗ Т\";\nконецесли;\n\n\n" +
            "возврат;   \nКонецПроцедуры"),
            "Процедура Тест(а, б)\n\tЕсли а = 1 Тогда\n\t\tСообщить(\"x\", 1);\n\tИначеЕсли б <> -2 Тогда\n\t\tДля Каждого Стр Из Т Цикл\n" +
            "\t\t\tСтр.Сумма = Стр.Цена * Стр.Количество;\n\t\tКонецЦикла;\n\tИначе\n\t\tЗапрос.Текст = \"ВЫБРАТЬ\n\t\t|  Поле  \n\t\t|ИЗ Т\";\n" +
            "\tКонецЕсли;\n\n\tВозврат;\nКонецПроцедуры",
            "форматирование: отступы, пробелы, регистр, строки запроса, пустые строки");
        Same(Formatter.Format(
            "Функция Ф(Знач А,\n          Б = 0) Экспорт\nРезультат = А +\nБ;\nЕсли А > 0\nи Б > 0 Тогда\nВозврат -А;\nКонецЕсли;\nВозврат Результат\nКонецФункции"),
            "Функция Ф(Знач А,\n\t\t  Б = 0) Экспорт\n\tРезультат = А +\n\t\tБ;\n\tЕсли А > 0\n\t\tИ Б > 0 Тогда\n\t\tВозврат -А;\n\tКонецЕсли;\n\tВозврат Результат\nКонецФункции",
            "форматирование: перенесённые строки и заголовок");
        Same(Formatter.Format("А=?(Б,1,2);//комм\nД='20200101';М[0]=Ф(-1)[1];С = Новый Структура(\"А,Б\");Если.Х = 1;Т.Выполнить ();"),
            "А = ?(Б, 1, 2); //комм\nД = '20200101'; М[0] = Ф(-1)[1]; С = Новый Структура(\"А,Б\"); Если.Х = 1; Т.Выполнить();",
            "форматирование: тернарный оператор, даты, индексы, члены с именами ключевых слов");
        Same(Formatter.Format("Процедура А()\nЕсли Б Тогда\nВ = 1;\nПроцедура Б()\nГ = 1;\nКонецПроцедуры"),
            "Процедура А()\n\tЕсли Б Тогда\n\t\tВ = 1;\nПроцедура Б()\n\tГ = 1;\nКонецПроцедуры",
            "форматирование: незакрытый Если не сдвигает следующий метод");
        Same(Formatter.Format("#Область Х\n&НаКлиенте\nПроцедура А()\n#Если Сервер Тогда\nА = 1; // х\n#КонецЕсли\nКонецПроцедуры\n#КонецОбласти"),
            "#Область Х\n&НаКлиенте\nПроцедура А()\n#Если Сервер Тогда\n\tА = 1; // х\n#КонецЕсли\nКонецПроцедуры\n#КонецОбласти",
            "форматирование: области и препроцессор");
        Same(Formatter.Format("\tЗапись.Валюта = Валюта;\n\tЗапись.Курс = Курс;\n\tЗапись.Период = Дата;", new FormatOptions { AlignAssignments = true }),
            "Запись.Валюта = Валюта;\nЗапись.Курс   = Курс;\nЗапись.Период = Дата;",
            "форматирование: выравнивание =");
        Same(Formatter.Format("Т = \"А\n\n|Б  =  В\";\nГ=1;"), "Т = \"А\n\n|Б  =  В\";\nГ = 1;", "форматирование: пустая строка внутри литерала не портит его");
        Same(Formatter.Format("Т = \"незакрытая строка   \nА=1;"), "Т = \"незакрытая строка   \nА = 1;", "форматирование: незакрытая строка не трогается");
        Same(Formatter.Format(Module), ModuleModel.Normalize(Module), "форматирование: аккуратный модуль не меняется");
        string dirty = Formatter.Format(Module.Replace("\t", "").Replace(" = ", "=").Replace(", ", ","));
        Same(Formatter.Format(dirty), dirty, "форматирование: повторный прогон ничего не меняет");
        var fl = Formatter.FormatLines("А=1;\n\n\n\nБ=2;".Split('\n'), new FormatOptions());
        Check(fl.Length == 5 && fl[1] == "" && fl[2] == null && fl[3] == null && fl[4] == "Б = 2;", "FormatLines: строки соответствуют 1:1, лишние пустые = null");
    }

    private static void NavigationChecks()
    {
        var m = new ModuleModel(Module);
        int caret = Module[..Module.IndexOf("\t// СуммаКомментарий", StringComparison.Ordinal)].Count(c => c == '\n');
        Check(Navigation.WordAt("\tА = Табл", "ица.Колонки") == ("Таблица", false), "слово под кареткой");
        Check(Navigation.WordAt("Выборка.Сле", "дующий()") == ("Следующий", true), "член под кареткой");
        var def = Navigation.Definition(m, caret, "Таблица", false);
        Check(def != null && m.Lines[def.Line].Contains("Таблица = Новый ТаблицаЗначений") && def.Col == 1, $"определение локальной переменной: {def}");
        def = Navigation.Definition(m, caret, "ЗаполнитьТовары", false);
        Check(def?.Line == m.Methods.First(x => x.Name == "ЗаполнитьТовары").StartLine, $"определение метода: {def}");
        def = Navigation.Definition(m, caret, "Отбор", false);
        Check(def?.Line == m.Methods.First(x => x.Name == "ЗаполнитьТовары").StartLine, "определение параметра");
        Check(Navigation.Definition(m, caret, "ЧужаяПеременная", false) == null, "чужая локальная — не определение");
        var uses = Navigation.Usages(m, caret, "Запрос", false);
        Check(uses.Count == 3 && uses.All(u => !u.Text.Contains("ВЫБРАТЬ\"")) && uses[0].Detail == "объявление", $"использования локальной переменной: {uses.Count}");
        uses = Navigation.Usages(m, caret, "Товары", true);
        Check(uses.Count >= 4, $"использования члена после точки: {uses.Count}");
        Check(Navigation.Usages(m, caret, "СуммаКомментарий", false).Count == 0, "комментарии не считаются использованием");
        var st = Navigation.Structure(m);
        Check(st.Count == 3 && st[0].Info == "ТоварыКоличествоПриИзменении" && st[1].Detail.StartsWith("&НаСервере"), "структура модуля");
    }

    private static void EditingChecks()
    {
        // quick fix: create the missing server method
        string fm = "&НаКлиенте\nПроцедура Записать(Команда)\n\tЗаписатьНаСервере(Команда, 5);\n\tИтог = ПолучитьКурсНаСервере(Дата);\nКонецПроцедуры";
        var fp = Diagnostics.Check(new ModuleModel(fm)).Where(x => x.Fix != null).ToList();
        Check(fp.Count == 2 && fp[0].Fix!.Text == "\n\n&НаСервере\nПроцедура ЗаписатьНаСервере(Команда, Параметр2)\n\t\nКонецПроцедуры"
              && fp[0].Fix!.Line == 4 && fp[0].Fix!.Col == 14 && fp[0].Fix!.CaretLine == 8
              && fp[1].Fix!.Text.Contains("Функция ПолучитьКурсНаСервере(Дата)\n\t\n\tВозврат Неопределено;\nКонецФункции"),
            "Alt+Enter: заготовка серверного метода: " + string.Join(" | ", fp.Select(x => x.Fix!.Title + " → " + x.Fix.Text.Replace("\n", "⏎"))));
        var semi = Diagnostics.Check(new ModuleModel("Процедура А()\n\tБ = 1\n\tВ = 2;\nКонецПроцедуры")).FirstOrDefault(x => x.Fix != null);
        Check(semi?.Fix is { Text: ";", Line: 1, Col: 6, EndCol: 6 }, $"Alt+Enter: поставить «;» ({semi?.Message} {semi?.Fix})");

        var last = Diagnostics.Check(new ModuleModel("&НаКлиенте\nПроцедура А()\n\tЕсли Истина Тогда\n\t\tБ()\n\tКонецЕсли;\n\tЭлементы.Т.Сумма\n\t\t= 1\nКонецПроцедуры\nПроцедура Б()\nКонецПроцедуры"));
        Check(last.Count(x => x.Severity == Severity.Hint && x.Fix?.Text == ";") == 2 && last.All(x => x.Severity == Severity.Hint),
            "последний оператор блока без «;» — мягкая подсказка, не ошибка: " + string.Join("; ", last.Select(p => $"{p.Line + 1}: {p.Message}")));

        // rename
        string rm = "&НаКлиенте\nПроцедура Тест(Команда)\n\tСумма = 1;\n\tСумма = Сумма + 1;\n" +
                    "\tОповещение = Новый ОписаниеОповещения(\"ПослеВопроса\", ЭтотОбъект);\n\tПослеВопроса(Сумма, Неопределено);\nКонецПроцедуры\n\n" +
                    "&НаКлиенте\nПроцедура ПослеВопроса(Результат, Параметры) Экспорт\n\tСумма = 5;\nКонецПроцедуры";
        var rmod = new ModuleModel(rm);
        var (r1, e1) = Navigation.Rename(rmod, 3, "Сумма", false, "Итого");
        Check(r1 is { From: 2, To: 5, Count: 4 } && r1.NewLines[3] == "\tПослеВопроса(Итого, Неопределено);", "переименование локальной: только свой метод " + e1);
        var (r2, e2) = Navigation.Rename(rmod, 5, "ПослеВопроса", false, "ПриОтвете");
        Check(r2 is { From: 4, To: 9, Count: 3, Exported: true } && r2.NewLines[0].Contains("\"ПриОтвете\""), "переименование метода вместе с именем в ОписаниеОповещения " + e2);
        Check(Navigation.Rename(rmod, 3, "Сумма", false, "Команда").error != null, "переименование: конфликт с параметром");
        Check(Navigation.Rename(rmod, 3, "Сумма", false, "Если").error != null, "переименование: ключевое слово недопустимо");
        Check(Navigation.Rename(rmod, 2, "Тест", false, "Тест2").error?.Contains("обработчик") == true, "переименование: обработчик команды формы не трогаем");
        string sh = "Перем Счет;\nПроцедура А()\n\tСчет = 1;\n\tС = Новый Структура(\"А\");\nКонецПроцедуры\nПроцедура Б(Счет)\n\tСчет = 2;\nКонецПроцедуры";
        var shm = new ModuleModel(sh);
        var (r3, e3) = Navigation.Rename(shm, 2, "Счет", false, "Счетчик");
        Check(r3 is { From: 0, To: 2, Count: 2 }, "переименование переменной модуля не задевает одноимённый параметр " + e3);
        var (r4, _) = Navigation.Rename(shm, 2, "А", false, "Б2");
        Check(r4 is { Count: 1 } && r4.NewLines.All(l => !l.Contains("\"Б2\"")), "переименование метода: посторонняя строка \"А\" не меняется");

        // doc comment
        var dc = Navigation.DocComment(rmod, rmod.Methods[1]);
        Check(dc is { line: 8, caretLine: 8, caretCol: 3 } && dc.Value.text.StartsWith("// \n//\n// Параметры:\n//  Результат - Произвольный - \n//  Параметры - Произвольный - \n//\n"),
            "описание метода в стиле БСП над директивой: " + dc?.text.Replace("\n", "⏎"));
        Check(Navigation.DocComment(new ModuleModel("// есть\nПроцедура А()\nКонецПроцедуры"), new ModuleModel("// есть\nПроцедура А()\nКонецПроцедуры").Methods[0]) == null,
            "описание метода: не дублируется");

        // postfix templates
        var e = new CompletionEngine();
        e.SetModel(new ModuleModel(Module));
        string b = Module[..Module.IndexOf("\t// СуммаКомментарий", StringComparison.Ordinal)];
        Expect(e, b, "Таблица.дк", "дк");
        Expect(e, b, "Таблица.Добавить().зз", "зз");
        NotExpect(e, b, "А = Таблица.дк", "дк");
        var pf = CompletionEngine.PostfixPool("\tТаблица.дк", CodeContext.Parse("\tТаблица.дк")).First();
        Check(pf.Snippet is { Postfix: "Таблица" } sn && sn.Body.StartsWith("Для Каждого Элемент Из Таблица Цикл"), "постфикс .дк разворачивается с выражением");
    }

    private static void DiagnosticsChecks()
    {
        Check(Diagnostics.Check(new ModuleModel(Module)).Count == 0,
            "в чистом модуле проблем нет: " + string.Join("; ", Diagnostics.Check(new ModuleModel(Module)).Select(p => $"{p.Line + 1}: {p.Message}")));
        string bad = @"
&НаКлиенте
Процедура Клиент()
	Ссылка = Справочники.Валюты.НайтиПоКоду(""1"");
	Т = Новый ТаблицаЗначений;
	Если Т = 1 Тогда;
		Сервер();;
	КонецЕсли
	Сообщить(1);
КонецПроцедуры

&НаСервере
Процедура Сервер()
	Перем Лишняя;
	Клиент();
	Для Каждого Стр Из Т Цикл
	КонецЕсли;
	ЗаполнитьТовар();
	Возврат 1;
КонецПроцедуры

&НаСервереБезКонтекста
Функция БезКонтекста()
	Сервер();
	Элементы.Поле.Видимость = Ложь;
	Пока Истина Цикл
	Возврат 0;
КонецФункции

Процедура ЗаполнитьТовары()
КонецПроцедуры

Процедура ЗаполнитьТовары()
КонецПроцедуры";
        var probs = Diagnostics.Check(new ModuleModel(bad));
        void Has(string text, int line)
        {
            bool ok = probs.Any(p => p.Message.Contains(text) && p.Line + 1 == line);
            Check(ok, $"проблема «{text}» в строке {line}" + (ok ? "" : ": " + string.Join("; ", probs.Select(p => $"{p.Line + 1}: {p.Message}"))));
        }
        Has("Справочники", 4);
        Has("ТаблицаЗначений", 5);
        Has("после Тогда", 6);
        Has("Лишняя «;»", 7);
        Has("Нет «;» после КонецЕсли", 8);
        Has("объявлена, но не используется", 14);
        Has("«Клиент» нельзя вызвать из &НаСервере", 15);
        Has("закрывает «Для»", 17);
        Has("Возможно, «ЗаполнитьТовары»", 18);
        Has("Процедура не может возвращать значение", 19);
        Has("«Сервер» нельзя вызвать из &НаСервереБезКонтекста", 24);
        Has("контекст формы недоступен", 25);
        Has("Не закрыт блок «Пока»", 26);
        Has("уже объявлен", 33);
        Check(!probs.Any(p => p.Line + 1 == 9), "Сообщить — известная функция, проблем нет");
        var semi = Diagnostics.Check(new ModuleModel("&НаСервере\nПроцедура ЗаписатьНаСервере()\n\tЗапись = РегистрыСведений.КурсыВалют.СоздатьМенеджерЗаписи();\n" +
            "\tЗапись.Валюта = Валюта\n\tЗапись.Курс = Курс;\n\tЗапись.Период = Дата\n\n\tЗапись.Записать()\n\tИтог = А +\n\t\tБ;\n\tЕсли А\n\t\tИ Б Тогда\n\tКонецЕсли;\nКонецПроцедуры"));
        Check(semi.Count(p => p.Message.Contains("Пропущена «;»")) == 3 && semi.Where(p => p.Message.Contains("Пропущена")).Select(p => p.Line + 1).SequenceEqual(new[] { 4, 6, 8 }),
            "пропущенная ; между операторами: " + string.Join("; ", semi.Select(p => $"{p.Line + 1}: {p.Message}")));
        var ok2 = Diagnostics.Check(new ModuleModel(@"
Функция А()
	Результат = 1;
#Если Сервер Тогда
	Результат = 2;
#КонецЕсли
	Возврат Результат;
КонецФункции

&НаКлиенте
Процедура Б(Задачи)
	Документы = Новый Массив;
	Документы.Добавить(Задачи);
	Если Документы.Количество() = 0 Тогда Возврат КонецЕсли;
КонецПроцедуры

#Если Клиент Тогда
Процедура В()
КонецПроцедуры
#Иначе
Процедура В()
КонецПроцедуры
#КонецЕсли"));
        Check(ok2.Count == 0, "#КонецЕсли, свои переменные с именами менеджеров, «Возврат КонецЕсли», версии метода в #Если — не ошибки: "
              + string.Join("; ", ok2.Select(p => $"{p.Line + 1}: {p.Message}")));
        Check(Diagnostics.Distance("заполнитьтовар", "заполнитьтовары", 2) == 1 && Diagnostics.Distance("абвг", "абгв", 2) == 1, "расстояние редактирования");
        var none = Diagnostics.Check(new ModuleModel("Процедура А()\n\tНеизвестнаяФункцияПлатформы(1);\n\tРеквизитФормы = 1;\nКонецПроцедуры"));
        Check(none.Count == 0, "незнакомые имена без похожих — не ошибка: " + string.Join("; ", none.Select(p => p.Message)));
    }

    private static void DirectiveChecks()
    {
        const string form = @"
&НаКлиенте
Процедура КлиентскаяПроцедура()
	// КЛИЕНТ
КонецПроцедуры

&НаСервере
Процедура СервернаяПроцедура()
	// СЕРВЕР
КонецПроцедуры

&НаСервереБезКонтекста
Процедура БезКонтекстаПроцедура()
	// БЕЗКОНТЕКСТА
КонецПроцедуры
";
        var e = new CompletionEngine();
        e.SetModel(new ModuleModel(form));
        string At(string mark) => form[..form.IndexOf("\t// " + mark, StringComparison.Ordinal)] + "\t";
        NotExpect(e, At("КЛИЕНТ"), "Справоч", "Справочники");
        NotExpect(e, At("КЛИЕНТ"), "Т = Новый ТаблицаЗн", "ТаблицаЗначений");
        Expect(e, At("КЛИЕНТ"), "Серверн", "СервернаяПроцедура");                    // server call from the client is fine
        Expect(e, At("СЕРВЕР"), "Справоч", "Справочники");
        NotExpect(e, At("СЕРВЕР"), "Клиентск", "КлиентскаяПроцедура");
        Expect(e, At("СЕРВЕР"), "БезКонт", "БезКонтекстаПроцедура");
        NotExpect(e, At("БЕЗКОНТЕКСТА"), "Серверн", "СервернаяПроцедура");
        NotExpect(e, At("БЕЗКОНТЕКСТА"), "Клиентск", "КлиентскаяПроцедура");
        Expect(e, At("БЕЗКОНТЕКСТА"), "Т = Новый ТаблицаЗн", "ТаблицаЗначений");
    }

    private static void MetadataChecks()
    {
        _fail += MetadataSelfTest.Run();
        string dir = Path.Combine(Path.GetTempPath(), "OneCAssist-st-" + Guid.NewGuid().ToString("N"));
        try
        {
            SampleDump.WriteTo(dir);
            var cfg = ConfigMetadata.Load(dir)!;
            var e = new CompletionEngine();
            e.SetMetadata(new MetadataIndex(cfg));
            e.SetModel(new ModuleModel(Plain));
            string b = Caret(Plain);
            var symbols = Assistant.SymbolRows(WorkspaceIndex.WithEditors(null, Array.Empty<(string, string, string)>()),
                e.Metadata, null, "ЗаказКлиента.Товары.Цена", () => false);
            Check(symbols.items.Any(s => s.Text == "Цена"), "поиск колонок табличной части по пути");
            IntentMovementChecks(e, dir);
            e.SetModel(new ModuleModel(Plain));
            Check(Assistant.RelatedObject(e.Model!, e.Metadata!, 0, "Справочники.Номенклатура.НайтиПоКоду(\"1\").Ед", "ЕдиницаИзмерения")?.Name == "ЕдиницыИзмерения",
                "переход к связанному справочнику по типу ссылки");
            const string exported = "ОбщегоНазначенияСервер.ЗначениеРеквизитаОбъекта";
            var qualified = Find(e, b, "значениерекв", exported);
            Check(qualified?.Candidate.Insert == exported + "(" && qualified.Doc?.Params.Count == 2 &&
                  qualified.Doc.Params[1].Doc.Contains("Строка"), "общий модуль: вставка полного имени и документация параметров");
            NotExpect(e, b, "Зн", exported);
            NotExpect(e, b, "Новый ЗначениеРекв", exported);
            NotExpect(e, b, "Список.ЗначениеРекв", exported);
            e.InsertParens = false;
            Check(Find(e, b, "ЗначениеРекв", exported) is { Candidate.Insert: null }, "общий модуль: учтён режим без скобок");
            e.InsertParens = true;
            const string shadowed = "Процедура Тест(ОбщегоНазначенияСервер)\n\t// КАРЕТКА\nКонецПроцедуры";
            e.SetModel(new ModuleModel(shadowed));
            NotExpect(e, Caret(shadowed), "ЗначениеРекв", exported);
            e.SetModel(new ModuleModel(Plain));
            Expect(e, b, "Справочники.", "Номенклатура");
            Expect(e, b, "Справочники.Номенклатура.НайтиПоК", "НайтиПоКоду");
            Expect(e, b, "Справочники.Номенклатура.Арт", "АртикулНоменклатуры");     // export of the manager module
            Expect(e, b, "Справочники.Номенклатура.НайтиПоКоду(\"1\").Арт", "Артикул");
            Expect(e, b, "Справочники.Номенклатура.НайтиПоКоду(\"1\").ЕдиницаИзмерения.Наим", "Наименование");
            Expect(e, b, "Документы.ЗаказКлиента.СоздатьДокумент().Товары.Добавить().Кол", "Количество");
            Expect(e, b, "Перечисления.ВидыНоменклатуры.", "Услуга");
            Expect(e, b, "РегистрыСведений.ЦеныНоменклатуры.СоздатьНаборЗаписей().Добавить().Це", "Цена");
            Expect(e, b, "РегистрыНакопления.ОстаткиТоваров.СоздатьНаборЗаписей().ДобавитьР", "ДобавитьРасход");
            Expect(e, b, "ОбщегоНазначенияСервер.", "ЗначениеРеквизитаОбъекта");
            NotExpect(e, b, "ОбщегоНазначенияСервер.Пров", "ПроверитьИмяРеквизита"); // not exported
            Expect(e, b, "ОбщегоН", "ОбщегоНазначенияСервер");
            var sig = e.Signature(Tail(b + "ОбщегоНазначенияСервер.ЗначениеРеквизитаОбъекта(Ссылка, "), false);
            Check(sig?.ActiveDoc?.Contains("Строка") == true, "общий модуль: описание активного параметра");
            Check(sig?.Sig.Name == "ЗначениеРеквизитаОбъекта" && sig.Active == 1, $"подсказка параметров экспортной функции общего модуля: {sig?.Sig.Name}#{sig?.Active}");

            // availability of common modules by their flags
            var server = cfg.Find(MdKind.CommonModule, "ОбщегоНазначенияСервер")!;
            Problem[] Common(string where)
            {
                var module = new ModuleModel(where + "\nПроцедура Тест()\n\tОбщегоНазначенияСервер.ЗначениеРеквизитаОбъекта(1, \"А\");\nКонецПроцедуры\n&НаКлиенте\nПроцедура К()\nКонецПроцедуры");
                return Diagnostics.Check(module, e.Metadata).Where(p => p.Message.Contains("Общий модуль")).ToArray();
            }
            Check(Common("&НаКлиенте").Length == 0 && Common("&НаСервере").Length == 0, "общий модуль с вызовом сервера доступен с обеих сторон");
            server.ServerCall = false;
            Check(Common("&НаКлиенте") is [{ Line: 2 }] && Common("&НаСервере").Length == 0, "общий модуль без вызова сервера недоступен на клиенте");
            (server.Server, server.Client) = (false, true);
            Check(Common("&НаКлиенте").Length == 0 && Common("&НаСервере") is [{ Line: 2 }], "клиентский общий модуль недоступен на сервере");
            Check(Directives.SideOf(server) == ExecSide.Client, "управляемый клиентский модуль проверяется по тонкому клиенту");
            server.OrdinaryClient = true;
            Check(Directives.SideOf(server) == ExecSide.Unknown, "модуль обычного приложения не проверяется по правилам тонкого клиента");
            (server.Server, server.Client, server.ServerCall, server.OrdinaryClient) = (true, false, true, false);

            // form module: Объект / Элементы of the form
            var nom = cfg.Find(MdKind.Catalog, "Номенклатура")!;
            string form = File.ReadAllText(nom.Forms.First(f => f.ModulePath != null).ModulePath!).Replace("\r\n", "\n")
                          + "\n&НаКлиенте\nПроцедура Новая()\n\t// КАРЕТКА\nКонецПроцедуры\n";
            var fm = new ModuleModel(form);
            e.SetModel(fm);
            Check(fm.Owner?.Form != null, $"модуль формы узнан: {fm.Owner?.Describe}");
            string fb = Caret(form);
            Expect(e, fb, "Объект.Арт", "Артикул");
            Expect(e, fb, "Объект.ДополнительныеРеквизиты.Добавить().Св", "Свойство");
            Expect(e, fb, "Элементы.Доп", "ДополнительныеРеквизиты");
            Expect(e, fb, "Элементы.ДополнительныеРеквизиты.ТекущиеДанные.Знач", "Значение");

            // object module: attributes and tabular sections without ЭтотОбъект
            var doc = cfg.Find(MdKind.Document, "ЗаказКлиента")!;
            string om = File.ReadAllText(doc.ObjectModulePath!).Replace("\r\n", "\n");
            om = om.Replace("КонецПроцедуры", "\t// КАРЕТКА\nКонецПроцедуры");
            e.SetModel(new ModuleModel(om));
            string ob = Caret(om);
            Expect(e, ob, "Конт", "Контрагент");
            Expect(e, ob, "Товары.Добавить().Це", "Цена");
            Expect(e, ob, "СтрокаТЧ.Це", "Цена");                     // loop over the tabular section
            Expect(e, ob, "ЭтотОбъект.Сум", "Сумма");
            Expect(e, ob, "Движения.Ост", "ОстаткиТоваров");
            Expect(e, ob, "Движения.ОстаткиТоваров.Добавить().Кол", "Количество");
            NotExpect(e, ob, "Движения.Цены", "ЦеныНоменклатуры");

            // query text with metadata
            e.SetModel(new ModuleModel(Plain));
            string q = b + "Запрос.Текст = \"ВЫБРАТЬ\n\t|\tТ.Ссылка\n\t|ИЗ\n\t|\tСправочник.Номенклатура КАК Т\n\t|\tЛЕВОЕ СОЕДИНЕНИЕ РегистрНакопления.ОстаткиТоваров.Остатки(&Дата) КАК О\n\t|\tПО ";
            Expect(e, q, "Т.Арт", "Артикул");
            Expect(e, q, "Т.ЕдиницаИзмерения.Наим", "Наименование");
            Expect(e, q, "О.Кол", "КоличествоОстаток");
            Expect(e, q, "О.Номенклатура = Т.Ссылка ГДЕ Т.ВидНоменклатуры = ЗНАЧЕНИЕ(Перечисление.ВидыНоменклатуры.Усл", "Услуга");
            Expect(e, q, "Т.Ссылка = &", "Дата");
            Expect(e, b, "Т = \"ВЫБРАТЬ * ИЗ Справочник.", "Номенклатура");
            Expect(e, b, "Т = \"ВЫБРАТЬ * ИЗ РегистрНакопления.ОстаткиТоваров.", "Остатки");
            Expect(e, b, "Т = \"ВЫБРАТЬ * ИЗ Документ.ЗаказКлиента.", "Товары");
            Expect(e, b, "Т = \"ВЫБРАТЬ * ИЗ Документ.ЗаказКлиента КАК Документ ГДЕ Документ.Конт", "Контрагент"); // alias named like a class
            NotExpect(e, b, "Т = \"ВЫБРАТЬ * ИЗ РегистрНакопления.ОстаткиТоваров КАК О ГДЕ О.Регистратор.", "Номенклатура");
            var idx = e.Metadata!;
            Check(idx.QueryFields("РегистрНакопления.ОстаткиТоваров.Регистратор").Count == 0, "поле без типа — не виртуальная таблица");
            Check(idx.QueryFields("РегистрНакопления.ОстаткиТоваров.Остатки").Any(f => f.name == "Номенклатура"), "измерения виртуальной таблицы");
            NotExpect(e, b, "Т = \"ВЫБРАТЬ\n\t|// ИЗ Справочник.Номенклатура КАК Т\n\t|ИЗ Документ.ЗаказКлиента КАК Д\n\t|ГДЕ Т.", "Артикул"); // commented source

            // long query: the tail does not reach the opening quote
            string fields = string.Join("\n", Enumerable.Range(1, 25).Select(i => $"\t|\tТ.Поле{i} КАК Поле{i},"));
            string longQ = b + "Запрос.Текст = \"ВЫБРАТЬ\n" + fields + "\n\t|ИЗ\n\t|\tСправочник.Номенклатура КАК Т\n\t|ГДЕ Т.";
            Check(longQ.Length - longQ.IndexOf('"') > EditorReader.TailLength, "длинный запрос длиннее хвоста");
            Expect(e, longQ, "Арт", "Артикул");                                    // without the module text
            string longModule = longQ + "\";\nКонецПроцедуры\n";
            e.SetModel(new ModuleModel(longModule));
            Expect(e, longQ, "Арт", "Артикул");                                    // with the module text
            // alias declared below the caret (taken from the module text)
            string selMod = "Процедура Тест()\n\tЗапрос.Текст = \"ВЫБРАТЬ\n\t|\tТ.\n\t|ИЗ\n\t|\tСправочник.Номенклатура КАК Т\";\nКонецПроцедуры\n";
            e.SetModel(new ModuleModel(selMod));
            Expect(e, selMod[..(selMod.IndexOf("Т.\n", StringComparison.Ordinal) + 2)], "Арт", "Артикул");
            string longSel = "Процедура Тест()\n\tЗапрос.Текст = \"ВЫБРАТЬ\n" + fields + "\n\t|\tТ.\n\t|ИЗ\n\t|\tСправочник.Номенклатура КАК Т\";\nКонецПроцедуры\n";
            e.SetModel(new ModuleModel(longSel));
            Expect(e, longSel[..(longSel.IndexOf("Т.\n\t|ИЗ", StringComparison.Ordinal) + 2)], "Арт", "Артикул");
            e.SetModel(new ModuleModel(Plain));

            // register selections: dimensions and resources
            Expect(e, b, "РегистрыСведений.ЦеныНоменклатуры.Выбрать().Це", "Цена");
            Expect(e, b, "РегистрыНакопления.ОстаткиТоваров.Выбрать().Номен", "Номенклатура");

            // types: facts that must not be invented
            Check(TypeRegistry.TryGet("ПеречислениеСсылка.ВидыНоменклатуры", out var enumRef) && enumRef.Members.ContainsKey("Пустая")
                  && !enumRef.Members.ContainsKey("Ссылка") && !enumRef.Members.ContainsKey("УникальныйИдентификатор"), "члены ссылки перечисления");
            Check(TypeRegistry.TryGet("ДокументТабличнаяЧастьСтрока.ЗаказКлиента.Товары", out var row) && row.Members.ContainsKey("Цена")
                  && !row.Members.ContainsKey("Ссылка"), "строка табличной части без Ссылка");
            Check(TypeRegistry.TryGet("РегистрНакопленияМенеджер.ОстаткиТоваров", out var accMgr) && accMgr.Members["Остатки"].Params == "[Период], [Отбор], [Измерения], [Ресурсы]",
                  "параметры Остатки()");

            // record set module of a register: register fields are not global names
            var stock = cfg.Find(MdKind.AccumulationRegister, "ОстаткиТоваров")!;
            Check(!idx.Globals(new ModuleOwner(stock, null, "Object")).Any(g => g.name == "Номенклатура"), "модуль набора записей: измерения не глобальны");

            // form data: no object-only properties; record manager without methods; a value table is a form collection
            e.SetModel(fm);
            NotExpect(e, fb, "Объект.ДополнительныеС", "ДополнительныеСвойства");
            NotExpect(e, fb, "Объект.ОбменД", "ОбменДанными");
            var prices = cfg.Find(MdKind.InformationRegister, "ЦеныНоменклатуры")!;
            string pf = File.ReadAllText(prices.Forms.First().ModulePath!).Replace("\r\n", "\n") + "\n&НаКлиенте\nПроцедура Новая()\n\t// КАРЕТКА\nКонецПроцедуры\n";
            var pm = new ModuleModel(pf);
            e.SetModel(pm);
            Check(pm.Owner?.Form?.Name == "ФормаЗаписи", $"форма записи регистра узнана: {pm.Owner?.Describe}");
            string pb = Caret(pf);
            Expect(e, pb, "Запись.Це", "Цена");
            NotExpect(e, pb, "Запись.Запис", "Записать");
            Expect(e, pb, "Таблица.НайтиПоИд", "НайтиПоИдентификатору");
            e.SetModel(new ModuleModel(Plain));

            // variants of the dump: subordinate register, ambiguous form module, empty dump
            string formText = File.ReadAllText(nom.Forms[0].ModulePath!);
            string copyDir = Path.Combine(dir, "Catalogs", "ЕдиницыИзмерения", "Forms", "ФормаЭлемента", "Ext", "Form");
            Directory.CreateDirectory(copyDir);
            File.WriteAllText(Path.Combine(copyDir, "Module.bsl"), formText);
            string regXml = Path.Combine(dir, "InformationRegisters", "ЦеныНоменклатуры.xml");
            File.WriteAllText(regXml, File.ReadAllText(regXml).Replace("<WriteMode>Independent</WriteMode>", "<WriteMode>RecorderSubordinate</WriteMode>"));
            var cfg2 = ConfigMetadata.Load(dir)!;
            cfg2.Prepare();
            Check(cfg2.FindModuleOwner(formText) == null, "одинаковые модули двух форм — владелец не угадывается");
            var idx2 = new MetadataIndex(cfg2);
            var mgr2 = idx2.Type("РегистрСведенийМенеджер.ЦеныНоменклатуры");
            var rec2 = idx2.Type("РегистрСведенийЗапись.ЦеныНоменклатуры");
            Check(mgr2 != null && !mgr2.Members.ContainsKey("СоздатьМенеджерЗаписи") && rec2 != null && rec2.Members.ContainsKey("Регистратор"),
                  "регистр сведений, подчинённый регистратору");
            string emptyDir = Path.Combine(dir, "empty");
            Directory.CreateDirectory(emptyDir);
            File.Copy(Path.Combine(dir, "Configuration.xml"), Path.Combine(emptyDir, "Configuration.xml"));
            Check(ConfigMetadata.Load(emptyDir) is { IsEmpty: true }, "пустая выгрузка распознаётся");

            // metadata loaded after the module was indexed: types are inferred again
            TypeRegistry.Dynamic = null;
            var e2 = new CompletionEngine();
            string vm = "Процедура Т()\n\tВ = Справочники.Номенклатура.НайтиПоКоду(\"1\");\n\t// КАРЕТКА\nКонецПроцедуры\n";
            e2.SetModel(new ModuleModel(vm));
            NotExpect(e2, Caret(vm), "В.Арт", "Артикул");
            e2.SetMetadata(new MetadataIndex(cfg));
            Expect(e2, Caret(vm), "В.Арт", "Артикул");

            // query text against metadata
            string qm = "Процедура Т()\n\tЗапрос = Новый Запрос;\n\tЗапрос.Текст = \"ВЫБРАТЬ\n\t|\tН.Артикул,\n\t|\tН.Артикл,\n\t|\tН.Наименование\n" +
                        "\t|ИЗ\n\t|\tСправочник.Номенклатура КАК Н\n\t|;\n\t|ВЫБРАТЬ Д.Номер ИЗ Документ.ЗаказКлиента КАК Д\n" +
                        "\t|ГДЕ Д.Ссылка В (ВЫБРАТЬ Т.Ссылка ИЗ Справочник.Номенклатурa КАК Т)\";\nКонецПроцедуры";
            var qidx = new MetadataIndex(cfg);
            ConsoleQueryChecks(e, qidx);
            QueryActionsTests.Run(Check, qidx);
            Assistant.QueryMenuTests(Check);
            var qp = Diagnostics.Check(new ModuleModel(qm), qidx).Where(x => x.Message.Contains("поля") || x.Message.Contains("нет в выгрузке")).ToList();
            Check(qp.Count == 2 && qp[0].Line == 4 && qp[0].Col == 5 && qp[0].Message.Contains("«Артикл»") && qp[1].Message.Contains("Справочник.Номенклатурa"),
                "запрос: неизвестное поле и таблица: " + string.Join("; ", qp.Select(x => $"{x.Line + 1}:{x.Col} {x.Message}")));
            string qm2 = "Процедура Т()\n\tТ = \"ВЫБРАТЬ Номенклатура.Артикул ИЗ РегистрСведений.ЦеныНоменклатуры\";\nКонецПроцедуры";
            var qp2 = Diagnostics.Check(new ModuleModel(qm2), qidx).Where(x => x.Message.Contains("выгрузке") || x.Message.Contains("поля")).ToList();
            Check(qp2.Count == 0, "запрос: поле без псевдонима с именем класса — не таблица: " + string.Join("; ", qp2.Select(x => x.Message)));
            var src = qidx.MethodSource(new[] { "ОбщегоНазначенияСервер" }, "ЗначениеРеквизитаОбъекта");
            var src2 = qidx.MethodSource(new[] { "Справочники", "Номенклатура" }, "АртикулНоменклатуры");
            Check(src is { } s1 && s1.code.StartsWith("// Возвращает значение реквизита") && s1.code.EndsWith("КонецФункции")
                  && src2 is { } s2 && s2.code.Contains("Возврат ОбщегоНазначенияСервер"), "код метода общего модуля и модуля менеджера");
        }
        catch (Exception ex) { Check(false, "метаданные: исключение " + ex); }
        finally
        {
            TypeRegistry.Dynamic = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void ConsoleQueryChecks(CompletionEngine engine, MetadataIndex md)
    {
        List<Suggestion> At(string text) => engine.QueryConsole(text.Replace("|", ""), text.IndexOf('|'));
        const string enumStart = "ВЫБРАТЬ ЗНАЧЕНИЕ(Перечисление.";
        Check(At(enumStart + "|").Any(s => s.Candidate.Text == "ВидыНоменклатуры") &&
            At(enumStart + "ВидыНоменклатуры.|)").Select(s => s.Candidate.Text).ToHashSet().SetEquals(["Услуга", "Товар"]),
            "консоль: ЗНАЧЕНИЕ предлагает перечисления и только их значения из XML");
        var catalog = LiveCatalog.Parse(new() { new("База", true, true), new("Общие", false, true),
            new("Константы", false, true), new("Перечисления", true, true), new("Статусы", true, true), new("Значения", true, true),
            new("Ожидает", false, false), new("Формы", false, true), new("Отчеты", false, true) });
        var plain = new CompletionEngine();
        const string usage = "ЗНАЧЕНИЕ(Перечисление.Виды.Опт), ЗНАЧЕНИЕ(Перечисление.Статусы.Готов)";
        string full = enumStart + "), " + usage + " // ЗНАЧЕНИЕ(Перечисление.Ошибка.Тест)";
        const string statusStart = enumStart + "Статусы.";
        Check(plain.QueryConsole(statusStart, statusStart.Length, catalog: catalog).SingleOrDefault()?.Candidate.Text == "Ожидает" &&
            plain.QueryConsole(full, enumStart.Length, catalog: catalog).Select(s => s.Candidate.Text).Order().SequenceEqual(["Виды", "Статусы"]) &&
            plain.QueryConsole(enumStart, enumStart.Length, catalog: catalog).SingleOrDefault()?.Candidate.Text == "Статусы",
            "консоль: перечисления из дерева и запроса без повторов и комментариев");
        const string enumName = enumStart + "виды.";
        Check(plain.QueryConsole(enumName + "), " + usage, enumName.Length).SingleOrDefault()?.Candidate.Text == "Опт" &&
            plain.QueryConsole(enumName + "Пример)", enumName.Length).Count == 0,
            "консоль: значения только своего перечисления без повтора редактируемого литерала");
        const string src = " ИЗ Справочник.Номенклатура КАК Н";
        Check(At("ВЫБРАТЬ Н.Арт|" + new string(' ', 510) + src).Any(s => s.Candidate.Text == "Артикул"),
            "консоль: поля из источника за кареткой");
        Check(At("ВЫБРАТЬ Номенклатура.Арт| ИЗ Справочник.Номенклатура").Any(s => s.Candidate.Text == "Артикул"),
            "консоль: источник без явного псевдонима");
        Check(At("ВЫБРАТЬ * ИЗ Справочник.Ном|").Any(s => s.Candidate.Text == "Номенклатура КАК Номенклатура"),
            "консоль: предложен вариант с псевдонимом");
        Check(At("ВЫБРАТЬ *" + src + " ЛЕВОЕ СОЕДИНЕНИЕ Справочник.ЕдиницыИзмерения КАК Е ПО |")
            .Any(s => s.Candidate.Text == "Е.Ссылка = Н.ЕдиницаИзмерения"), "консоль: условие после ПО");
        Check(At("ВЫБРАТЬ Н.Код КАК Код ПОМЕСТИТЬ ВТ" + src + "; ВЫБРАТЬ А.| ИЗ ВТ КАК А").Any(s => s.Candidate.Text == "Код"),
            "консоль: поле временной таблицы");
        const string temp = " ПОМЕСТИТЬ ВТ" + src + "; ВЫБРАТЬ А.Ошибка ИЗ ВТ КАК А";
        Check(QueryChecks.Console("ВЫБРАТЬ Н.Код" + temp, null).Any(p => p.Message.Contains("временной таблицы")) &&
            QueryChecks.Console("ВЫБРАТЬ Н.Код, Н.*" + temp, null).Count == 0,
            "консоль: только известная структура временной таблицы");
        Check(At("лев|").FirstOrDefault()?.Candidate.Snippet?.Body.Contains("$1") == true &&
            At("ktd|").FirstOrDefault()?.Candidate.Snippet?.Name == "лев", "консоль: шаблоны, позиции и раскладка");
        Check(At("// выб|").Count == 0 && At("ВЫБРАТЬ \"выб|").Count == 0 &&
            QueryChecks.Console("ВЫБРАТЬ \"Н.Ошибка (\" " + src + " // ) Н.Ошибка", md).Count == 0, "консоль: строки и комментарии");
        Check(QueryChecks.Console("ВЫБРАТЬ\n Н.Артикл" + src, md).SingleOrDefault()?.Fix is { Line: 1, Col: 3, Text: "Артикул" },
            "консоль: исправление опечатки в поле");
        Check(QueryChecks.Console("ВЫБРАТЬ Х.Код" + src, null).Any(p => p.Message.Contains("Псевдоним")) &&
            QueryChecks.Console("ВЫБРАТЬ (Н.Код" + src, null).Any(p => p.Message.Contains("скобка")),
            "консоль: неизвестный псевдоним и скобки без выгрузки");
        Check(QueryChecks.Console("ВЫБРАТЬ Н.Код, Н.Артикул" + src + " СГРУППИРОВАТЬ ПО Н.Код", md)
            .Any(p => p.Message.Contains("группировку")), "консоль: группировка простых полей");
        Check(QueryChecks.Console("ВЫБРАТЬ ЕдиницаИзмерения.Код" + src, md).Count == 0,
            "консоль: ссылочное поле без квалификатора не считается неизвестным псевдонимом");
    }

    /// <summary>Real editors give us at most TailLength chars before the caret.</summary>
    private static string Tail(string s) => s.Length > EditorReader.TailLength ? s[^EditorReader.TailLength..] : s;

    private static void RobustCase(string name, string module, string typed, string expected)
    {
        var model = new ModuleModel(module);
        var e = new CompletionEngine();
        e.SetModel(model);
        string before = Tail(module[..module.IndexOf("\t// КАРЕТКА", StringComparison.Ordinal)] + typed);
        var res = e.Query(before, CodeContext.Parse(before), before.Length < EditorReader.TailLength, false, 20);
        Report(res.Any(m => m.Candidate.Text == expected), $"{name}: '{typed}' -> {expected}", res);
    }

    private static Suggestion? Find(CompletionEngine e, string before, string typed, string text)
    {
        string b = Tail(before + typed);
        return e.Query(b, CodeContext.Parse(b), false, false, 40).FirstOrDefault(m => m.Candidate.Text == text);
    }

    private static Suggestion? First(CompletionEngine e, string before, string typed)
    {
        string b = Tail(before + typed);
        return e.Query(b, CodeContext.Parse(b), false, false, 10).FirstOrDefault();
    }

    private static void Expect(CompletionEngine e, string before, string typed, string expected, int within = 3)
    {
        string b = Tail(before + typed);
        var res = e.Query(b, CodeContext.Parse(b), false, false, 20);
        int i = res.FindIndex(m => m.Candidate.Text == expected);
        bool ok = i >= 0 && i < within;
        Report(ok, $"'{typed}' -> {expected}", res);
    }

    private static void NotExpect(CompletionEngine e, string before, string typed, string unexpected)
    {
        string b = Tail(before + typed);
        var res = e.Query(b, CodeContext.Parse(b), false, false, 20);
        Report(!res.Any(m => m.Candidate.Text == unexpected), $"'{typed}' не предлагает {unexpected}", res);
    }

    private static void Report(bool ok, string what, System.Collections.Generic.List<Suggestion> res)
    {
        if (!ok) _fail++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}   [{string.Join(", ", res.Take(5).Select(m => $"{m.Candidate.Text}:{m.Candidate.Kind}"))}]");
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) _fail++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    }
}
