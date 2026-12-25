using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist;

internal static class Program
{
    public static readonly string Version =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList(uint[] list, uint count);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Contains("--live-test")) return LiveTest.Run();
        Log.Verbose = args.Contains("-v");
        if (args.Contains("--version")) { Console.WriteLine("OneCAssist " + Version); return 0; }
        if (args.Contains("--dump")) return Dump(args.SkipWhile(a => a != "--dump").Skip(1).Where(a => !a.StartsWith('-')).ToArray());
        if (args.Contains("--diag")) return Diag();
        if (args.Contains("--selftest")) return SelfTest.Run();
        if (args.Contains("--e2e")) return E2ETest.Run(args.SkipWhile(a => a != "--e2e").Skip(1).ToArray());
        if (args.Contains("--benchmark")) return EngineBenchmark.Run();
        if (args.Contains("--check")) return FolderCheck.Run(args.SkipWhile(a => a != "--check").Skip(1).ToArray());
        if (args.Contains("--predict-check")) return Completion.IntentQuality.Run(args.SkipWhile(a => a != "--predict-check").Skip(1).FirstOrDefault() ?? ".");
        if (args.Contains("--preview"))
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            var dir = args.SkipWhile(a => a != "--preview").Skip(1).FirstOrDefault() ?? System.IO.Path.Combine(AppContext.BaseDirectory, "preview");
            return UI.Preview.Run(dir);
        }

        // Started by double-click: the console window exists only for us. Close it and log to a file instead.
        // Started from a terminal (or with -v) the console stays.
        bool detached = false;
        if (!Log.Verbose && GetConsoleProcessList(new uint[2], 2) == 1)
        {
            detached = true;
            FreeConsole();
            Log.ToFile();
        }

        using var single = new Mutex(true, "OneCAssist.SingleInstance", out bool first);
        if (!first)
        {
            Log.Write("Уже запущен.");
            if (detached) MessageBox.Show("OneCAssist уже запущен — его иконка в области уведомлений (трее).", "OneCAssist " + Version);
            return 1;
        }

        // never show the WinForms crash dialog (it would steal focus from 1C): log instead
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI error: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("fatal: " + e.ExceptionObject);
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); // UIA returns physical pixels
        Application.Run(new Assistant());
        return 0;
    }

    /// <summary>Reads every open module editor of every Configurator, without needing focus.</summary>
    private static int Dump(string[] queries)
    {
        var procs = Process.GetProcesses().Where(p => EditorReader.IsOneCProcess((uint)p.Id) && p.MainWindowHandle != IntPtr.Zero).ToList();
        if (procs.Count == 0) { Console.WriteLine("Конфигуратор не найден."); return 1; }
        foreach (var p in procs)
        {
            Console.WriteLine($"== {p.ProcessName} pid={p.Id} '{p.MainWindowTitle}'");
            var sw = Stopwatch.StartNew();
            var root = AutomationElement.FromHandle(p.MainWindowHandle);
            var catalog = Metadata.LiveCatalog.Read(root);
            var docs = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            Console.WriteLine($"   документов (модулей): {docs.Count}, поиск {sw.ElapsedMilliseconds} мс");
            foreach (AutomationElement d in docs)
            {
                if (!d.TryGetCurrentPattern(TextPattern.Pattern, out var pat)) continue;
                var tp = (TextPattern)pat;
                sw.Restart();
                string full = EditorReader.FullText(tp);
                long tFull = sw.ElapsedMilliseconds; sw.Restart();
                var snap = EditorReader.Read(tp, p.Id);
                long tSnap = sw.ElapsedMilliseconds; sw.Restart();
                var model = new ModuleModel(full);
                long tModel = sw.ElapsedMilliseconds;
                Console.WriteLine($"-- модуль: {full.Length} симв., {model.LineCount} строк; текст {tFull} мс, каретка {tSnap} мс, модель {tModel} мс");
                Console.WriteLine($"   методов: {model.Methods.Count}, переменных модуля: {model.ModuleVars.Count}, форма: {model.IsFormModule}, полей запросов: {model.QueryFields.Count}");
                var fmt = Formatter.FormatLines(model.Lines, new FormatOptions());
                int changed = Enumerable.Range(0, model.LineCount).Count(i => fmt[i] != model.Lines[i]);
                var probs = Diagnostics.Check(model);
                Console.WriteLine($"   форматирование изменит строк: {changed}; проблем: {probs.Count}");
                foreach (var p2 in probs.Take(8)) Console.WriteLine($"   ! {p2.Line + 1}: {p2.Message}");
                foreach (var i in Enumerable.Range(0, model.LineCount).Where(i => fmt[i] != model.Lines[i]).Take(6))
                    Console.WriteLine($"   ~ {i + 1}: «{model.Lines[i].Replace("\t", "→")}» → «{(fmt[i] ?? "<удалена>").Replace("\t", "→")}»");
                foreach (var m in model.Methods.Take(10))
                    Console.WriteLine($"   · {m.Signature}  [стр. {m.StartLine + 1}-{m.EndLine + 1}] vars: {string.Join(", ", m.Vars.Values.Select(v => $"{v.Name}({v.Kind})"))}");
                if (snap == null) continue;
                var engine = new CompletionEngine { Live = catalog };
                engine.SetModel(model);
                int? line = model.LocateCaretLine(ModuleModel.Normalize(snap.Before), snap.Before.Length < EditorReader.TailLength);
                Console.WriteLine($"   каретка: строка {(line + 1)?.ToString() ?? "?"}, метод {model.MethodAt(line)?.Name ?? "-"}, rect={snap.CaretRect}");
                foreach (var q in queries)
                {
                    string before = snap.Before + q;
                    var res = engine.Query(before, CodeContext.Parse(before), false, true, 6);
                    Console.WriteLine($"   '{q}' -> " + string.Join(", ", res.Select(r => $"{r.Candidate.Text}[{r.Candidate.Kind}]")));
                }
            }
        }
        return 0;
    }

    /// <summary>Polls the focused editor once a second: click into a module in 1C and watch.</summary>
    private static int Diag()
    {
        Console.WriteLine("Диагностика: переключитесь в Конфигуратор и поставьте курсор в модуль. Ctrl+C — выход.");
        while (true)
        {
            var sw = Stopwatch.StartNew();
            string info;
            if (!EditorReader.IsConfiguratorForeground(out _)) info = "Конфигуратор не на переднем плане";
            else
            {
                AutomationElement? el = null;
                try { el = AutomationElement.FocusedElement; } catch { }
                var snap = EditorReader.Read();
                info = $"focus={el?.Current.ControlType.ProgrammaticName} ";
                if (snap != null)
                {
                    var ctx = CodeContext.Parse(snap.Before);
                    info += $"line='{snap.Before.Split('\n', '\r').Last()}' prefix='{ctx.Prefix}' rect={snap.CaretRect}";
                }
                else info += "(не редактор модуля)";
            }
            Console.WriteLine($"[{sw.ElapsedMilliseconds,4} мс] {info}");
            Thread.Sleep(1000);
        }
    }
}
