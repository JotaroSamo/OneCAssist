using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OneCAssist.Metadata;

namespace OneCAssist.Completion;

/// <summary>
/// --predict-check &lt;folder&gt;: hides the rest of a method after each statement of real modules, guesses the next one and
/// compares. Habits are learned from other files only. Prints numbers only, never code.
/// </summary>
internal static class IntentQuality
{
    internal static int Run(string folder)
    {
        var files = Directory.EnumerateFiles(folder, "*.bsl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).OrderBy(f => f, StringComparer.Ordinal).ToList();
        // few files: learn from all the others each time; many: from one half
        bool few = files.Count <= 40;
        IntentStats Learn(Func<string, int, bool> use)
        {
            var stats = new IntentStats();
            foreach (var f in files.Where(use)) stats.Learn(File.ReadAllLines(f));
            return stats;
        }
        var half = few ? null : Learn((_, i) => i % 2 == 1);
        var config = ConfigMetadata.Load(folder);
        var engine = new CompletionEngine();
        engine.SetMetadata(config == null ? null : new MetadataIndex(config));
        Console.WriteLine($"метаданные: {(config == null ? "нет" : engine.Metadata!.ObjectCount + " объектов")}");
        var byId = new Dictionary<string, (int shown, int right)>();
        int places = 0, shown = 0, right = 0, listed = 0;
        double worst = 0, sum = 0;
        var limit = Stopwatch.StartNew();
        foreach (var f in files.Where((_, i) => few || i % 2 == 0))
        {
            var lines = File.ReadAllLines(f);
            if (lines.Length > 3000 || limit.Elapsed.TotalSeconds > 45) continue;
            var habits = half ?? Learn((x, _) => x != f);
            engine.Intents.Config = habits;
            foreach (var method in new ModuleModel(string.Join("\n", lines)).Methods)
            {
                var st = IntentStats.Split(lines, method.StartLine, method.EndLine);
                for (int i = 1; i + 1 < st.Count; i++)
                {
                    if (st[i].Line == st[i - 1].Line || st[i].Line == method.StartLine || lines[st[i].Line].TrimStart().StartsWith("Конец", StringComparison.OrdinalIgnoreCase)) continue;
                    var head = lines[..st[i].Line].Append("\t").Append(method.IsFunction ? "КонецФункции" : "КонецПроцедуры");
                    var model = new ModuleModel(string.Join("\n", head));
                    engine.SetModel(model);
                    var time = Stopwatch.StartNew();
                    var guesses = engine.Intents.Predict(model, model.MethodAt(st[i].Line), st[i].Line);
                    double ms = time.Elapsed.TotalMilliseconds;
                    worst = Math.Max(worst, ms); sum += ms;
                    places++;
                    bool Hit(Intent g)
                    {
                        string body = g.Body.Split('\n')[0];
                        int at = body.IndexOf("$0", StringComparison.Ordinal);
                        return Bare(st[i].Text).StartsWith(Bare(at < 0 ? body : body[..at]), StringComparison.OrdinalIgnoreCase);
                    }
                    if (guesses.Any(Hit)) listed++;
                    if (guesses.Count == 0 || guesses[0].Probability < IntentPredictor.Sure) continue;
                    shown++;
                    bool ok = Hit(guesses[0]);
                    if (ok) right++;
                    string id = guesses[0].Id.Split(':')[0];
                    var was = byId.GetValueOrDefault(id);
                    byId[id] = (was.shown + 1, was.right + (ok ? 1 : 0));
                }
            }
        }
        Console.WriteLine($"модулей {files.Count}, мест {places}, показано у каретки {shown}, из них верно {right} ({100.0 * right / Math.Max(1, shown):0} %), есть в списке {listed}");
        Console.WriteLine($"время: в среднем {sum / Math.Max(1, places):0.0} мс, худшее {worst:0} мс");
        var all = files.Take(200).SelectMany(File.ReadAllLines).ToArray();
        if (all.Length > 0)
        {
            var big = Enumerable.Range(0, 6000 / all.Length + 1).SelectMany(_ => all).Take(6000).ToArray();
            var time = Stopwatch.StartNew();
            new IntentStats().Learn(big);
            Console.WriteLine($"привычки модуля в 6000 строк: {time.ElapsedMilliseconds} мс");
        }
        foreach (var (id, n) in byId.OrderByDescending(x => x.Value.shown)) Console.WriteLine($"  {id}: {n.right} из {n.shown}");
        return 0;
    }

    private static string Bare(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
}
