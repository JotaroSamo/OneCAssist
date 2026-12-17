using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Hints17Checks()
    {
        const string example = """
            Процедура Тест(Аргумент)
                Лишнее = 1;
                Лишнее = 2;
                Аргумент = 10;
                Значения = Новый Массив;
                Значения.Добавить(Аргумент);
                Объект.Лишнее = 0; // Лишнее
                Сообщить("Лишнее");
            КонецПроцедуры
            """;
        var model = new ModuleModel(example);
        var hints = Diagnostics.Check(model, unusedLocals: true).Where(p => p.Message.Contains("не читается")).ToList();
        Check(hints.Count == 1 && hints[0].Line == 1 && hints[0].Fix == null,
            "Неиспользуемые локальные: повторная запись, одноимённый реквизит и комментарии");
        Check(!Diagnostics.Check(model, unusedLocals: false).Any(p => p.Message.Contains("не читается")),
            "Неиспользуемые локальные: настройка отключена");
        Check(!Diagnostics.Check(new ModuleModel(example.Replace("Сообщить", "Выполнить")), unusedLocals: true)
            .Any(p => p.Message.Contains("не читается")), "Неиспользуемые локальные: динамический код");
        Check(Assistant.LocalTypeNote(model, 5, 6) == "Значения  ·  Массив" &&
            Assistant.LocalTypeNote(model, 6, 12) == null && Assistant.LocalTypeNote(model, 7, 16) == null,
            "Тип у каретки: только связанные имена, без реквизитов и строк");
    }
}
