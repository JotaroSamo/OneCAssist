using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Diag14Checks()
    {
        var fixes = Diagnostics.Check(new ModuleModel("Если А&&Б || В Тогда\nТ = \"&&\"; // ||\nКонецЕсли;"))
            .Where(p => p.Message.StartsWith("В BSL используйте")).ToList();
        Check(fixes.Count == 2 && fixes[0].Fix is { Col: 6, EndCol: 8, Text: " И " } &&
            fixes[1].Fix is { Text: "ИЛИ" }, "Alt+Enter для логических операторов с сохранением пробелов");
        const string loop = """
            Процедура Проверить()
                З = Новый Запрос;
                Для Каждого Элемент Из З.Выполнить().Выгрузить() Цикл
                    Если Элемент.Флаг Тогда
                        Результат = З.Выполнить();
                    КонецЕсли;
                    Объект.Выполнить();
                КонецЦикла;
                З.Выполнить();
            КонецПроцедуры
            """;
        var hints = Diagnostics.Check(new ModuleModel(loop)).Where(p => p.Message.Contains("Запрос в цикле")).ToList();
        Check(hints.Count == 1 && hints[0] is { Line: 4, Severity: Severity.Hint, Fix: null },
            "производительность — выполнение запроса только в теле цикла");
        const string batch = "ВЫБРАТЬ Т.Код, ЕСТЬNULL(Т.Имя, \";\") КАК Название ПОМЕСТИТЬ ВТ ИЗ Справочник.Товары КАК Т; ";
        const string select = batch + "ВЫБРАТЬ Т.";
        var fields = QueryCompletion.Pool(select, select + " ИЗ ВТ КАК Т; ВЫБРАТЬ Т.Лишнее ИЗ Б КАК Т", null, null);
        Check(fields.Select(f => f.Text).Order().SequenceEqual(new[] { "Код", "Название" }),
            "поля временной таблицы с псевдонимом ниже каретки и повтором имени в пакете");
        Check(QueryCompletion.Pool(batch + "УНИЧТОЖИТЬ ВТ; ВЫБРАТЬ ВТ.", null, null).Count == 0,
            "после УНИЧТОЖИТЬ поля временной таблицы исключены");
        Check(QueryCompletion.Pool(batch + "ВЫБРАТЬ ВТ.", null, null).Any(c => c.Text == "Код"),
            "обращение к временной таблице без псевдонима");
    }
}
