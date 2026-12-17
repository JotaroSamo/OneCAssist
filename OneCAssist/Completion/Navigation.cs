using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

/// <summary>A place in the module to jump to: shown in the navigation list (structure, usages, problems).</summary>
internal sealed record NavItem(int Line, int Col, string Text, string Detail, CandidateKind Kind, string? Info = null, QuickFix? Fix = null, DocInfo? Preview = null);

/// <summary>Rename result: lines From..To (inclusive) are replaced by NewLines.</summary>
internal sealed record RenamePlan(int From, int To, string[] NewLines, int Count, string Scope, bool Exported, List<(int line, int col)> Hits);

/// <summary>Go to definition, find usages and the module structure, computed from <see cref="ModuleModel"/>.</summary>
internal static class Navigation
{
    private const int MaxText = 110;

    /// <summary>The identifier under the caret and whether it follows a dot (a member).</summary>
    public static (string word, bool afterDot) WordAt(string before, string after)
    {
        int s = before.Length;
        while (s > 0 && CodeContext.IsIdentChar(before[s - 1])) s--;
        int e = 0;
        while (e < after.Length && CodeContext.IsIdentChar(after[e])) e++;
        string word = before[s..] + after[..e];
        if (word.Length == 0 || char.IsDigit(word[0])) return ("", false);
        int p = s - 1;
        while (p >= 0 && char.IsWhiteSpace(before[p])) p--;
        return (word, p >= 0 && before[p] == '.');
    }

