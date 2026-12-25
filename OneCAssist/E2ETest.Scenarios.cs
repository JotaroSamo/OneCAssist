using System;
using System.Linq;
using System.Collections.Generic;

namespace OneCAssist;

internal static partial class E2ETest
{
    /// <param name="Module">Text before typing, '|' is the caret.</param>
    /// <param name="List">true: exactly our list stays open; false: it must be closed; null: not checked.</param>
    private sealed record Scenario(string Name, string Module, string Keys, bool? List, string[] Items, string? Text = null, int Delay = 60, int Settle = 300,
        int After = 750, bool? Native = null, bool Metadata = false, string? Hint = null);

    private static string InMethod(string body) => "Процедура Проверка()\n" + body + "\nКонецПроцедуры\n";

    private static IEnumerable<Scenario> Scenarios()
    {
        string table = InMethod("\tТаблица = Новый ТаблицаЗначений;\n\t|");
        yield return new("слово", table, "Таб", true, new[] { "Таблица" });
        foreach (int delay in new[] { 15, 60, 150 })
        {
            yield return new($"точка после слова, {delay} мс", table, "Таблица.", true, new[] { "Колонки" }, Delay: delay);
            yield return new($"точка и буквы, {delay} мс", table, "Таблица.Кол", true, new[] { "Колонки" }, "Таблица.Кол", delay);
        }
        yield return new("пауза после точки, затем буквы", table, "Таблица.{700}Кол", true, new[] { "Колонки" }, "Таблица.Кол");
        yield return new("вставка Tab после точки", table, "Таблица.Колон{400}{TAB}", null, Array.Empty<string>(), "Таблица.Колонки");
        yield return new("цепочка из двух точек", table, "Таблица.Колонки.", true, new[] { "Добавить" });
        yield return new("Esc закрывает список", table, "Таблица.{600}{ESC}", false, Array.Empty<string>(), "Таблица.");
        yield return new("Backspace до точки и снова буквы", table, "Таблица.Ко{400}{BACK}{BACK}{300}Кол", true, new[] { "Колонки" }, "Таблица.Кол");
        yield return new("стёрли точку и набрали снова", table, "Таблица.{500}{BACK}{300}.", true, new[] { "Колонки" }, "Таблица.");
        yield return new("общий модуль", InMethod("\t|"), "ТестСервер.", null, Array.Empty<string>(), "ТестСервер.");
        yield return new("справочники", InMethod("\t|"), "Справочники.", null, Array.Empty<string>(), "Справочники.");
        yield return new("менеджер справочника", InMethod("\t|"), "Справочники.Номенклатура.", false, Array.Empty<string>(), Native: true); // members are unknown: keep the full 1C list
        yield return new("менеджер справочника, выгрузка", InMethod("\t|"), "Справочники.Номенклатура.", true, new[] { "НайтиПоКоду" }, Metadata: true);
        yield return new("общий модуль, выгрузка", InMethod("\t|"), "ТестСервер.Пол", true, new[] { "ПолучитьЦену" }, Metadata: true);
        yield return new("реквизиты ссылки, выгрузка", InMethod("\tТовар = Справочники.Номенклатура.НайтиПоКоду(1);\n\t|"), "Товар.", true, new[] { "Артикул", "Производитель" }, Metadata: true);
        yield return new("имена справочников, выгрузка", InMethod("\t|"), "Справочники.", true, new[] { "Номенклатура" }, Metadata: true);
        yield return new("поле запроса, выгрузка", InMethod("\tЗапрос = Новый Запрос(\"ВЫБРАТЬ Т.| ИЗ Справочник.Номенклатура КАК Т\");"), "Ар", true, new[] { "Артикул" }, Metadata: true);
        yield return new("неизвестная переменная", InMethod("\t|"), "Нечто.", null, Array.Empty<string>(), "Нечто.");
        yield return new("точка в комментарии", InMethod("\t// |"), "Таблица.", false, Array.Empty<string>(), "// Таблица.");
        yield return new("точка в числе", InMethod("\tА = |;"), "12.5", false, Array.Empty<string>(), "А = 12.5;");
        yield return new("запрос", InMethod("\tЗапрос = Новый Запрос;\n\t|"), "Запрос.", true, new[] { "Выполнить", "Текст" });
        yield return new("точка внутри скобок", table, "Сообщить(Таблица.", true, new[] { "Колонки" });
        yield return new("список 1С по Ctrl+Space не трогаем", table, "Таблица.{500}{ESC}{CTRL+SPACE}{400}", false, Array.Empty<string>(), Native: true);
        yield return new("вставка Enter", table, "Таблица.Добав{400}{ENTER}", null, Array.Empty<string>(), "Таблица.Добавить()");
        yield return new("быстрые вставки подряд", table, "Таблица.Очис{250}{TAB};{ENTER}Таблица.Колон{250}{TAB}.", true, new[] { "Добавить" }, "Таблица.Колонки.", 30);
        foreach (int pause in new[] { 15, 60, 100, 150 })
            yield return new($"печать сразу после Tab, {pause} мс", table, $"Таблица.Очис{{300}}{{TAB}};{{ENTER}}А=1;", null, Array.Empty<string>(), "Таблица.Очистить();\n\tА=1;", pause);
        yield return new("шаблон вставляется целиком", InMethod("\t|"), "Если{400}{TAB}{900}1=1", null, Array.Empty<string>(), "\tЕсли 1=1 Тогда\n");
        yield return new("шаблон отменяется одним Ctrl+Z", InMethod("\t|"), "Если{400}{TAB}{900}{CTRL+Z}{300}", null, Array.Empty<string>(), "Процедура Проверка()\n\tЕсли\nКонецПроцедуры");
        yield return new("слово с другим регистром отменяется одним Ctrl+Z", table, "Таблица.колон{400}{TAB}{500}{CTRL+Z}{300}", null, Array.Empty<string>(), "\tТаблица.колон\n");
        yield return new("слово отменяется одним Ctrl+Z", table, "Таблица.Колон{400}{TAB}{500}{CTRL+Z}{300}", null, Array.Empty<string>(), "\tТаблица.Колон\n");
        yield return new("ошибка: клиентская функция на сервере", "&НаКлиенте\nПроцедура К()\nКонецПроцедуры\n\n&НаСервере\n" + InMethod("\t|"),
            "ОткрытьФорму(1);", null, Array.Empty<string>(), After: 1200, Hint: "«ОткрытьФорму» недоступно на сервере");
        yield return new("ошибка: серверная функция на клиенте", "&НаКлиенте\n" + InMethod("\t|"),
            "НачатьТранзакцию();", null, Array.Empty<string>(), After: 1200, Hint: "«НачатьТранзакцию» недоступно на клиенте");
        yield return new("предсказание: Tab вставляет", InMethod("\tТаблица = Новый ТаблицаЗначений;|"), "{ENTER}{900}{TAB}{900}Код", null, Array.Empty<string>(),
            "\tТаблица = Новый ТаблицаЗначений;\n\tТаблица.Колонки.Добавить(\"Код\");");
        yield return new("предсказание: блок и курсор внутри", InMethod("\tНачатьТранзакцию();|"), "{ENTER}{900}{TAB}{900}А=1;", null, Array.Empty<string>(),
            "\tПопытка\n\t\tА=1;\n\tЗафиксироватьТранзакцию();".Replace("\n\tЗаф", "\n\t\tЗаф"));
        yield return new("предсказание: одно Ctrl+Z", InMethod("\tТаблица = Новый ТаблицаЗначений;|"), "{ENTER}{900}{TAB}{900}{CTRL+Z}{300}", null, Array.Empty<string>(),
            "\tТаблица = Новый ТаблицаЗначений;\n\t\nКонецПроцедуры");
        yield return new("предсказание: печать убирает", InMethod("\tТаблица = Новый ТаблицаЗначений;|"), "{ENTER}{900}А=1;{TAB}Б=2;", null, Array.Empty<string>(),
            "\tТаблица = Новый ТаблицаЗначений;\n\tА=1;\tБ=2;");
        yield return new("предсказание: Tab без Enter — отступ", InMethod("\tТаблица = Новый ТаблицаЗначений;\n\t|"), "{TAB}{900}А=1;", null, Array.Empty<string>(),
            "\tТаблица = Новый ТаблицаЗначений;\n\t\tА=1;");
        yield return new("предсказание: Esc, затем Tab — отступ", InMethod("\tТаблица = Новый ТаблицаЗначений;|"), "{ENTER}{900}{ESC}{300}{TAB}А=1;", null, Array.Empty<string>(),
            "\tТаблица = Новый ТаблицаЗначений;\n\t\tА=1;");
        foreach (int methods in new[] { 150, 700 }) // 750 and 3500 lines, the caret in the middle
        {
            string part = string.Concat(Enumerable.Range(1, methods / 2).Select(i => $"Процедура Метод{i}(Параметр)\n\tЗначение = Параметр;\n\tСообщить(Значение);\nКонецПроцедуры\n\n"));
            string Long(string body) => part + InMethod(body) + "\n" + part.Replace("Метод", "Другой");
            string size = methods * 5 + " строк";
            yield return new($"длинный модуль, точка, {size}", Long("\tТаблица = Новый ТаблицаЗначений;\n\t|"), "Таблица.", true, new[] { "Колонки" }, Settle: 1500);
            yield return new($"длинный модуль, вставка, {size}", Long("\tТаблица = Новый ТаблицаЗначений;\n\t|"), "Таблица.Колон{600}{TAB}", null, Array.Empty<string>(), "\tТаблица.Колонки\nКонецПроцедуры", Settle: 1500);
            yield return new($"длинный модуль, шаблон, {size}", Long("\t|"), "Если{600}{TAB}{1200}1=1", null, Array.Empty<string>(), "Процедура Проверка()\n\tЕсли 1=1 Тогда\n", Settle: 1500);
            yield return new($"длинный модуль, предсказание, {size}", Long("\tТаблица = Новый ТаблицаЗначений;|"), "{ENTER}{1800}{TAB}{1200}Код", null, Array.Empty<string>(),
                "\tТаблица.Колонки.Добавить(\"Код\");\nКонецПроцедуры", Settle: 1500);
        }
        yield return new("правый край строки с хвостом", InMethod("\tТаблица = Новый ТаблицаЗначений;\n\tА = Таблица|;"), ".", true, new[] { "Количество" }, "Таблица.;");
    }
}
