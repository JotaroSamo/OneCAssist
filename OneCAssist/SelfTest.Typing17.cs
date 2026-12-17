using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Typing17Checks()
    {
        static TypingRules.Edit? Enter(string line, string follow = "", bool semicolon = true, bool blocks = true) =>
            TypingRules.Plan(new ModuleModel(line + "\n\t" + follow), 1, 1, '\n', semicolon, blocks);
        static TypingRules.Edit? Pair(string left, string right = "") =>
            TypingRules.Plan(new ModuleModel(left + right), 0, left.Length, left[^1], false, false);
        Check(TypingRules.ChangedByKey("Х", "", "Х\n\t", "", '\n') &&
              TypingRules.ChangedByKey("Х", "", "Х(", "", '(') &&
              !TypingRules.ChangedByKey("Х", "", "Х(", ")", '(') &&
              !TypingRules.ChangedByKey("А", "", "Б\n", "", '\n'),
              "автоввод: только подтверждённое одиночное нажатие");
        Check(Pair("Вызов(")?.Text == ")" && Pair("А[")?.Text == "]" &&
              Pair("Х = \"")?.Text == "\"", "автоввод: парные символы");
        Check(Pair("А(", ")") == null && Pair("// Б[") == null && Pair("Х = \"(") == null &&
              Pair("|ВЫБРАТЬ (") == null && Pair("Х = \"А\"") == null, "автоввод: защита комментариев, строк и готовой пары");
        Check(Enter("А = 1", "\nКонецПроцедуры") is { Text: ";", Line: 0, Col: 5, TargetCol: 1 } &&
              Enter("Ф.Вызов()")?.Text == ";" && Enter("А = Новый Массив")?.Text == ";",
              "автоввод: завершение присваивания и вызова");
        Check(Enter("А = 1;") == null && Enter("А = 1 // конец") == null && Enter("А = 1", "\n+ 2") == null &&
              Enter("А = Вызов(]") == null && Enter("А = 1", semicolon: false) == null && Enter("А =") == null,
              "автоввод: нет дубля, исправления обрывков и продолжений выражения");
        Check(Enter("Если Есть Тогда")?.Text == "\nКонецЕсли;" &&
              Enter("\tПока Есть Цикл")?.Text == "\t\n\tКонецЦикла;" &&
              Enter("Процедура Тест()")?.Text == "\nКонецПроцедуры" &&
              Enter("Функция Тест() Экспорт")?.Text == "\nКонецФункции", "автоввод: закрытие пустых блоков");
        Check(Enter("Если Есть Тогда", "\nКонецЕсли;") == null && Enter("Если Есть Тогда", blocks: false) == null &&
              Enter("Если (Есть Тогда") == null && Enter("Для Каждого А Из Б Цикл", "\nА = 1;") == null,
              "автоввод: отказ для существующего и незавершённого блока");
    }
}