    /// <summary>Whole-word occurrences of <paramref name="word"/> in code (not in strings or comments) of a line.</summary>
    public static IEnumerable<(int col, bool afterDot)> Occurrences(string code, string word)
    {
        if (word.Length == 0) yield break;
        int i = 0;
        while ((i = code.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = i + word.Length;
            bool whole = (i == 0 || !CodeContext.IsIdentChar(code[i - 1])) && (end >= code.Length || !CodeContext.IsIdentChar(code[end]));
            if (whole)
            {
                int p = i - 1;
                while (p >= 0 && code[p] is ' ' or '\t') p--;
                yield return (i, p >= 0 && code[p] == '.');
            }
            i = end;
        }
    }

    /// <summary>Where the identifier is declared: variable, parameter or method of this module; null if not here.</summary>
    public static NavItem? Definition(ModuleModel m, int? caretLine, string word, bool afterDot, int? caretCol = null)
    {
        if (word.Length == 0 || afterDot) return null;
        var method = m.MethodAt(caretLine);
        if (m.FindVar(word, method) is { } v && !CallAt(m, caretLine, caretCol, word))
        {
            int line = v.Kind == VarKind.Param ? v.Method!.StartLine : v.Line;
            if (v.Kind == VarKind.Param)
            {
                var headerNode = m.Syntax.Root.Children.FirstOrDefault(n => n.Kind == BslSyntax.Kind.Method && n.Line == line);
                var parameter = headerNode?.Children.FirstOrDefault(n => n.Kind == BslSyntax.Kind.Parameter &&
                    n.Text.Equals(word, StringComparison.OrdinalIgnoreCase));
                if (parameter != null) return Item(m, parameter.Line, parameter.Col, DescribeVarKind(v), KindOf(v));
                // Incomplete headers can still be recognized by the line scanner.
                for (int i = line; i <= v.Method!.EndLine; i++)
                {
                    string header = m.CodeLine(i);
                    foreach (var (col, _) in Occurrences(header, word))
                        if (i != line || col > header.IndexOf('(')) return Item(m, i, col, DescribeVarKind(v), KindOf(v));
                    if (header.Contains(')')) break;
                }
            }
            return Item(m, line, ColOf(m, line, word), DescribeVarKind(v), KindOf(v));
        }
        var mi = m.FindMethod(word);
        if (mi != null) return Item(m, mi.StartLine, ColOf(m, mi.StartLine, word), mi.IsFunction ? "функция" : "процедура", CandidateKind.Method);
        return null;
    }

    /// <summary>All uses of the identifier: a local variable within its method, anything else in the whole module.</summary>
    public static List<NavItem> Usages(ModuleModel m, int? caretLine, string word, bool afterDot, int? caretCol = null)
    {
        var res = new List<NavItem>();
        if (word.Length == 0) return res;
        var method = m.MethodAt(caretLine);
        int from = 0, to = m.LineCount - 1;
        bool callsOnly = !afterDot && CallAt(m, caretLine, caretCol, word);
        var v = afterDot || callsOnly ? null : m.FindVar(word, method);
        if (v is { Method: { } vm }) { from = vm.StartLine; to = vm.EndLine; }
        var def = Definition(m, caretLine, word, afterDot, caretCol);
        for (int li = from; li <= to; li++)
            foreach (var (col, dot) in Occurrences(m.CodeLine(li), word))
            {
                string code = m.CodeLine(li);
                if (code.TrimStart().StartsWith('#') || code.TrimStart().StartsWith('&')) continue;
                bool member = dot;
                if (code.AsSpan(0, col).Trim().IsEmpty)
                {
                    for (int prev = li - 1; prev >= 0; prev--)
                    {
                        string tail = m.CodeLine(prev).TrimEnd();
                        if (tail.Length == 0) continue;
                        member = tail.EndsWith('.');
                        if (AfterNew(tail, tail.Length)) member = true;
                        break;
                    }
                }
                if (member != afterDot || AfterNew(code, col)) continue;
                bool isDef = def != null && def.Line == li && def.Col == col;
                var owner = m.MethodAt(li);
                // Event subscription statements reference local methods without parentheses.
                if (!isDef && (v != null || callsOnly) && FollowedByCall(m, li, col + word.Length) != callsOnly &&
                    (v != null || def == null || m.FindVar(word, owner) != null)) continue;
                // A parameter or explicit local can shadow the module variable in another method.
                if (v is { Method: null } && owner != null && m.FindVar(word, owner) != v) continue;
                string where = isDef ? "объявление" : owner != null ? owner.Name : "модуль";
                res.Add(Item(m, li, col, where, isDef ? CandidateKind.Keyword : afterDot ? CandidateKind.Field : CandidateKind.Local));
            }
        return res;
    }

    internal static bool ValidPrefix(ModuleModel model, string prefix, string tail) =>
        prefix.EndsWith(tail, StringComparison.Ordinal) && model.Text.StartsWith(prefix, StringComparison.Ordinal);

    private static bool CallAt(ModuleModel model, int? line, int? column, string word)
    {
        if (line is not int li || column is not int pos) return false;
        foreach (var (col, _) in Occurrences(model.CodeLine(li), word))
            if (pos >= col && pos <= col + word.Length) return FollowedByCall(model, li, col + word.Length);
        return false;
    }

    // CodeLine removes comments. An opening parenthesis can follow on another line.
    private static bool FollowedByCall(ModuleModel model, int line, int end)
    {
        for (; line < model.LineCount; line++, end = 0)
        {
            var tail = model.CodeLine(line).AsSpan(end).TrimStart();
            if (!tail.IsEmpty) return tail[0] == '(';
        }
        return false;
    }

    /// <summary>"Новый Запрос": the type name, not the variable Запрос.</summary>
    private static bool AfterNew(string code, int col)
    {
        int p = col - 1;
        while (p >= 0 && code[p] is ' ' or '\t') p--;
        int e = p + 1;
        while (p >= 0 && CodeContext.IsIdentChar(code[p])) p--;
        string w = code[(p + 1)..e];
        return w.Equals("Новый", StringComparison.OrdinalIgnoreCase) || w.Equals("New", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex RegionRx = new(@"^\s*#\s*(?:Область|Region)\s+(?<n>[\p{L}\p{Nd}_]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Methods and regions in the order of the text.</summary>
    public static List<NavItem> Structure(ModuleModel m)
    {
        var res = new List<NavItem>();
        for (int li = 0; li < m.LineCount; li++)
        {
            var r = RegionRx.Match(m.Lines[li]);
            if (r.Success) res.Add(new NavItem(li, m.Lines[li].IndexOf('#'), "#" + r.Groups["n"].Value, $"область · стр. {li + 1}", CandidateKind.Preprocessor));
        }
        foreach (var mi in m.Methods)
        {
            string side = mi.Annotation != null ? mi.Annotation.Split(' ')[0] + " · " : "";
            res.Add(new NavItem(mi.StartLine, ColOf(m, mi.StartLine, mi.Name), mi.Name + "(" + Short(mi.ParamsText, 50) + ")",
                $"{side}{(mi.IsFunction ? "функция" : "процедура")}{(mi.Export ? " · Экспорт" : "")} · стр. {mi.StartLine + 1}",
                CandidateKind.Method, mi.Name));
        }
        res.Sort((a, b) => a.Line.CompareTo(b.Line));
        return res;
    }

    public static int ColOf(ModuleModel m, int line, string word)
    {
        foreach (var (col, _) in Occurrences(m.CodeLine(line), word)) return col;
        return 0;
    }

    private static NavItem Item(ModuleModel m, int line, int col, string where, CandidateKind kind) =>
        new(line, col, $"{line + 1}: {Short(m.LineText(line), MaxText)}", where, kind);

    public static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static string DescribeVarKind(VarInfo v) => v.Kind switch
    {
        VarKind.Param => "параметр", VarKind.Loop => "переменная цикла", VarKind.Counter => "счётчик", VarKind.Module => "переменная модуля",
        _ => "локальная переменная",
    };

    private static CandidateKind KindOf(VarInfo v) => v.Kind switch
    {
        VarKind.Param => CandidateKind.Param, VarKind.Module => CandidateKind.ModuleVar, VarKind.Loop or VarKind.Counter => CandidateKind.Loop,
        _ => CandidateKind.Local,
    };

    private static readonly Regex IdentRx = new(@"^[\p{L}_][\p{L}\p{Nd}_]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Renames a variable, parameter or method of this module: a local within its method, anything else in the whole
    /// module. For a method, string literals equal to its name are renamed too ("ОписаниеОповещения("ПослеВопроса", …)").
    /// </summary>
    public static (RenamePlan? plan, string? error) Rename(ModuleModel m, int? caretLine, string word, bool afterDot, string newName, IReadOnlySet<(int line, int col)>? selected = null)
    {
        if (word.Length == 0) return (null, "Поставьте курсор на имя");
        var def = Definition(m, caretLine, word, afterDot);
        if (def == null) return (null, $"«{word}» не объявлено в этом модуле: переименовать можно переменную, параметр или метод модуля");
        if (!IdentRx.IsMatch(newName) || ModuleModel.ReservedWords.Contains(newName)) return (null, $"«{newName}» — недопустимое имя");
        if (newName == word) return (null, "Имя не изменилось");
        var method = m.MethodAt(caretLine);
        var v = m.FindVar(word, method);
        var mi = v == null ? m.FindMethod(word) : null;
        bool sameName = newName.Equals(word, StringComparison.OrdinalIgnoreCase); // only the case changes
        if (!sameName)
        {
            if (v is { Method: { } vm } && vm.Vars.ContainsKey(newName) || v != null && m.ModuleVars.ContainsKey(newName) && v.Method == null)
                return (null, $"«{newName}» уже есть в этой области");
            if (m.FindMethod(newName) != null && (mi != null || v?.Method == null))
                return (null, $"Метод «{newName}» уже есть в модуле");
            if (v is { Method: { } owner } && m.FindVar(newName, owner) is { } clash && clash.Method == null)
                return (null, $"«{newName}» — переменная модуля: локальная перекроет её");
        }

        if (mi != null && IsBoundHandler(m, mi))
            return (null, $"«{word}» похож на обработчик события: он привязан к форме или объекту в метаданных. Переименуйте его в свойствах элемента, иначе привязка сломается");
        var hits = RenameHits(m, caretLine, word, v, mi);
        if (hits.Count == 0) return (null, $"«{word}» не используется");
        if (!sameName)
            foreach (var other in hits.Select(h => m.MethodAt(h.line)).Where(x => x != null && x != v?.Method).Distinct())
                if (other!.Vars.ContainsKey(newName)) return (null, $"В методе {other.Name} уже есть «{newName}»");

        hits.Sort();
        if (selected != null)
        {
            if (!selected.Contains((def.Line, def.Col))) return (null, "Нужно включить объявление");
            hits.RemoveAll(hit => !selected.Contains(hit));
            if (hits.Count != selected.Count) return (null, "Изменились места замены");
        }
        var lines = m.Lines.ToArray();
        foreach (var g in hits.GroupBy(h => h.line))
        {
            string line = lines[g.Key];
            foreach (var (_, col) in g.OrderByDescending(h => h.col)) line = line[..col] + newName + line[(col + word.Length)..];
            lines[g.Key] = line;
        }
        int from = hits.Min(h => h.line), to = hits.Max(h => h.line);
        string scope = v is { Method: { } sm } ? $"методе {sm.Name}" : "модуле";
        return (new RenamePlan(from, to, lines[from..(to + 1)], hits.Count, scope, mi?.Export == true, hits), null);
    }

    private static readonly Regex HandlerArgRx = new(
        @"(?<![\p{L}\d_.])(?:(?<notify>ОписаниеОповещения|NotifyDescription)|ПодключитьОбработчикОжидания|ОтключитьОбработчикОжидания|AttachIdleHandler|DetachIdleHandler)\s*\(\s*""(?<name>[ ]+)""\s*(?(notify),\s*(?:ЭтотОбъект|ЭтаФорма|ThisObject|ThisForm)\s*(?=[,)])|(?=[,)]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Places to rename: code occurrences (a module-level name is skipped where a local hides it) and, for a method,
    /// its name passed as a string to ОписаниеОповещения / ПодключитьОбработчикОжидания.</summary>
    private static List<(int line, int col)> RenameHits(ModuleModel m, int? caretLine, string word, VarInfo? v, MethodInfo? mi)
    {
        var hits = new List<(int line, int col)>();
        foreach (var u in Usages(m, caretLine, word, false))
        {
            if (v?.Method == null && m.MethodAt(u.Line) is { } owner && owner.Vars.TryGetValue(word, out var local) && local.Method == owner)
                continue; // a local or parameter with the same name: another variable
            hits.Add((u.Line, u.Col));
        }
        if (mi != null)
        {
            // CodeLine masks string contents without shifting columns. Match syntax there, then verify the raw literal.
            int[] starts = new int[m.LineCount];
            var code = new System.Text.StringBuilder();
            for (int li = 0; li < m.LineCount; li++)
            {
                starts[li] = code.Length;
                code.Append(m.CodeLine(li)).Append('\n');
            }
            string masked = code.ToString();
            foreach (Match match in HandlerArgRx.Matches(masked))
            {
                if (masked.AsSpan(0, match.Index).TrimEnd() is [.., '.']) continue;
                var name = match.Groups["name"];
                if (name.Length != word.Length) continue;
                int li = Array.BinarySearch(starts, name.Index);
                if (li < 0) li = ~li - 1;
                int col = name.Index - starts[li];
                if (m.Lines[li].AsSpan(col, name.Length).Equals(word, StringComparison.OrdinalIgnoreCase))
                    hits.Add((li, col));
            }
        }
        return hits.Distinct().ToList();
    }

    /// <summary>Number of places a rename would change (for the input window); -1 if it cannot be renamed.</summary>
    public static int RenameCount(ModuleModel m, int? caretLine, string word)
    {
        var v = m.FindVar(word, m.MethodAt(caretLine));
        var mi = v == null ? m.FindMethod(word) : null;
        return RenameHits(m, caretLine, word, v, mi).Count;
    }

    private static readonly HashSet<string> EventNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ПриСозданииНаСервере", "ПриОткрытии", "ПередЗакрытием", "ПриЗакрытии", "ОбработкаОповещения", "ОбработкаВыбора",
        "ПриЧтенииНаСервере", "ПередЗаписью", "ПередЗаписьюНаСервере", "ПриЗаписи", "ПриЗаписиНаСервере", "ПослеЗаписи",
        "ПослеЗаписиНаСервере", "ОбработкаПроверкиЗаполнения", "ОбработкаПроверкиЗаполненияНаСервере", "ОбработкаЗаполнения",
        "ОбработкаПроведения", "ОбработкаУдаленияПроведения", "ПередУдалением", "ПриКопировании", "ПриУстановкеНовогоНомера",
        "ПриУстановкеНовогоКода", "ВнешнееСобытие", "ПриЗагрузкеДанныхИзНастроекНаСервере", "ПередЗагрузкойДанныхИзНастроекНаСервере",
        "ПриСохраненииДанныхВНастройкахНаСервере", "ОбработкаПолученияДанныхВыбора", "ОбработкаПолученияФормы",
        "ОбработкаПолученияПредставления", "ОбработкаПолученияПолейПредставления", "ПриНачалеРаботыСистемы", "ПриЗавершенииРаботыСистемы",
        "ПередНачаломРаботыСистемы", "ПередЗавершениемРаботыСистемы", "ПриИзмененииПараметровЭкрана",
    };
    private static readonly HashSet<string> HandlerParams = new(StringComparer.OrdinalIgnoreCase) { "Команда", "Элемент", "Command", "Item" };

    /// <summary>A platform event or a handler bound in the form: renaming it in the text breaks the binding.</summary>
    private static bool IsBoundHandler(ModuleModel m, MethodInfo mi) =>
        EventNames.Contains(mi.Name) || m.IsFormModule && mi.Params.Count > 0 && HandlerParams.Contains(mi.Params[0].Name);

    /// <summary>
    /// A description comment in the БСП style for a method, inserted above its header (and above its directive).
    /// Null when the method already has a comment. The caret goes to the end of the first line.
    /// </summary>
    public static (int line, string text, int caretLine, int caretCol)? DocComment(ModuleModel m, MethodInfo mi)
    {
        int ins = mi.StartLine;
        while (ins > 0 && m.Lines[ins - 1].TrimStart().StartsWith('&')) ins--;
        if (ins > 0 && m.Lines[ins - 1].TrimStart().StartsWith("//")) return null;
        string indent = new(m.Lines[mi.StartLine].TakeWhile(c => c is ' ' or '\t').ToArray());
        var sb = new System.Text.StringBuilder();
        void L(string s) => sb.Append(indent).Append(s).Append('\n');
        L("// ");
        if (mi.Params.Count > 0 || mi.IsFunction) L("//");
        if (mi.Params.Count > 0)
        {
            L("// Параметры:");
            foreach (var p in mi.Params) L($"//  {p.Name} - Произвольный - ");
            if (mi.IsFunction) L("//");
        }
        if (mi.IsFunction)
        {
            L("// Возвращаемое значение:");
            L($"//  {(string.IsNullOrEmpty(mi.ReturnType) ? "Произвольный" : mi.ReturnType)} - ");
        }
        L("//");
        return (ins, sb.ToString(), ins, indent.Length + 3);
    }
}
