using System;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.Metadata;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Search17Checks()
    {
        var taps = new Assistant.ShiftTaps();
        bool Tap(int window, long time, int hold = 30)
        {
            taps.Down(Keys.LShiftKey, new IntPtr(window), time);
            return taps.Up(Keys.LShiftKey, new IntPtr(window), time + hold);
        }
        Check(!Tap(1, 0) && Tap(1, 180), "двойной Shift: два коротких нажатия");
        Check(!Tap(1, 300) && !Tap(2, 400) && !Tap(2, 1000), "двойной Shift: смена окна и пауза");
        taps.Reset();
        Check(!Tap(2, 1100) && !Tap(2, 1200, 500), "двойной Shift: сброс и удержание");
        var source = string.Join("\n", Enumerable.Range(0, 505).Select(i => $"Процедура Метод{i}()\nКонецПроцедуры"))
            + "\nФункция Метод()\nМетод();\nКонецФункции";
        var index = WorkspaceIndex.WithEditors(null, new[] { ("a", "Модуль", source) });
        var rows = Assistant.SymbolRows(index, null, null, "метод", () => false).items;
        Check(rows.Count == 500 && rows[0].Text == "Метод" && rows[0].Line == 1010 &&
            rows[0].Preview?.Subtitle == "Модуль", "методы: точное совпадение за лимитом и строка объявления");
        Check(Assistant.SymbolRows(index, null, null, "", () => true).items.Count == 0, "поиск символов: отмена");
        var live = LiveCatalog.Parse(new() { new("База", true, true), new("Общие", false, true),
            new("Константы", false, false), new("Справочники", true, true), new("Валюты", false, true),
            new("Документы", false, true) });
        var objects = Assistant.SymbolRows(index, null, live, "Валюты", () => false).items;
        Check(objects.Count == 1 && objects[0].Preview?.Title == "Справочники.Валюты", "поиск объектов из дерева 1С");
        Check(Assistant.SymbolRows(index, null, live, "dfk", () => false).items.SingleOrDefault()?.Text == "Валюты",
            "поиск объекта при неверной раскладке");
        var shortIndex = WorkspaceIndex.WithEditors(null, new[] { ("m", "Новый", "Процедура Раз()\nРаз();\nКонецПроцедуры\n// Процедура Два()") });
        Check(Assistant.SymbolRows(shortIndex, null, null, "", () => false).items.Count == 1,
            "поиск методов исключает вызовы и комментарии");
    }
}
