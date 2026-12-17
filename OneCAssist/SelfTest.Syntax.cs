using System;
using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void SyntaxChecks()
    {
        FlowChecks();
        var model = new ModuleModel("""
            Функция СоздатьДанные(Флаг)
                Если Флаг Тогда
                    Возврат Новый ТаблицаЗначений;
                КонецЕсли;
                Возврат Новый ТаблицаЗначений();
            КонецФункции
            Процедура Тест()
                Данные = СоздатьДанные(Истина);
                Момент = ('20260101' + 1);
                Флаг = 1 + 2 * 3 > 4;
                Список = ?(Флаг,
                    Новый Массив, Новый Массив());
                Смесь = ?(Флаг, Новый Запрос, Новый Массив);
            КонецПроцедуры
            """);
        var method = model.Methods.Last();
        string? Type(string name) => model.TypeOfVar(method.Vars[name])?.Name;
        Check(model.Syntax.Root.Children[0].Children[1].Kind == BslSyntax.Kind.Block, "AST: вложенный блок функции");
        var statements = new ModuleModel("""
            Асинх Процедура Тест(Знач А,
                Б = 1)
                Перем В, Г;
                Для Индекс = 1 По 10 Цикл
                    Для Каждого Строка Из Таблица Цикл
                        Прервать;
                    КонецЦикла;
                КонецЦикла;
                Ответ = Ждать ВыполнитьАсинх();
                ДобавитьОбработчик Объект.Событие, Обработчик;
                ВызватьИсключение "Причина";
            КонецПроцедуры
            """).Syntax.Root.Children.Single().Children;
        Check(statements[1] is { Kind: BslSyntax.Kind.Parameter, Line: 1, Text: "Б" } &&
              statements[1].Children.Single().Text == "1" && statements[2].Children.Length == 2,
              "AST: параметры и объявления переменных");
        var loop = statements[3].Children.Single().Children;
        Check(loop[0].Kind == BslSyntax.Kind.Range && loop[1].Children.Single().Children[0].Kind == BslSyntax.Kind.ForEach,
              "AST: числовой цикл и обход коллекции");
        Check(statements[4].Children[1].Kind == BslSyntax.Kind.Await && statements[5].Kind == BslSyntax.Kind.Handler &&
              statements[6].Kind == BslSyntax.Kind.Raise, "AST: ожидание, обработчики и исключения");
        Check(Type("Данные") == "ТаблицаЗначений", "AST: общий тип выходов функции");
        Check(Type("Момент") == "Дата" && Type("Флаг") == "Булево", "AST: операции над датой и сравнение");
        Check(Type("Список") == "Массив" && Type("Смесь") == null, "AST: согласованные ветки многострочного условия");
        var broken = new ModuleModel("Процедура Тест()\n А = Вызов(1];\n Б = (2;\n В = 1 != 2;\n Г = \"== ] )\"; // !=\nКонецПроцедуры");
        var errors = Diagnostics.Check(broken);
        Check(errors.Any(p => p.Line == 1 && p.Fix is { Text: ")", Col: 12, EndCol: 13 }), "скобки: заменить неверный символ");
        Check(errors.Any(p => p.Line == 2 && p.Fix is { Text: ")", Col: 7, EndCol: 7 }), "скобки: вставить перед ;");
        Check(errors.Any(p => p.Line == 3 && p.Fix?.Text == "<>") && !errors.Any(p => p.Line == 4), "операторы сравнения и маскирование литералов");
        var incomplete = new ModuleModel("Функция А()\nВозврат " + new string('(', 1000) + "\nФункция Б()\nВозврат 1;\nКонецФункции");
        Check(incomplete.Syntax.Returns.ContainsKey(2), "AST: восстановление на заголовке следующего метода");
        var blocks = new ModuleModel("""
            Если А = Б Тогда
                Объект.Сумма = 1;
            ИначеЕсли В Тогда
                Значения[Индекс] = 2;
            Иначе
                Попытка
                    Метод();
                Исключение
                    Сообщить("Ошибка");
                КонецПопытки;
            КонецЕсли;
            """).Syntax.Root.Children.Single().Children;
        Check(blocks.Length == 3 && blocks[1].Text == "ИначеЕсли" &&
            blocks[0].Children[0].Kind == BslSyntax.Kind.Condition &&
            blocks[2].Children[0].Children[1].Text == "Исключение", "AST: ветви условия и обработчик исключения");
        Check(blocks[0].Children[1].Children[0].Kind == BslSyntax.Kind.Member &&
            blocks[1].Children[1].Children[0].Kind == BslSyntax.Kind.Index, "AST: адресат присваивания свойства и элемента коллекции");
        var conditional = new ModuleModel("#Если Клиент Тогда\n#If Server Then\n#EndIf\nА = 1);\n#КонецЕсли\nБ = 2);");
        Check(conditional.Syntax.Problems.Single().Line == 5, "AST: диагностика скобок возобновляется после вложенных директив");
        var deep = new ModuleModel("Процедура Т()\nН = " + string.Join("+", Enumerable.Repeat("1", 20000)) + ";\nКонецПроцедуры");
        Check(deep.TypeOfVar(deep.Methods[0].Vars["Н"])?.Name == "Число", "AST: длинная цепочка операций не переполняет стек");
    }
    private static void FlowChecks()
    {
        const string src = """
            Перем Данные;
            Процедура Тест(Флаг)
                Перем Данные;
                Данные = Новый Запрос;
                Если Флаг Тогда
                    Данные = Новый Массив;
                    Дубль = Данные;
                Иначе
                    Данные = Новый Массив;
                КонецЕсли;
                Запомнить = Данные;
                Данные = Новый ТаблицаЗначений;
                Если Флаг Тогда
                    Данные = Новый Запрос;
                КонецЕсли;
                Данные = Неопределено;
                Объект.Данные = Данные;
            КонецПроцедуры
            Процедура Другая()
                Данные = 1;
            КонецПроцедуры
            """;
        var m = new ModuleModel(src);
        var method = m.Methods[0];
        var local = method.Vars["Данные"];
        var global = m.ModuleVars["Данные"];
        ModuleModel.Fact At(int line, string name = "Данные") => m.FlowAt(method, line, 0)!.Get(method.Vars[name]);
        Check(local != global && m.Bindings[(19, 4)].Symbol == global &&
            m.Bindings[(16, 20)].Symbol == local && !m.Bindings.ContainsKey((16, 11)),
            "семантика: локальное объявление скрывает переменную модуля, имя свойства не связывается");
        Check(At(3).State == ModuleModel.Certainty.Unassigned && At(4).Type?.Name == "Запрос",
            "поток: будущее присваивание не влияет на более раннюю строку");
        Check(At(6).Type?.Name == "Массив" && At(8).Type?.Name == "Запрос", "поток: ветви изолированы");
        Check(At(10).Type?.Name == "Массив" && At(10, "Дубль").State == ModuleModel.Certainty.MaybeUnassigned,
            "поток: общий тип ветвей и неполное присваивание");
        Check(At(12, "Запомнить").Type?.Name == "Массив" && At(12).Type?.Name == "ТаблицаЗначений",
            "поток: копия значения сохраняет прежний тип");
        Check(At(15).State == ModuleModel.Certainty.Unknown && At(16).Type == null,
            "поток: конфликт типов и явное Неопределено");
        var engine = new CompletionEngine();
        engine.SetModel(m);
        Expect(engine, string.Join("\n", m.Lines.Take(4)) + "\n", "Данные.Вып", "Выполнить");
        Expect(engine, string.Join("\n", m.Lines.Take(12)) + "\n", "Данные.Св", "Свернуть");
        var shapes = new ModuleModel("""
            Процедура Т(Ф)
                С = Новый Структура("А");
                Если Ф Тогда
                    С.Вставить("Б");
                КонецЕсли;
                С.Вставить("В");
                С = Новый Структура("Г");
            КонецПроцедуры
            """);
        var sm = shapes.Methods[0];
        bool Keys(int line, params string[] keys) => shapes.FlowAt(sm, line, 0)!.TypeOf(sm.Vars["С"])?.Extra?.SetEquals(keys) == true;
        Check(Keys(2, "А") && Keys(4, "А", "Б") && Keys(5, "А") && Keys(6, "А", "В") && Keys(7, "Г"),
            "поток: условные и будущие ключи структуры не переносятся между ветками и присваиваниями");
        var early = new ModuleModel("Процедура Т(Ф)\nЕсли Ф Тогда\nВозврат;\nИначе\nХ = 1;\nКонецЕсли;\nХ = 2; Х = Новый Запрос;\nКонецПроцедуры");
        var test = early.Methods[0];
        var globalInit = new ModuleModel("Перем Кэш;\nПроцедура ЧитатьКэш()\nСообщить(Кэш);\nКонецПроцедуры\nКэш = Новый Структура;");
        Check(globalInit.FlowAt(globalInit.Methods[0], 2, 0)?.TypeOf(globalInit.ModuleVars["Кэш"])?.Name == "Структура",
            "поток: тип из инициализатора переменной модуля");
        Check(early.FlowAt(test, 6, 0)!.TypeOf(test.Vars["Х"])?.Name == "Число" &&
            early.FlowAt(test, 6, 30)!.TypeOf(test.Vars["Х"])?.Name == "Запрос", "поток: ранний выход и два присваивания в одной строке");
    }
}
