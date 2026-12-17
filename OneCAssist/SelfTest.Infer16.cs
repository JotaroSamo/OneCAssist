using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Infer16Checks()
    {
        const string source = """
            Процедура Провести()
                СтрокаРег = Движения.Остаток.Добавить();
                СтрокаРег.РесурсОстатка = 1;
                СтрокаРег = Движения.Расход.Добавить();
                СтрокаРег.РесурсРасхода = 2;
                ФормаДанные = Объект;
                ФормаДанные.ДатаСдачи = Дата;
                Реквизиты = ЭтотОбъект;
                Реквизиты.КодЗаказа = 10;
                Поля = Элементы;
                Поля.ПолеВвода.Видимость = Истина;
                Группа = Справочники;
                Группа.Адреса.НайтиПоКоду("1");
                Менеджеры = Документы;
                Менеджеры.Заказ.СоздатьДокумент();
            """;
        string before = source + "\n\t";
        var engine = new CompletionEngine();
        engine.SetModel(new ModuleModel(before + "// КАРЕТКА\nКонецПроцедуры"));
        Expect(engine, before, "Объект.ДатаС", "ДатаСдачи");
        Expect(engine, before, "ЭтотОбъект.КодЗ", "КодЗаказа");
        Expect(engine, before, "Элементы.Поле", "ПолеВвода");
        Expect(engine, before, "Справочники.Ад", "Адреса");
        Expect(engine, before, "Документы.Зак", "Заказ");
        Expect(engine, before, "Движения.Остаток.Добавить().Рес", "РесурсОстатка");
        NotExpect(engine, before, "Движения.Расход.Добавить().Рес", "РесурсОстатка");
        NotExpect(engine, before, "Движения.Другой.Добавить().Рес", "РесурсРасхода");
        Expect(engine, before, "СтрокаРег.Рес", "РесурсРасхода");
        NotExpect(engine, before, "СтрокаРег.Рес", "РесурсОстатка");
        const string shadowed = "Процедура Тест(Элементы)\nЭлементы.ЧужоеПоле = 1;\nКонецПроцедуры\nПроцедура Новая()\n\t";
        engine.SetModel(new ModuleModel(shadowed + "// КАРЕТКА\nКонецПроцедуры"));
        NotExpect(engine, shadowed, "Элементы.Чуж", "ЧужоеПоле");
        const string ambiguous = "Процедура Тест(Флаг)\nЕсли Флаг Тогда\nМ = Движения.А.Добавить();\nИначе\nМ = Движения.Б.Добавить();\nКонецЕсли;\nМ.Неясно = 1;\n\t";
        engine.SetModel(new ModuleModel(ambiguous + "// КАРЕТКА\nКонецПроцедуры"));
        NotExpect(engine, ambiguous, "Движения.А.Добавить().Не", "Неясно");
        const string posting = """
            Перем Глобальная;
            Процедура ОбработкаПроведения(Отказ, Режим)
                Локальная = 1;
                Для Каждого Позиция Из Товары Цикл
                    М = Движения.Продажи.Добавить();
                    М.Контрагент = Поставщик;
                    М.Период = Дата;
                    М.Склад = Склад;
                    М.Статус = Отказ;
                    М.Режим = Глобальная;
                    М.Код = Локальная;
                    М.Набор = ПараметрыСеанса;
                КонецЦикла;
            """;
        engine.SetModel(new ModuleModel(posting + "\n\t// КАРЕТКА\nКонецПроцедуры"));
        foreach (string field in new[] { "Дата", "Склад", "Поставщик", "Товары" })
            Expect(engine, posting + "\n\t", "ЭтотОбъект." + field[..2], field);
        foreach (string other in new[] { "Глобальная", "Локальная", "Отказ", "ПараметрыСеанса", "Контрагент" })
            NotExpect(engine, posting + "\n\t", "ЭтотОбъект.", other);
        const string early = "Процедура Тест()\n\t";
        engine.SetModel(new ModuleModel(early + "// КАРЕТКА\nМ = Движения.А.Добавить();\nМ.Позже = 1;\nКонецПроцедуры"));
        NotExpect(engine, early, "М.Поз", "Позже");
        Expect(engine, early, "Движения.А.Добавить().Поз", "Позже");
        NotExpect(engine, early, "М.Поз", "Позже");
    }
}
