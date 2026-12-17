using System;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Edits18Checks()
    {
        static EditorEdit? Edit(string code, string selected, EditCommand cmd) =>
            EditorEdits.Plan(new ModuleModel(code), code.IndexOf(selected, StringComparison.Ordinal), selected.Length, cmd, out _);
        const string body = "Процедура Тест(Цена)\n\tСумма = Цена + 1; // итого\n\tПоказать(Сумма);\nКонецПроцедуры";
        Check(Edit("А\nБ\nВ", "Б\n", EditCommand.Duplicate)?.Replacement == "Б\nБ" &&
              Edit("А\nБ\nВ", "Б\n", EditCommand.Up)?.Replacement == "Б\nА" &&
              Edit("А\nБ\nВ", "Б", EditCommand.Down)?.Replacement == "В\nБ" &&
              Edit("А", "А", EditCommand.Down) == null, "Правки: строки и границы");
        Check(Edit(body, "Цена + 1", EditCommand.Variable)?.Replacement ==
              "\tНовоеЗначение = Цена + 1;\n\tСумма = НовоеЗначение; // итого", "Извлечение выражения");
        Check(Edit(body, "Цена +", EditCommand.Variable) == null &&
              Edit(body, "итого", EditCommand.Variable) == null, "Извлечение: пропуск неполного выражения");
        var result = Edit(body, "Сумма = Цена + 1; // итого", EditCommand.Method);
        Check(result != null && result.Replacement.Contains("Сумма = НовыйМетод(Цена);") &&
              result.Replacement.Contains("Функция НовыйМетод(Цена)") && result.Replacement.Contains("Возврат Сумма;"), "Извлечение метода: вход и результат");
        Check(Edit(body, "Показать(Сумма);", EditCommand.Method)?.Replacement.Contains("Процедура НовыйМетод(Сумма)") == true,
            "Извлечение процедуры: передача переменной");
        Check(Edit(body, "Показать", EditCommand.Create)?.Replacement.Contains("Процедура Показать(Сумма)") == true &&
              Edit(body.Replace("Показать", "Сообщить"), "Сообщить", EditCommand.Create) == null &&
              Edit(body.Replace("Показать", "Х = Новый ТипДанных"), "ТипДанных", EditCommand.Create) == null &&
              Edit(body.Replace("Показать", "Имя.Показать"), "Показать", EditCommand.Create) == null, "Создание отсутствующего метода: локальный вызов");
        const string lines = "\tА = 1;\n\tБ = 2;\n";
        const string dynamic = "Процедура Т(Цена)\nСумма = Вычислить(\"Цена + 1\");\nСообщить(Сумма);\nКонецПроцедуры";
        Check(Edit(dynamic, "Сумма = Вычислить(\"Цена + 1\");", EditCommand.Method) == null &&
              Edit("Процедура Т()\nСумма = 1;\nСообщить(Eval(\"Сумма\"));\nКонецПроцедуры", "Сумма = 1;", EditCommand.Method) == null,
              "Извлечение: динамическое чтение до и после границы нового метода");
        Check(Edit("Процедура Тест()\n" + lines + "Сообщить(А+Б);\nКонецПроцедуры", lines, EditCommand.Method) == null &&
              Edit(body, "Сумма = Цена", EditCommand.Method) == null, "Извлечение: неоднозначный результат или обрыв строки");
    }
}
