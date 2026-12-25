using System;
using System.Collections.Generic;
using System.Linq;
using Kind = OneCAssist.Completion.BslSyntax.Kind;
using Node = OneCAssist.Completion.BslSyntax.Node;

namespace OneCAssist.Completion;

internal static class QualityChecks
{
    internal static void Check(ModuleModel model, List<Problem> problems)
    {
        DuplicateRuns(model, problems);
        // FlowAt replays a method up to the call site. Bound the total work on large generated modules.
        int flowBudget = 50000;
        var scopes = model.Methods.ToDictionary(m => m.StartLine);
        var stack = new Stack<(Node node, bool loop, MethodInfo? scope)>();
        stack.Push((model.Syntax.Root, false, null));
        while (stack.TryPop(out var entry))
        {
            var (node, loop, scope) = entry;
            if (node.Kind == Kind.Method) scope = scopes.GetValueOrDefault(node.Line);
            if (node.Kind == Kind.Block && node.Text.ToUpperInvariant() is "ДЛЯ" or "ПОКА" or "FOR" or "WHILE")
            {
                foreach (var branch in node.Children)
                    foreach (var item in branch.Children)
                        stack.Push((item, loop || item.Kind is not (Kind.ForEach or Kind.Range), scope));
                continue;
            }
            if (node.Kind == Kind.Block && node.End.line < model.LineCount &&
                node.Children.LastOrDefault() is { Children.Length: 0 } handler &&
                handler.Text.ToUpperInvariant() is "ИСКЛЮЧЕНИЕ" or "EXCEPT" &&
                node.End.line > handler.Line && node.End.line - handler.Line < 100 &&
                Enumerable.Range(handler.Line + 1, node.End.line - handler.Line - 1).All(i => string.IsNullOrWhiteSpace(model.Lines[i])))
                problems.Add(new(handler.Line, handler.Col, Severity.Warning, "Пустая обработка исключения. Обработайте ошибку или поясните причину пропуска."));

            if (node.Kind == Kind.Call && node.Children.FirstOrDefault() is { Kind: Kind.Member, Children: [var owner] } method)
            {
                string name = method.Text.ToUpperInvariant();
                if (loop && owner is { Kind: Kind.Member, Children: [{ Kind: Kind.Name } root] } &&
                    (root.Text.Equals("Справочники", StringComparison.OrdinalIgnoreCase) && name is "НАЙТИПОКОДУ" or "НАЙТИПОНАИМЕНОВАНИЮ" or "НАЙТИПОРЕКВИЗИТУ" ||
                     root.Text.Equals("Документы", StringComparison.OrdinalIgnoreCase) && name == "НАЙТИПОНОМЕРУ") &&
                    model.FindVar(root.Text, scope) == null)
                    problems.Add(new(method.Line, method.Col, Severity.Hint, "Поиск в базе внутри цикла. Проверьте возможность получить данные заранее."));

                if (owner.Kind == Kind.Name && name is "ВЫПОЛНИТЬ" or "ВЫПОЛНИТЬПАКЕТ" or "ВСТАВИТЬ" or "ДОБАВИТЬ" &&
                    flowBudget > 0 && scope != null && model.FindVar(owner.Text, scope) is { } variable &&
                    (flowBudget -= scope.EndLine - scope.StartLine + 1 + model.Syntax.Root.Children.Length + model.ModuleVars.Count) >= 0 &&
                    model.FlowAt(scope, owner.Line, owner.Col)?.TypeOf(variable)?.Name is { } type &&
                    (type.ToUpperInvariant() is "МАССИВ" or "СТРУКТУРА" or "ТАБЛИЦАЗНАЧЕНИЙ" && name.StartsWith("ВЫПОЛНИТЬ", StringComparison.Ordinal) ||
                     type.Equals("Запрос", StringComparison.OrdinalIgnoreCase) && name is "ВСТАВИТЬ" or "ДОБАВИТЬ"))
                    problems.Add(new(method.Line, method.Col, Severity.Warning, $"Проверьте тип «{owner.Text}». У типа «{type}» нет метода «{method.Text}»."));
            }
            foreach (var child in node.Children) stack.Push((child, loop, scope));
        }
    }

    private const int DuplicateRun = 5;

