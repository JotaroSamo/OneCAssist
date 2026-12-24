using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void AwaitChecks()
    {
        const string before = "&НаКлиенте\nАсинх Функция Данные()\n\tРезультат = Новый Структура(\"Код, Имя\");\n\tВозврат Результат;\nКонецФункции\n\n" +
            "&НаКлиенте\nАсинх Процедура Проверка()\n\tФайлы = Ждать НайтиФайлыАсинх(Путь);\n\tСоединение = Новый HTTPСоединение(Сервер);\n" +
            "\tОтвет = Ждать Соединение.ПолучитьАсинх(Запрос);\n\tСвои = Ждать Данные();\n\tЧужие = Ждать Неизвестно.ПолучитьАсинх(Запрос);\n" +
            "\tВопрос = Ждать ВопросАсинх(\"?\", РежимДиалогаВопрос.ДаНет);\n\tОбещано = НайтиФайлыАсинх(Путь);\n\tНедо = Ждать ;\n\t";
        var engine = new CompletionEngine();
        engine.SetModel(new ModuleModel(before + "\nКонецПроцедуры"));
        Expect(engine, before, "Файлы.Кол", "Количество");
        Expect(engine, before, "Ответ.", "КодСостояния");
        Expect(engine, before, "Свои.", "Имя");
        NotExpect(engine, before, "Чужие.", "КодСостояния");
        NotExpect(engine, before, "Вопрос.", "Количество");
        NotExpect(engine, before, "Обещано.", "Количество");
        NotExpect(engine, before, "Недо.", "Количество");
    }
}
