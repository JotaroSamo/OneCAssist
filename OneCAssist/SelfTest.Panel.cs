using System.Linq;
using OneCAssist.Completion;
using OneCAssist.UI;

namespace OneCAssist;

internal static partial class SelfTest
{
    /// <summary>Demo module of the side panel: also drawn by --preview.</summary>
    internal const string PanelModule =
        "#Область ОбработчикиЭлементов\n\n&НаКлиенте\nПроцедура ТоварыКоличествоПриИзменении(Элемент)\n    ОбновитьИтог();\nКонецПроцедуры\n\n#КонецОбласти\n\n" +
        "#Область Служебные\n\n&НаСервере\nПроцедура ЗаполнитьТовары(Отбор) Экспорт\n    Перем Лишняя;\n    Если Отбор = Неопределено Тогда\n        Возврат\n    КонецЕсли;\n" +
        "    ОткрытьФорму(\"Обработка.Подбор.Форма\");\nКонецПроцедуры\n\n&НаКлиенте\nПроцедура ОбновитьИтог()\n    Итог = ОбщийИтог(Объект.Товары);;\nКонецПроцедуры\n\n" +
        "&НаКлиентеНаСервереБезКонтекста\nФункция ОбщийИтог(Строки)\n    Возврат Строки.Итог(\"Сумма\");\nКонецФункции\n\n#КонецОбласти\n";

    private static void PanelChecks()
    {
        var m = new ModuleModel(PanelModule);
        var list = PanelModel.Methods(m);
        Check(list.Count == 4 && list[0].Region == "ОбработчикиЭлементов" && list.Skip(1).All(x => x.Region == "Служебные"), "панель: методы по областям");
        Check(list[0] is { Client: true, Server: false } && list[1] is { Client: false, Server: true, Export: true } && list[3] is { Client: true, Server: true },
            "панель: метки клиента и сервера");
        Check(PanelModel.MethodAt(list, list[1].Line + 2) == 1 && PanelModel.MethodAt(list, 0) == -1, "панель: метод под курсором");
        var problems = PanelModel.Problems(m, Diagnostics.Check(m));
        Check(problems.Count > 1 && problems[0].Problem.Severity == Severity.Error && problems.Any(p => p.Method == "ЗаполнитьТовары"), "панель: сначала ошибки, с именем метода");
        Check(PanelModel.Methods(new ModuleModel("Процедура А()\nКонецПроцедуры\n#КонецОбласти\n#Область\n#Область Б\nФункция В(")).Count == 2, "панель: недописанные области и метод");
        Check(PanelModel.Methods(new ModuleModel("Процедура А()\nКонецПроцедуры"))[0] is { Client: false, Server: false, Region: "" }, "панель: общий модуль без меток");
        Check(PanelModel.Count(1, "а", "б", "в") == "1 а" && PanelModel.Count(3, "а", "б", "в") == "3 б" && PanelModel.Count(11, "а", "б", "в") == "11 в" &&
              PanelModel.Count(22, "а", "б", "в") == "22 б", "панель: склонение числа проблем");
        Check(PanelDock.Delta(1000, 2560, 352, false, 0) == 0 && PanelDock.Delta(2560, 2560, 352, false, 0) == -352 &&
              PanelDock.Delta(2208, 2560, 45, false, 352) == 307 && PanelDock.Delta(2208, 2560, 45, true, 0) == 307 &&
              PanelDock.Delta(1500, 2560, 45, false, 100) == 100, "панель: ширина окна 1С меняется, только если нет места, и возвращается");
        Check(Settings.ValidLetters("FBUMERDGHJ") == "FBUMERDGHJP" && Settings.ValidLetters("PBUMERDGHJ") == "PBUMERDGHJ-", "сочетания: настройки прежней версии сохраняются");
    }
}
