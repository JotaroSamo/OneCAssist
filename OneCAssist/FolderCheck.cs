using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

/// <summary>
/// --check &lt;folder&gt;: the module checks over a whole configuration dump, read only, without 1C. Exit code 1 when there are
/// errors, so a build script can use it. "--summary" prints only the number of problems of each kind.
/// </summary>
internal static class FolderCheck
{
    private static readonly Regex NameRx = new("«[^»]*»", RegexOptions.CultureInvariant);
    private static readonly Regex NumberRx = new(@"\d+", RegexOptions.CultureInvariant);

    internal static int Run(string[] args)
    {
        string? folder = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (folder == null || !Directory.Exists(folder)) { Console.WriteLine("Укажите папку выгрузки: OneCAssist.exe --check <папка> [--summary] [--errors]"); return 2; }
        bool summary = args.Contains("--summary"), errorsOnly = args.Contains("--errors");
        folder = Path.GetFullPath(folder);
        var clock = Stopwatch.StartNew();
        var files = Directory.EnumerateFiles(folder, "*.bsl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) { Console.WriteLine("В папке нет модулей .bsl"); return 2; }

        var config = ConfigMetadata.Load(folder);
        var owners = config == null ? new() : Owners(config);
        var index = config == null ? null : new MetadataIndex(config);
        if (index != null) TypeRegistry.Dynamic = index.Type; // same types as in the editor
        var found = new List<Problem>[files.Length];
        var times = new double[files.Length];
        Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
        {
            var time = Stopwatch.StartNew();
            try { found[i] = Check(File.ReadAllText(files[i]), owners.GetValueOrDefault(files[i]), index); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                found[i] = new() { new(0, 0, Severity.Error, "Файл не прочитан: " + ex.Message) };
            }
            catch (Exception ex) { found[i] = new() { new(0, 0, Severity.Error, "Сбой проверки: " + ex.Message) }; }
            times[i] = time.Elapsed.TotalMilliseconds;
        });

        var all = files.SelectMany((f, i) => found[i].Select(p => (File: Path.GetRelativePath(folder, f), Problem: p)))
            .Where(x => !errorsOnly || x.Problem.Severity == Severity.Error).ToList();
        if (!summary)
            foreach (var (file, p) in all) Console.WriteLine($"{file}:{p.Line + 1}:{p.Col + 1}: {Title(p.Severity)}: {p.Message}");
        Console.WriteLine();
        foreach (var kind in all.GroupBy(x => (x.Problem.Severity, Kind: KindOf(x.Problem.Message))).OrderBy(g => g.Key.Severity).ThenByDescending(g => g.Count()))
            Console.WriteLine($"{kind.Count(),7}  {Title(kind.Key.Severity)}: {kind.Key.Kind}");
        int errors = all.Count(x => x.Problem.Severity == Severity.Error);
        int slow = Array.IndexOf(times, times.Max());
        Console.WriteLine($"Модулей: {files.Length}. Ошибок: {errors}, предупреждений: {all.Count(x => x.Problem.Severity == Severity.Warning)}, " +
            $"советов: {all.Count(x => x.Problem.Severity == Severity.Hint)}. Время: {clock.Elapsed.TotalSeconds:0.0} с, " +
            $"дольше всех {Path.GetRelativePath(folder, files[slow])} ({times[slow]:0} мс).");
        return errors > 0 ? 1 : 0;
    }

    internal static List<Problem> Check(string text, ModuleOwner? owner, MetadataIndex? index)
    {
        var model = new ModuleModel(text) { Md = index, Owner = owner };
        return Diagnostics.Check(model, index, strict: true);
    }

    /// <summary>Whose module each file is: the dump knows it exactly, no need to guess by method names.</summary>
    private static Dictionary<string, ModuleOwner> Owners(ConfigMetadata config)
    {
        var res = new Dictionary<string, ModuleOwner>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in config.All)
        {
            void Add(string? path, MdForm? form, string kind) { if (path != null) res[Path.GetFullPath(path)] = new ModuleOwner(o, form, kind); }
            Add(o.ObjectModulePath, null, "Object");
            Add(o.ManagerModulePath, null, "Manager");
            Add(o.ModulePath, null, o.Kind == MdKind.CommonModule ? "Common" : "Object");
            foreach (var form in o.Forms) Add(form.ModulePath, form, "Form");
        }
        return res;
    }

    private static string Title(Severity s) => s switch { Severity.Error => "ошибка", Severity.Warning => "предупреждение", _ => "совет" };
    private static string KindOf(string message) => NumberRx.Replace(NameRx.Replace(message, "«…»"), "N");
}
