using System.Linq;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Nav14Checks()
    {
        int ran = 0;
        var stale = new Assistant.WorkerCommand(15, _ => ran += 100);
        var latest = new Assistant.WorkerCommand(16, seq => ran += seq);
        stale.Run(16);
        latest.Run(16);
        Check(ran == 16, "Устаревший переход или исправление не получает номер следующей команды");
        var local = new ModuleModel("Процедура Начало(Сервис)\nСервис.Вызов();\nКонецПроцедуры");
        Check(Assistant.ModulePath(local, 1, "Сервис.Вызов") == null &&
              Assistant.ModulePath(local, 1, "Другой.Вызов")?.First() == "Другой",
              "F12 не принимает локальное имя за общий модуль");
        Check(Assistant.ExportedLine("Процедура Вызов()\nКонецПроцедуры", "Вызов") == null &&
              Assistant.ExportedLine("Процедура Вызов() Экспорт\nКонецПроцедуры", "Вызов") == 0,
              "F12 переходит только на экспортный метод другого модуля");
        string lines = string.Concat(Enumerable.Repeat("Поиск();\n", 501)) + "РедкийПример = Поиск();";
        var disk = WorkspaceIndex.WithEditors(null, new[]
        {
            ("a", "Первый", "Процедура Старое()\nКонецПроцедуры"),
            ("b", "Второй", lines)
        });
        var index = WorkspaceIndex.WithEditors(disk, new[]
        {
            ("a", "Редактор", "Процедура Новое()\r\nПоиск();\r\nКонецПроцедуры"),
            ("c", "Ещё", "Процедура Внешний()\nНовое();\nКонецПроцедуры")
        });
        Check(!index.Find("Старое", false).Any() && disk.Find("Старое", false).Count() == 1 &&
            index.Find("Новое", false).Count() == 2, "Открытый редактор заменяет выгрузку только на время поиска");
        var filtered = index.Find("Поиск", false, include: (h, _) => Assistant.MatchesSearch(h, "РедкийПример")).Take(500).ToArray();
        Check(filtered.Length == 1 && filtered[0].hit.Row == 501, "Поиск фильтрует до ограничения в 500 результатов");
        Check(index.Find("Поиск", true, include: (h, _) => h.Owner == "Внешний")
            .Any(pair => pair.depth == 1), "Фильтр не обрывает цепочку вызовов");
        Check(index.Find("Внешний", false, true, "c").Any(pair => pair.hit.Name == "Поиск" && pair.depth == 1),
            "Переход между несохранёнными модулями в иерархии вызовов");
        Check(!index.Find("Поиск", false, cancelled: () => true).Any(), "Устаревший поиск прерывается");
    }
}
