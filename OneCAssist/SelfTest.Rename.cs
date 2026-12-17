using System.Collections.Generic;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void RenameChecks()
    {
        const string header = "Процедура Рассчитать(Ответ, Данные) Экспорт\nКонецПроцедуры\nПроцедура Тест()\n";
        const string footer = "\nКонецПроцедуры";
        RenamePlan? Handler(string body) =>
            Navigation.Rename(new ModuleModel(header + body + footer), 0, "Рассчитать", false, "Посчитать").plan;
        Check(Handler(" Оповещение = Новый ОписаниеОповещения(\"Рассчитать\", ДругойОбъект);")?.Count == 1,
            "переименование: чужой обработчик остаётся прежним");
        Check(Handler(" Оповещение = Новый ОписаниеОповещения(\n   \"Рассчитать\", ЭтотОбъект);") is { Count: 2 } handler
            && handler.NewLines[4].Contains("\"Посчитать\""), "переименование: многострочное оповещение");
        Check(Handler(" // ОписаниеОповещения(\"Рассчитать\", ЭтотОбъект)\n А = \"Рассчитать\";")?.Count == 1,
            "переименование: комментарии и обычные строки");
        const string start = "Процедура Тест()\n Сумма = 1;\n";
        var m = new ModuleModel(start + " Цена = Объект.\n Сумма + Сумма;" + footer);
        var plan = Navigation.Rename(m, 1, "Сумма", false, "Итог").plan;
        Check(plan is { Count: 2 } && plan.NewLines[2] == " Сумма + Итог;", "переименование: реквизит после переноса");
        var region = new ModuleModel(start + " #Область Сумма\n Сообщить(Сумма);\n #КонецОбласти" + footer);
        Check(Navigation.Rename(region, 1, "Сумма", false, "Итог").plan is { Count: 2 } r &&
            r.NewLines[1] == " #Область Сумма", "переименование: область не является переменной");
        var parms = new ModuleModel("Процедура Тест(Первый,\n Второй)\n Сообщить(Второй);" + footer);
        Check(Navigation.Definition(parms, 2, "Второй", false) is { Line: 1, Col: 1 }, "переход к параметру на второй строке");
        var selected = new HashSet<(int, int)> { (1, 1) };
        Check(Navigation.Rename(m, 1, "Сумма", false, "Итог", selected).plan is { Count: 1, From: 1, To: 1 },
            "предпросмотр: применяются только выбранные места");
        selected.Clear();
        Check(Navigation.Rename(m, 1, "Сумма", false, "Итог", selected).plan == null,
            "предпросмотр: нельзя снять выбор с объявления");
    }
}
