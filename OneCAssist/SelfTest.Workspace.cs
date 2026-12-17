using System;
using System.IO;
using System.Linq;
using OneCAssist.Metadata;
using OneCAssist.Completion;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void WorkspaceChecks()
    {
        var root = Directory.CreateTempSubdirectory("OneCAssist-index-");
        try
        {
            string path = Path.Combine(root.FullName, "Первый.bsl");
            string other = Path.Combine(root.FullName, "Другой.bsl");
            File.WriteAllText(path, "Процедура Первый()\n Второй(); // Второй()\nКонецПроцедуры");
            File.WriteAllText(other, "Procedure Второй()\n Стр = \"Первый()\";\n Первый\n ();\nEndProcedure");
            var idx = WorkspaceIndex.Load(root.FullName);
            Check(idx.Find("второй", false).Count() == 2, "индекс: объявление и вызов без комментария");
            Check(idx.Find("второй", true).Any(x => x.depth == 0 && x.hit.Context.Contains("› 2   Второй")),
                  "индекс: выделена строка вызова с исходным отступом");
            var callers = idx.Find("Первый", true).ToArray();
            var outgoing = idx.Find("Первый", false, outgoing: true).ToArray();
            Check(outgoing.Length == 2 && outgoing[0].hit.Name == "Второй" && outgoing[1].hit.Name == "Первый" &&
                  outgoing[1].depth == 1, "иерархия вызовов: обход в прямом направлении без зацикливания");
            Check(callers.Length == 2 && callers[0].hit.Owner == "Второй" && callers[0].hit.Row == 2 &&
                  callers[1].depth == 1, "иерархия вызовов: перенос, строка и цикл");
            Check(WorkspaceIndex.Load(root.FullName, idx).Changed == 0, "индекс: повторная загрузка без разбора");
            File.WriteAllText(path, "Процедура Третий()\nКонецПроцедуры");
            File.Delete(other);
            var updated = WorkspaceIndex.Load(root.FullName, idx);
            Check(updated.Changed == 1 && !updated.Find("Первый", false).Any() &&
                  updated.Find("Третий", false).Count() == 1, "индекс: изменение и удаление модулей");
            Check(updated.TryMethods(path, out var names, out var length) && names.Contains("Третий") &&
                  length == File.ReadAllText(path).Length, "индекс: повторное использование имён методов для привязки модуля");
            Check(WorkspaceIndex.Load(root.FullName, null, () => true).Changed == 0, "индекс: отмена устаревшей загрузки");
            string cfg = Path.Combine(root.FullName, "Configuration.xml");
            File.WriteAllText(cfg, "<MetaDataObject><Configuration><Properties><Name>Тест</Name></Properties></Configuration></MetaDataObject>");
            var first = ConfigMetadata.Load(root.FullName);
            var second = ConfigMetadata.Load(root.FullName, first);
            Check(second?.ReusedXml == 1, "метаданные: кэш XML");
            File.AppendAllText(cfg, " ");
            Check(ConfigMetadata.Load(root.FullName, second)?.ReusedXml == 0, "метаданные: сброс кэша изменённого XML");
            CheckExternalCalls(root.FullName);
        }
        finally { root.Delete(true); }
    }

    private static void CheckExternalCalls(string folder)
    {
        string dump = SampleDump.WriteTo(Path.Combine(folder, "Dump"));
        string module = Path.Combine(dump, "CommonModules", "ОбщегоНазначенияСервер", "Ext", "Module.bsl");
        File.AppendAllText(module, "\nПроцедура Внешняя(Знач Первый, Второй = 0) Экспорт\nКонецПроцедуры\n");
        string first = Path.Combine(dump, "А.bsl"), second = Path.Combine(dump, "Б.bsl");
        File.WriteAllText(first, "Процедура Внешняя()\nКонецПроцедуры\nПроцедура ВызовА()\n Внешняя();\nКонецПроцедуры");
        File.WriteAllText(second, "Процедура ВызовБ()\n ОбщегоНазначенияСервер.\n Внешняя(1);\n Объект.Внешняя();\nКонецПроцедуры");
        var md = new MetadataIndex(ConfigMetadata.Load(dump)!);
        var graph = WorkspaceIndex.Load(dump);
        string? Resolve(string[] names) => md.ResolveModule(names)?.SourcePath;
        var incoming = graph.Find("Внешняя", true, false, module, Resolve).ToArray();
        Check(incoming.Length == 1 && incoming[0].hit.Owner == "ВызовБ", "связи: многострочный вызов общего модуля без одноимённых методов объекта");
        var local = graph.Find("Внешняя", true, false, first, Resolve).ToArray();
        Check(local.Length == 1 && local[0].hit.Owner == "ВызовА", "связи: локальный метод скрывает внешний");
        var outgoing = graph.Find("ВызовБ", false, true, second, Resolve).ToArray();
        Check(outgoing.Length == 2 && outgoing.All(x => x.depth == 0), "связи: динамический получатель не разворачивается в чужой метод");
        const string prefix = "Процедура Тест()\n";
        const string suffix = "\nКонецПроцедуры";
        var probs = Diagnostics.Check(new ModuleModel(prefix + " ОбщегоНазначенияСервер.Внешняя();\n" +
            " А = ОбщегоНазначенияСервер.Внешняя(1);\n ОбщегоНазначенияСервер.Внешняя(1,2,3);" + suffix), md);
        Check(probs.Any(x => x.Line == 1 && x.Message.Contains("Первый") && x.Fix != null), "экспорт: пропущен обязательный аргумент");
        Check(probs.Any(x => x.Line == 2 && x.Message.Contains("не возвращает")), "экспорт: процедура в выражении");
        Check(probs.Any(x => x.Line == 3 && x.Message.Contains("Лишние аргументы")), "экспорт: слишком много аргументов");
        var shadow = Diagnostics.Check(new ModuleModel("Процедура Тест(ОбщегоНазначенияСервер)\n ОбщегоНазначенияСервер.Внешняя();" + suffix), md);
        Check(!shadow.Any(x => x.Message.Contains("Первый")), "экспорт: параметр скрывает общий модуль");
    }
}
