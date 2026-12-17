using System;
using System.Diagnostics;
using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

// A repeatable, offline workload. No keyboard hooks, editor access or user source.
internal static class EngineBenchmark
{
    internal static int Run()
    {
        var engine = new CompletionEngine();
        engine.SetModel(new ModuleModel("Процедура Т()\nКонецПроцедуры"));
        _ = Diagnostics.Check(engine.Model!);
        foreach (int methods in new[] { 20, 200, 1000 })
        {
            string source = string.Join("\n", Enumerable.Range(1, methods).Select(i =>
                $"Процедура Пример{i}(Цена)\n\tСумма{i} = Цена + {i};\n\tТаблица = Новый ТаблицаЗначений;\n\tСообщить(Сумма{i});\nКонецПроцедуры"));
            string tail = source[..source.LastIndexOf("Сообщить", StringComparison.Ordinal)] + "Таблица.";
            if (tail.Length > EditorReader.TailLength) tail = tail[^EditorReader.TailLength..];
            var context = CodeContext.Parse(tail);
            long start = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            var model = new ModuleModel(source);
            engine.SetModel(model);
            double build = clock.Elapsed.TotalMilliseconds;
            long indexBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            clock.Restart();
            _ = Diagnostics.Check(model);
            double diagnostics = clock.Elapsed.TotalMilliseconds;
            const int lookups = 10000;
            // Warm up the lookup loop before timing it, including tiered compilation.
            for (int i = 0; i < lookups; i++)
                _ = model.FindMethod(model.MethodAt((i * 37) % model.LineCount)!.Name);
            clock.Restart();
            for (int i = 0; i < lookups; i++)
            {
                var method = model.MethodAt((i * 37) % model.LineCount);
                if (method == null || model.FindMethod(method.Name) != method)
                {
                    Console.WriteLine("Ошибка поиска метода по строке или имени");
                    return 1;
                }
            }
            double navigation = clock.Elapsed.TotalMilliseconds;
            var samples = new double[100];
            if (!engine.Query(tail, context, false).Any(m => m.Candidate.Text == "Добавить"))
            {
                Console.WriteLine("Ошибка проверки результатов профилирования");
                return 1;
            }
            start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < samples.Length; i++)
            {
                clock.Restart();
                _ = engine.Query(tail, context, false);
                samples[i] = clock.Elapsed.TotalMilliseconds;
            }
            long perCall = (GC.GetAllocatedBytesForCurrentThread() - start) / samples.Length;
            Array.Sort(samples);
            Console.WriteLine($"{model.LineCount} строк. Индекс {build:F1} мс, выделено {indexBytes / 1048576.0:F2} МиБ. " +
                $"Диагностика {diagnostics:F1} мс. Поиск методов ({lookups}) {navigation:F2} мс. " +
                $"Подсказки p50 {samples[49]:F3} мс, p95 {samples[94]:F3} мс, {perCall / 1024.0:F1} КиБ/вызов.");
        }
        return 0;
    }
}
