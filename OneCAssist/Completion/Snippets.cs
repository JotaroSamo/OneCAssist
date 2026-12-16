using System.Collections.Generic;
using System.Linq;

namespace OneCAssist.Completion;

/// <summary>
/// Live templates expanded by Tab/Enter: Если…, Для Каждого…, Попытка… .
/// Body format: '\n' separates lines, leading '\t' = one indent level relative to the line where the
/// template starts, '$0' = final caret position (exactly one per template).
/// </summary>
internal static class Snippets
{
    public sealed record Snippet(string Name, string Description, string Body);

    public static readonly Snippet[] All =
    {
        new("Если…", "Если … Тогда … КонецЕсли;", "Если $0 Тогда\n\t\nКонецЕсли;"),
        new("ЕслиИначе…", "Если … Тогда … Иначе … КонецЕсли;", "Если $0 Тогда\n\t\nИначе\n\t\nКонецЕсли;"),
        new("ДляКаждого…", "Для Каждого … Из … Цикл … КонецЦикла;", "Для Каждого Элемент Из $0 Цикл\n\t\nКонецЦикла;"),
        new("Для…", "Для Сч = 1 По … Цикл … КонецЦикла;", "Для Сч = 1 По $0 Цикл\n\t\nКонецЦикла;"),
        new("Пока…", "Пока … Цикл … КонецЦикла;", "Пока $0 Цикл\n\t\nКонецЦикла;"),
        new("Попытка…", "Попытка … Исключение … КонецПопытки;",
            "Попытка\n\t$0\nИсключение\n\tТекстОшибки = ОписаниеОшибки();\n\tВызватьИсключение ТекстОшибки;\nКонецПопытки;"),
        new("Процедура…", "Процедура … КонецПроцедуры", "Процедура $0()\n\t\nКонецПроцедуры"),
        new("Функция…", "Функция … КонецФункции", "Функция $0()\n\t\n\tВозврат Неопределено;\nКонецФункции"),
        new("Область…", "#Область … #КонецОбласти", "#Область $0\n\n#КонецОбласти"),
        new("ЗапросВыборка…", "Новый Запрос + обход выборки",
            "Запрос = Новый Запрос;\nЗапрос.Текст =\n\t\"ВЫБРАТЬ\n\t|\t$0\n\t|ИЗ\n\t|\t\";\nВыборка = Запрос.Выполнить().Выбрать();\nПока Выборка.Следующий() Цикл\n\t\nКонецЦикла;"),
    };

    /// <summary>Text with the caret marker removed and indentation tabs shown, for the doc panel.</summary>
    public static string Preview(Snippet s) => s.Body.Replace("$0", "▌").Replace("\t", "    ");

    /// <summary>Lines of the body: (relative indent level, content, caret column in content or -1).</summary>
    public static List<(int indent, string text, int caret)> Lines(string body) =>
        body.Split('\n').Select(l =>
        {
            int n = 0;
            while (n < l.Length && l[n] == '\t') n++;
            string t = l[n..];
            int c = t.IndexOf("$0", System.StringComparison.Ordinal);
            return (n, c >= 0 ? t.Remove(c, 2) : t, c);
        }).ToList();
}
