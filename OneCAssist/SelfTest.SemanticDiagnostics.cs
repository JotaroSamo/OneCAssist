using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void SemanticDiagnosticsChecks()
    {
        const string prefix = "Процедура Печать(Документ, Копии = 1)\nКонецПроцедуры\nПроцедура Тест()\n";
        Problem[] Analyze(string code)
        {
            var model = new ModuleModel(prefix + code + "\nКонецПроцедуры");
            var list = new System.Collections.Generic.List<Problem>();
            SemanticDiagnostics.Check(model, list);
            return list.ToArray();
        }
        Check(Analyze("Печать(1);\nПечать(1,);\nПечать(\n СтрЗаменить(\"а,б\", \",\", \".\"), 2);").Length == 0,
            "аргументы: необязательные, вложенные и многострочные вызовы");
        Check(Analyze("Печать(\n , 2);") is [{ Fix: { Line: 4, Col: 1, Text: "Неопределено" } }],
            "аргументы: пропуск первого параметра и вставка перед запятой");
        Check(Analyze("Печать();") is [{ Fix: { Col: 7, Text: "Неопределено" } }],
            "аргументы: отсутствует обязательный параметр");
        var repeated = Analyze("Печать(); Печать();");
        Check(repeated.Length == 2 && repeated[0].Message == repeated[1].Message &&
            repeated[0].Fix != repeated[1].Fix, "исправления: различать два одинаковых вызова на одной строке");
        Check(Analyze("Печать(1, 2, 3);") is [{ Message: var extra }] && extra.Contains("Лишние аргументы"),
            "аргументы: лишнее значение");
        Check(Analyze("Результат = Печать(1);") is [{ Message: var msg }] && msg.Contains("не возвращает"),
            "процедура в выражении");
        Check(Analyze("Если Истина Тогда\n Возврат;\n Сообщить(1);\nИначе\n Сообщить(2);\nКонецЕсли;") is
            [{ Severity: Severity.Warning, Line: 5, Fix: { Text: "// " } }], "недостижимая строка внутри ветви");
        Check(Analyze("Если Истина Тогда\n Возврат;\nИначе\n Сообщить(2);\nКонецЕсли;\nСообщить(3);").Length == 0,
            "возврат в другой ветви не делает код недостижимым");
        Check(Analyze("Объект.Печать();\nПечать(\n ;").Length == 0, "пропуск чужих методов и незаконченных вызовов");
        Check(Analyze("#Если Клиент Тогда\n Печать();\n#КонецЕсли").Length == 0, "условная компиляция: неоднозначная проверка пропускается");
    }
}