    // Match whole statements verbatim except for indentation. Keep literals and comments significant.
    // Three or four equal lines are everyday 1C code: reporting them only buries real problems.
    private static void DuplicateRuns(ModuleModel model, List<Problem> problems)
    {
        var seen = new Dictionary<string, int>();
        var run = new Queue<string>();
        int next = 0;
        for (int i = 0; i < model.LineCount; i++)
        {
            string code = model.CodeLine(i).Trim();
            if (code.Length is < 5 or > 512 || !code.EndsWith(';') || !(code.Contains('=') || code.Contains('(')) ||
                !CodeContext.IsIdentChar(code[0]) || model.Lines[i].Length > 1024)
            { run.Clear(); continue; }
            run.Enqueue(model.Lines[i].Trim());
            if (run.Count > DuplicateRun) run.Dequeue();
            if (run.Count < DuplicateRun || run.Distinct().Count() < DuplicateRun) continue;
            string key = string.Join('\n', run);
            int first = i - DuplicateRun + 1;
            if (seen.TryAdd(key, first) || first < seen[key] + DuplicateRun) continue;
            if (first >= next)
                problems.Add(new(first, 0, Severity.Hint, $"Повтор кода из строки {seen[key] + 1}. Рассмотрите выделение метода."));
            next = i + 1;
        }
    }

    internal sealed record Batch(int First, int Last, string Before, string After, QuickFix[] Changes)
    {
        // The whitelist only allows single-line replacements. A caret inside a
        // replaced token moves to its end. At a boundary it stays on that side.
        internal int MoveColumn(int line, int column)
        {
            int delta = 0;
            foreach (var fix in Changes)
            {
                if (line != fix.Line || column <= fix.Col) continue;
                if (column < fix.EndCol) return fix.Col + delta + fix.Text.Length;
                delta += fix.Text.Length - (fix.EndCol - fix.Col);
            }
            return column + delta;
        }
    }

    internal static Batch? Plan(ModuleModel model, IEnumerable<Problem> problems)
        => PlanChanges(model, problems.Select(p => p.Fix).OfType<QuickFix>());

    internal static Batch? PlanChanges(ModuleModel model, IEnumerable<QuickFix> changes)
    {
        var edits = changes.Where(Safe).Distinct().Take(501)
            .OrderBy(f => f.Line).ThenBy(f => f.Col).ToArray();
        if (edits.Length is 0 or > 500) return null;
        int first = edits[0].Line, last = edits[^1].Line;
        string[] lines = model.Lines[first..(last + 1)];
        string before = string.Join("\n", lines);
        for (int i = edits.Length - 1; i >= 0; i--)
        {
            var edit = edits[i];
            if (i > 0 && edits[i - 1].Line == edit.Line && edits[i - 1].EndCol > edit.Col) return null;
            string line = lines[edit.Line - first];
            lines[edit.Line - first] = line[..edit.Col] + edit.Text + line[edit.EndCol..];
        }
        return new(first, last, before, string.Join("\n", lines), edits);

        bool Safe(QuickFix f)
        {
            if (f.Line < 0 || f.Line >= model.LineCount || f.Col < 0 || f.EndCol <= f.Col ||
                f.EndCol > model.Lines[f.Line].Length || f.CaretLine >= 0) return false;
            string code = model.CodeLine(f.Line);
            if (f.EndCol > code.Length || code.AsSpan().TrimStart() is ['#' or '|', ..]) return false;
            string old = code[f.Col..f.EndCol];
            if (model.Lines[f.Line][f.Col..f.EndCol] != old) return false;
            // Never replace a fragment of a longer, ambiguous operator such as === or &&&.
            const string operators = "=!<>&|";
            if (old.Length == 2 && (f.Col > 0 && operators.Contains(code[f.Col - 1]) ||
                f.EndCol < code.Length && operators.Contains(code[f.EndCol]))) return false;
            return (old, f.Text) switch
            {
                (";", "") => code[..f.Col].TrimEnd().EndsWith(';'),
                ("==", "=") or ("!=", "<>") => true,
                ("&&", "И" or " И" or "И " or " И ") or ("||", "ИЛИ" or " ИЛИ" or "ИЛИ " or " ИЛИ ") => true,
                _ => false,
            };
        }
    }
}
