using System;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Extraction19Checks()
    {
        static EditorEdit? Extract(string code, string selected) =>
            EditorEdits.Plan(new ModuleModel(code), code.IndexOf(selected, StringComparison.Ordinal),
                selected.Length, EditCommand.Method, out _);

        const string body = "Статус = 1;\nОбработать();";
        const string guarded = "Процедура Тест()\nПопытка\nЕсли Истина Тогда\n" + body +
            "\nКонецЕсли;\nИсключение\nСообщить(Статус);\nКонецПопытки;\nКонецПроцедуры";
        Check(Extract(guarded, body) == null &&
              Extract(guarded.Replace("Попытка", "Try").Replace("Исключение", "Except")
                  .Replace("КонецПопытки", "EndTry"), body) == null,
            "Извлечение: исключение не должно скрывать присвоенное значение");
        Check(Extract(guarded, "Статус = 1;")?.Replacement.Contains("Статус = НовыйМетод();") == true &&
              Extract("Процедура Тест()\n" + body + "\nСообщить(Статус);\nКонецПроцедуры", body) != null,
            "Извлечение: результат в последнем операторе или вне попытки");
    }
}
