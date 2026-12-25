using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Quality18Checks()
    {
        const string test = """
            Процедура Тест()
                Строки = Новый Массив;
                Строки.Выполнить();
                Строки = Новый Запрос;
                Строки.Выполнить();
                Попытка
                    Ф();
                Исключение
                КонецПопытки;
                Для Каждого К Из Коды Цикл
                    Ссылка = Справочники.Товары.НайтиПоКоду(К);
                КонецЦикла;
            КонецПроцедуры
            """;
        var issues = Diagnostics.Check(new ModuleModel(test));
        Check(issues.Count(p => p.Message.StartsWith("Проверьте тип")) == 1, "типы: повторное присваивание меняет доступность методов");
        Check(issues.Any(p => p.Message.StartsWith("Пустая обработка")), "стандарты: пустая обработка исключения");
        Check(issues.Any(p => p.Message.StartsWith("Поиск в базе")), "производительность: поиск по коду в цикле");
        Check(!Diagnostics.Check(new ModuleModel(test.Replace("Исключение", "Исключение\n// осознанно")))
            .Any(p => p.Message.StartsWith("Пустая обработка")), "стандарты: комментарий в исключении");
        const string block = "А = 10;\nБ = 20;\nВ = 30;\nГ = 40;\nД = 50;\n";
        Check(Diagnostics.Check(new ModuleModel(block + block)).Count(p => p.Message.StartsWith("Повтор кода")) == 1 &&
              !Diagnostics.Check(new ModuleModel(block + block.Replace("20", "22"))).Any(p => p.Message.StartsWith("Повтор кода")),
              "дубликаты: пять одинаковых строк, литералы существенны");
        const string three = "А = 10;\nБ = 20;\nВ = 30;\n";
        Check(!Diagnostics.Check(new ModuleModel(three + "Ф();\n" + three)).Any(p => p.Message.StartsWith("Повтор кода")), "дубликаты: три строки — ещё не повод выделять метод");
        var model = new ModuleModel("Если А&&Б || В Тогда\nТ = \"&&\";; // ||\nКонецЕсли;");
        var plan = QualityChecks.Plan(model, Diagnostics.Check(model));
        Check(plan != null && plan.MoveColumn(0, 6) == 6 && plan.MoveColumn(0, 7) == 9 &&
            plan.MoveColumn(0, 8) == 9 && plan.MoveColumn(0, 13) == 15 &&
            plan.MoveColumn(1, 13) == 12 && plan.MoveColumn(2, 4) == 4,
            "пакетная правка: курсор до, внутри и после замен, удаление и чужая строка");
        Check(plan is { Changes.Length: 3, First: 0, Last: 1 } &&
            plan.After == "Если А И Б ИЛИ В Тогда\nТ = \"&&\"; // ||", "пакетная правка: несколько замен, строки и комментарии сохранены");
        Check(QualityChecks.Plan(model, new[] { new Problem(1, 5, Severity.Error, "", new QuickFix("", 1, 5, 7, "И")),
            new Problem(0, 0, Severity.Error, "", new QuickFix("", 0, 0, 0, ";")) }) == null,
            "пакетная правка: исключены изменения литералов и неоднозначные вставки");
        var partial = QualityChecks.PlanChanges(model, plan!.Changes.Skip(1).Take(1));
        Check(partial is { First: 0, Last: 0, After: "Если А&&Б ИЛИ В Тогда" } &&
            partial.MoveColumn(0, 13) == 14 && partial.MoveColumn(1, 13) == 13,
            "пакетная правка: только выбранный оператор влияет на текст, диапазон и курсор");
        Check(QualityChecks.PlanChanges(model, plan.Changes.Take(0)) == null,
            "пакетная правка: пустой выбор не меняет модуль");
        foreach (string input in new[] { "Если А===Б &&& В Тогда", "Х = \"текст\n\n  |&& ;; ==" })
        {
            var broken = new ModuleModel(input);
            Check(QualityChecks.Plan(broken, Diagnostics.Check(broken)) == null,
                "пакетная правка: пропустить неоднозначный фрагмент " + input.Split('\n')[0]);
        }
    }
}
