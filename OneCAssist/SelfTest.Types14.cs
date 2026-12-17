using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Types14Checks()
    {
        const string source = """
            Функция СоздатьПоля(Флаг)
                Если Флаг Тогда
                    Возврат Новый Структура(
                        "Артикул,Цена");
                КонецЕсли;
                Данные = Новый Структура("Код");
                Данные.Вставить(
                    "Артикул", 1);
                Возврат Данные;
            КонецФункции

            Функция СтрокиЗаказа()
                Т = Новый Массив;
                Т = Новый ТаблицаЗначений;
                К = Т.Колонки.Добавить(
                    "НомерЗаказа");
                Т.Колонки.Вставить(0, "Предоплата");
                Возврат Т;
            КонецФункции

            Процедура Проверить()
                Запись = СоздатьПоля(Истина);
                СтрокаЗаказа = СтрокиЗаказа().Добавить();
            """;
        var engine = new CompletionEngine();
        engine.SetModel(new ModuleModel(source + "\n\t// КАРЕТКА\nКонецПроцедуры"));
        string before = source + "\n\t";
        Expect(engine, before, "Запись.Арт", "Артикул");
        NotExpect(engine, before, "Запись.Цен", "Цена");
        NotExpect(engine, before, "Запись.Код", "Код");
        Expect(engine, before, "СтрокаЗаказа.Ном", "НомерЗаказа");
        Expect(engine, before, "СтрокаЗаказа.Пре", "Предоплата");

        var partial = new ModuleModel("""
            Функция Создать()
                Значение = Создать();
                Возврат Значение;
            КонецФункции

            Функция Параметры()
                Стр = Новый Структура(
                    "Обрыв
                Возврат Стр;
            КонецФункции
            """);
        Check(partial.ResolveExpr("Создать()", null, 0) == null, "тип рекурсивного результата не угадывается");
        Check(partial.ResolveExpr("Параметры()", null, 0)?.Extra == null, "оборванный литерал не добавляет ключ");
    }
}
