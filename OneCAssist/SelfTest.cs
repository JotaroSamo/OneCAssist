using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

/// <summary>Engine checks without 1C: `OneCAssist --selftest`. Exit code = number of failures.</summary>
internal static class SelfTest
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
            Check(sig?.Sig.Name == "ЗначениеРеквизитаОбъекта" && sig.Active == 1, $"подсказка параметров экспортной функции общего модуля: {sig?.Sig.Name}#{sig?.Active}");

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
        }
        catch (Exception ex) { Check(false, "метаданные: исключение " + ex); }
        finally
        {
            TypeRegistry.Dynamic = null;
            try { Directory.Delete(dir, true); } catch { }
        }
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
