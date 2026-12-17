using System;
using System.Collections.Generic;
using System.Linq;
using Kind = OneCAssist.Completion.BslSyntax.Kind;
using Node = OneCAssist.Completion.BslSyntax.Node;

namespace OneCAssist.Completion;

// Only bind calls to unique, complete local declarations outside conditional compilation.
internal static class SemanticDiagnostics
{
    internal static void Check(ModuleModel model, List<Problem> problems, MetadataIndex? md = null)
    {
        if (model.Methods.Count == 0) return;
        var unsafeLines = new int[model.LineCount + 1];
        int depth = 0;
        for (int i = 0; i < model.LineCount; i++)
        {
            var code = model.CodeLine(i).TrimStart();
            bool conditional = depth != 0;
            if (code.StartsWith('#'))
            {
                string key = code[1..].TrimStart().Split(' ', '\t')[0].ToUpperInvariant();
                if (key is "ЕСЛИ" or "IF") depth++;
                if (key is "КОНЕЦЕСЛИ" or "ENDIF") depth = Math.Max(0, depth - 1);
                conditional |= key is not ("ОБЛАСТЬ" or "КОНЕЦОБЛАСТИ" or "REGION" or "ENDREGION");
            }
            unsafeLines[i + 1] = unsafeLines[i] + (conditional ? 1 : 0);
        }

        var valid = new Dictionary<int, MethodInfo>();
        var declarations = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var method in model.Methods)
        {
            bool unique = seen.Add(method.Name);
            if (!unique) declarations.Remove(method.Name);
            if (!ModuleModel.IsEndLine(model.CodeLine(method.EndLine)) ||
                unsafeLines[method.StartLine] != unsafeLines[method.EndLine + 1]) continue;
            bool closed = false;
            int headerDepth = 0;
            for (int i = method.StartLine; i < method.EndLine && i <= method.StartLine + 30; i++)
            {
                string line = model.CodeLine(i);
                if (line.Contains(';')) break;
                foreach (char ch in line)
                {
                    if (ch == '(') headerDepth++;
                    if (ch == ')' && --headerDepth == 0) { closed = true; break; }
                }
                if (closed) break;
            }
            if (!closed) continue;
            valid.Add(method.StartLine, method);
            if (unique && method.Params.All(p => p.Default != "") &&
                (method.ParamsText.Length == 0 || ModuleModel.SplitTopLevel(method.ParamsText).Count() == method.Params.Count))
                declarations.Add(method.Name, method);
        }

        var pending = new Stack<(Node node, Kind parent)>();
        foreach (var root in model.Syntax.Root.Children)
        {
            if (root.Kind != Kind.Method || !valid.ContainsKey(root.Line)) continue;
            pending.Push((root, Kind.Module));
            while (pending.TryPop(out var item))
            {
                var (node, parent) = item;
                if (node.Kind is Kind.Method or Kind.Branch) CheckFlow(model, node, problems);
                if (node.Kind == Kind.Call && node.Children is [{ Kind: Kind.Name } target, ..] &&
                    declarations.TryGetValue(target.Text, out var method))
                    CheckCall(model, node, target, method, parent, problems);
                else if (md != null && node.Kind == Kind.Call && node.Children is [{ Kind: Kind.Member } member, ..] &&
                    md.ResolveExport(model, valid[root.Line], member) is { } export)
                    CheckCall(model, node, member, export, parent, problems);
                foreach (var child in node.Children) pending.Push((child, node.Kind));
            }
        }
    }

    private static void CheckFlow(ModuleModel model, Node block, List<Problem> problems)
    {
        for (int i = 1; i < block.Children.Length; i++)
        {
            var prev = block.Children[i - 1];
            var next = block.Children[i];
            if (prev.Kind is not (Kind.Return or Kind.Jump or Kind.Raise) || next.Line <= prev.Line ||
                next.Kind is not (Kind.Assignment or Kind.Expression or Kind.Return or Kind.Raise)) continue;
            string stop = model.CodeLine(prev.Line).Trim();
            string line = model.CodeLine(next.Line);
            if (!stop.EndsWith(';') || !stop.StartsWith(prev.Text, StringComparison.OrdinalIgnoreCase) ||
                stop.Count(c => c == ';') != 1 || !line.TrimEnd().EndsWith(';') ||
                line.Contains('~') || line.Count(c => c == ';') != 1 || !line.AsSpan(0, next.Col).Trim().IsEmpty) continue;
            bool adjacent = true;
            for (int j = prev.Line + 1; j < next.Line; j++)
                if (!string.IsNullOrWhiteSpace(model.CodeLine(j))) { adjacent = false; break; }
            if (!adjacent) continue;
            problems.Add(new(next.Line, next.Col, Severity.Warning, $"Недостижимый код после «{prev.Text}»",
                new QuickFix("Закомментировать недостижимую строку", next.Line, next.Col, next.Col, "// ")));
        }
    }

    // The expression parser recovers from missing delimiters and discards a trailing comma.
    // Recheck the source span before suggesting any edit. Masked strings preserve column positions.
    internal static void CheckCall(ModuleModel model, Node call, Node target, MethodInfo method, Kind parent, List<Problem> problems)
    {
        int depth = 0, count = 0;
        Span<char> closers = stackalloc char[64];
        bool value = false;
        (int line, int col)? missing = null;
        int missingIndex = -1;
        for (int i = call.Line; i < model.LineCount && i <= call.Line + 256; i++)
        {
            string code = model.CodeLine(i);
            if (ModuleModel.IsEndLine(code) || code.TrimStart().StartsWith('#')) return;
            for (int col = i == call.Line ? call.Col + 1 : 0; col < code.Length; col++)
            {
                char c = code[col];
                if (char.IsWhiteSpace(c)) continue;
                if (c == ';') return;
                if (c is '(' or '[')
                {
                    if (depth == closers.Length) return;
                    closers[depth++] = c == '(' ? ')' : ']';
                    value = true;
                    continue;
                }
                if (depth > 0)
                {
                    if (c is ')' or ']' && closers[--depth] != c) return;
                    continue;
                }
                if (c == ']') return;
                if (c is not (',' or ')')) { value = true; continue; }
                if (!value && missing == null && count < method.Params.Count && method.Params[count].Default == null)
                {
                    missing = (i, col);
                    missingIndex = count;
                }
                if (count > 0 || value || c == ',') count++;
                value = false;
                if (c == ',') continue;
                if (count > method.Params.Count)
                    problems.Add(new(target.Line, target.Col, Severity.Error,
                        $"Лишние аргументы «{method.Name}». Передано {count}, допустимо {method.Params.Count}"));
                else
                {
                    for (int n = count; missing == null && n < method.Params.Count; n++)
                        if (method.Params[n].Default == null) { missing = (i, col); missingIndex = n; }
                    if (missing is { } pos)
                    {
                        string placeholder = (missingIndex >= count && count > 0 ? ", " : "") + "Неопределено";
                        problems.Add(new(target.Line, target.Col, Severity.Error,
                            $"Не передан обязательный параметр «{method.Params[missingIndex].Name}» метода «{method.Name}»",
                            missingIndex <= count ? new QuickFix("Вставить Неопределено", pos.line, pos.col, pos.col,
                                placeholder, pos.line, pos.col + placeholder.Length) : null));
                    }
                }
                if (!method.IsFunction && !method.Async && parent is not (Kind.Expression or Kind.Await))
                    problems.Add(new(target.Line, target.Col, Severity.Error,
                        $"Процедура «{method.Name}» не возвращает значение"));
                return;
            }
        }
    }
}
