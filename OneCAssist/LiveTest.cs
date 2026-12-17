using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

/// <summary>Read-only smoke test. Never include document text, identifiers or exception messages in the report.</summary>
internal static class LiveTest
{
    internal static int Status(int passed, int failed) => failed > 0 ? 1 : passed > 0 ? 0 : 2;

    internal static bool Consistent(string text, string before, string after)
    {
        string context = ModuleModel.Normalize(before + after);
        string normalized = ModuleModel.Normalize(text);
        return context.Length == 0 ? normalized.Length == 0 : normalized.Contains(context, StringComparison.Ordinal);
    }

    public static int Run()
    {
        int result = 1;
        var thread = new Thread(() =>
        {
            try { result = Probe(); }
            catch { Console.WriteLine("FAIL: ошибка поиска окон Конфигуратора"); }
        }) { IsBackground = true, Name = "UIA live test" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        if (thread.Join(TimeSpan.FromSeconds(60))) return result;
        Console.WriteLine("FAIL: проверка не завершилась за 60 секунд");
        return 1;
    }

    private static int Probe()
    {
        int windows = 0, passed = 0, failed = 0;
        foreach (string name in new[] { "1cv8", "1cv8t" })
        foreach (var process in Process.GetProcessesByName(name))
        using (process)
        {
            try
            {
                // A transient tool window can be the first HWND reported by Process.MainWindowHandle.
                var roots = AutomationElement.RootElement.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
                foreach (AutomationElement root in roots)
                {
                    string title = root.Current.Name;
                    if (!(title.Contains("Конфигуратор", StringComparison.OrdinalIgnoreCase) ||
                          title.Contains("Designer", StringComparison.OrdinalIgnoreCase))) continue;
                    windows++;
                    var catalog = LiveCatalog.Read(root);
                    Console.WriteLine($"Дерево 1С: доступно объектов {catalog.Count}");
                    var docs = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                    foreach (AutomationElement doc in docs)
                    {
                        try
                        {
                            if (doc.Current.ProcessId != process.Id ||
                                !doc.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
                            var id = new DocumentId(process.Id, string.Join(".", doc.GetRuntimeId()));
                            if (Check(doc, (TextPattern)pattern, id, catalog)) passed++;
                            else failed++;
                        }
                        catch { failed++; Console.WriteLine("FAIL: чтение или анализ документа"); }
                    }
                }
            }
            catch { failed++; Console.WriteLine("FAIL: дерево UI Automation недоступно"); }
        }
        int status = Status(passed, failed);
        string label = status switch { 0 => "PASS", 1 => "FAIL", _ => "SKIP" };
        Console.WriteLine($"{label}: окон Конфигуратора {windows}, проверено редакторов {passed}, ошибок {failed}");
        return status;
    }

    private static bool Check(AutomationElement doc, TextPattern pattern, DocumentId id, LiveCatalog catalog)
    {
        var timer = Stopwatch.StartNew();
        string text = pattern.DocumentRange.GetText(-1);
        var snap = EditorReader.Read(pattern, id.ProcessId, id);
        if (!id.Valid || snap == null || !Consistent(text, snap.Before, snap.After))
        {
            Console.WriteLine("FAIL: каретка недоступна или её контекст расходится с текстом документа");
            return false;
        }
        long read = timer.ElapsedMilliseconds;
        var model = new ModuleModel(text);
        var engine = new CompletionEngine { Live = catalog };
        engine.SetModel(model);
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        var items = engine.Query(snap.Before, CodeContext.Parse(snap.Before), atStart, true, 10);
        _ = engine.Signature(snap.Before, atStart);
        var problems = Diagnostics.Check(model);
        if (items.Count > 10 || items.Any(i => string.IsNullOrWhiteSpace(i.Candidate.Text)) ||
            problems.Any(p => p.Line < 0 || p.Line >= model.LineCount || p.Col < 0 || p.Col > model.Lines[p.Line].Length))
        {
            Console.WriteLine("FAIL: некорректная подсказка или позиция диагностики");
            return false;
        }
        if (text.Length == 0)
        {
            // Run a known prefix against the in-memory snapshot only.
            const string sample = "ТекущаяДат";
            if (!engine.Query(sample, CodeContext.Parse(sample), true, true).Any(x => x.Candidate.Text == "ТекущаяДата"))
            {
                Console.WriteLine("FAIL: контрольная подсказка для пустого модуля не найдена");
                return false;
            }
        }
        if (!id.Matches(new DocumentId(doc.Current.ProcessId, string.Join(".", doc.GetRuntimeId()))) ||
            pattern.DocumentRange.GetText(-1) != text)
        {
            Console.WriteLine("FAIL: документ или текст изменился во время проверки, повторите тест");
            return false;
        }
        string state = string.IsNullOrWhiteSpace(text) ? "пустой модуль" : "модуль с текстом";
        Console.WriteLine($"OK: {state}, чтение {read} мс, анализ {timer.ElapsedMilliseconds - read} мс, кандидатов {items.Count}");
        return true;
    }
}
