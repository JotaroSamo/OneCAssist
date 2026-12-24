using System.Linq;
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
        string[] Sides(string text) => Diagnostics.Check(new ModuleModel(text)).Where(p => p.Message.Contains("недоступ")).Select(p => $"{p.Line + 1}: {p.Message}").ToArray();
        const string end = "\nКонецПроцедуры\n";
        Check(Sides("&НаСервере\nПроцедура А()\n\tОткрытьФорму(\"Ф\");\n\tО = Новый ОписаниеОповещения(\"Б\", 1);" + end) is [var s1, var s2] &&
              s1.StartsWith("3: «ОткрытьФорму» недоступно на сервере") && s2.StartsWith("4: Тип «ОписаниеОповещения» недоступен на сервере"),
              "клиент/сервер: клиентские функции и типы на сервере");
        Check(Sides("&НаКлиенте\nПроцедура А()\n\tНачатьТранзакцию();\n\tД = ТекущаяДатаСеанса();\n\tВ = Перечисления.Виды.Товар;" + end) is [_, var s3, var s4] &&
              s3.StartsWith("4: «ТекущаяДатаСеанса» недоступно на клиенте") && s4.Contains("ПредопределенноеЗначение"),
              "клиент/сервер: серверные функции на клиенте");
        Check(Sides("&НаКлиентеНаСервереБезКонтекста\nПроцедура А()\n\tПоказатьВопрос(1, \"?\", 1);\n\tРольДоступна(\"Р\");" + end).Length == 2,
              "клиент/сервер: общий код обязан работать с обеих сторон");
        Check(Sides("&НаКлиенте\nПроцедура А(Метаданные)\n\tОткрытьФорму(\"Ф\");\n\tБ = Метаданные.Имя;\n\tОбъект.Вопрос();\n#Если ТолстыйКлиентУправляемоеПриложение Тогда\n\tНачатьТранзакцию();\n#КонецЕсли" + end +
              "&НаСервере\nПроцедура Б()\n\tНачатьТранзакцию();\n\tОповестить();" + end + "&НаСервере\nПроцедура Оповестить()" + end).Length == 0,
              "клиент/сервер: свои методы и переменные, #Если и верный контекст — не ошибка");
        var attribute = Diagnostics.Check(new ModuleModel("&НаКлиенте\nПроцедура А()\n\tЗадачи.Очистить();\n\tСправочники.Т.НайтиПоКоду(1);" + end)).Where(p => p.Message.Contains("недоступ")).ToArray();
        Check(attribute is [{ Severity: Severity.Warning }, { Severity: Severity.Error }], "клиент/сервер: имя, похожее на реквизит формы, — предупреждение");
        Check(Sides("Процедура А()\n\tОткрытьФорму(\"Ф\");\n\tНачатьТранзакцию();" + end).Length == 0, "клиент/сервер: модуль без директив не проверяем наугад");
        Check(Analyze("#Если Клиент Тогда\n Печать();\n#КонецЕсли").Length == 0, "условная компиляция: неоднозначная проверка пропускается");
    }
}
