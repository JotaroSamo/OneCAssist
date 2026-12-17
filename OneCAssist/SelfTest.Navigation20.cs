using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Navigation20Checks()
    {
        var m = new ModuleModel("""
            Перем Остаток;
            Процедура Показать()
                Сообщить(Остаток);
            КонецПроцедуры
            Процедура Проверить(
                Знач остаток)
                Сообщить(Остаток);
                Сообщить(Данные.Остаток);
            КонецПроцедуры
            """);
        Check(Navigation.Usages(m, 2, "Остаток", false).Select(u => u.Line).SequenceEqual([0, 2]),
            "Использования переменной модуля исключают одноимённый параметр другого метода");
        Check(Navigation.Usages(m, 6, "Остаток", false).Select(u => u.Line).SequenceEqual([5, 6]) &&
              Navigation.Usages(m, 7, "Остаток", true) is [{ Line: 7 }],
            "Использования параметра и реквизита с одинаковым именем разделены");
    }
}
