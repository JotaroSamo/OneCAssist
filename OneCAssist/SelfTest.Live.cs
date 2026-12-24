using System.Collections.Generic;
using System.Linq;
using OneCAssist.Metadata;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void LiveChecks()
    {
        Check(LiveTest.Status(0, 0) == 2, "Live: нет доступных редакторов — пропуск");
        Check(LiveTest.Status(1, 0) == 0 && LiveTest.Status(1, 1) == 1 && LiveTest.Status(0, 1) == 1,
            "Live: ошибка даже одного редактора не скрывается");
        Check(LiveTest.Consistent("А\r\nБ", "А\n", "Б") && LiveTest.Consistent("", "", ""),
            "Live: окончания строк и пустой документ");
        Check(!LiveTest.Consistent("АБ", "Б", "А") && !LiveTest.Consistent("АБ", "", ""),
            "Live: обнаружить несовпадение контекста и текста");
        var rows = new List<LiveCatalog.Row>
        {
            new("Конфигурация", true, true), new("Общие", false, true), new("Константы", false, true),
            new("Перечисления", true, true), new("Виды", true, true), new("Значения", false, true),
            new("Формы", false, false), new("Команды", false, false), new("Макеты", false, false),
            new("Статусы", false, true), new("Отчеты", false, true)
        };
        var closed = LiveCatalog.Parse(rows);
        Check(closed.Members("Перечисления").Select(c => c.Text).SequenceEqual(["Виды", "Статусы"]) &&
            !closed.EnumValues("Виды").Any(), "Live: раскрытое перечисление не скрывает следующее");
        rows[5] = new("Значения", true, true);
        rows.InsertRange(6, [new("Первый", false, false), new("Второй", false, false)]);
        rows[11] = new("Статусы", false, false);
        var open = LiveCatalog.Parse(rows);
        Check(open.EnumValues("виды").SequenceEqual(["Первый", "Второй"]) && !open.EnumValues("Статусы").Any() &&
            open.Members("Перечисления").Length == 2 && !open.SameAs(closed), "Live: значения привязаны к своему перечислению");
        rows.RemoveAt(8);
        var incomplete = LiveCatalog.Parse(rows);
        Check(!incomplete.EnumValues("Виды").Any() && incomplete.Members("Перечисления").Length == 1,
            "Live: нарушенные границы секций не превращают дочерние элементы в перечисления");
    }
}
