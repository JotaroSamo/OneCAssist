using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Navigation20Checks()
    {
        var calls = new ModuleModel("Процедура Тест(Строка)\nА = Строка(1) + Строка;\nБ = Строка // вызов\n(2);\nКонецПроцедуры");
        Check(Navigation.Definition(calls, 1, "Строка", false, 5) == null &&
              Navigation.Definition(calls, 1, "Строка", false, 18)?.Line == 0 &&
              Navigation.Definition(calls, 2, "Строка", false, 6) == null,
            "F12 различает параметр и одноимённый вызов по позиции курсора");
        Check(Navigation.Usages(calls, 1, "Строка", false, 5) is [{ Line: 1, Col: 4 }, { Line: 2, Col: 4 }] &&
              Navigation.Usages(calls, 1, "Строка", false, 18) is [{ Line: 0 }, { Line: 1, Col: 16 }],
            "Поиск использований различает вызов и переменную в одной строке");
        Check(!Navigation.Occurrences("Тест", "").Any(), "Пустое имя не даёт совпадений");
        var handlers = new ModuleModel("Процедура Реакция()\nКонецПроцедуры\nПроцедура Старт()\nДобавитьОбработчик Источник.Событие, Реакция;\nУдалитьОбработчик Источник.Событие, Реакция;\nКонецПроцедуры");
        Check(Navigation.Usages(handlers, 0, "Реакция", false, 12).Select(u => u.Line).SequenceEqual([0, 3, 4]),
            "Поиск метода из заголовка сохраняет ссылки на обработчики без скобок");
        string prefix = "Процедура Тест(Строка)\n" + new string(' ', 420) + "А = Ст";
        var wide = new ModuleModel(prefix + "рока(1);\nКонецПроцедуры");
        string tail = prefix[^EditorReader.TailLength..];
        Check(Navigation.ValidPrefix(wide, prefix, tail) && !Navigation.ValidPrefix(wide, prefix, tail + "и") &&
              !Navigation.ValidPrefix(wide, "Х" + prefix, tail) && wide.LocateCaretLine(prefix, true) == 1 &&
              Navigation.Definition(wide, 1, "Строка", false, 426) == null,
            "Длинная строка: проверка полного префикса, положения вызова и устаревшего текста");
        var index = new ModuleModel("// начало\nПроцедура Тест()\nКонецПроцедуры\n\nПроцедура тест()\nА = 1;\nПроцедура Вторая()\n");
        Check(index.FindMethod("ТЕСТ") == index.Methods[0] && index.FindMethod("НетМетода") == null &&
              index.MethodAt(null) == null && Enumerable.Range(-1, index.LineCount + 2).All(line =>
                  index.MethodAt(line) == index.Methods.FirstOrDefault(x => x.StartLine <= line && line <= x.EndLine)),
            "Индекс методов: дубликаты, пробелы между методами и неполное тело");
        var m = new ModuleModel("""
            Перем Остаток;
            Процедура Показать()
                Сообщить(Остаток);
            КонецПроцедуры
            Процедура Проверить(
                Знач остаток)
                Сообщить(Остаток);
                Сообщить(Данные.Остаток);
            КонецПроцедуры
            """);
        Check(Navigation.Usages(m, 2, "Остаток", false).Select(u => u.Line).SequenceEqual([0, 2]),
            "Использования переменной модуля исключают одноимённый параметр другого метода");
        Check(Navigation.Usages(m, 6, "Остаток", false).Select(u => u.Line).SequenceEqual([5, 6]) &&
              Navigation.Usages(m, 7, "Остаток", true) is [{ Line: 7 }],
            "Использования параметра и реквизита с одинаковым именем разделены");
    }
}
