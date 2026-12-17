using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Kind = OneCAssist.Completion.BslSyntax.Kind;
using Node = OneCAssist.Completion.BslSyntax.Node;

namespace OneCAssist.Completion;

internal enum EditCommand { Duplicate, Up, Down, Variable, Method, Create }

// Coordinates are zero-based in normalized text. All edits use a single replacement.
internal sealed record EditorEdit(int First, int Last, string Replacement, int TargetLine, int TargetCol);

internal static class EditorEdits
{
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex DynamicScope = new(@"(?<![\w.])(?:Вычислить|Eval|Выполнить|Execute)\b", RO);
    private static readonly Regex Assignment = new(@"^\s*(?:[\p{L}_]\w*\s*=\s*|(?:Возврат|Return)\s+)$", RO);
    private static readonly Regex Directive = new(@"^&(?:НаКлиенте|НаСервере|НаСервереБезКонтекста|НаКлиентеНаСервереБезКонтекста|AtClient|AtServer|AtServerNoContext|AtClientAtServerNoContext)$", RO);

    internal static EditorEdit? Plan(ModuleModel m, int offset, int length, EditCommand command, out string error)
    {
        error = "Не удалось определить границы выделения";
        if (offset < 0 || offset > m.Text.Length || length < 0 || length > m.Text.Length - offset) return null;
        int line = m.Text.AsSpan(0, offset).Count('\n');
        int col = offset - (offset == 0 ? 0 : m.Text.LastIndexOf('\n', offset - 1) + 1);
        string selection = m.Text.Substring(offset, length);
        int last = line + selection.Count(c => c == '\n') - (selection.EndsWith('\n') ? 1 : 0);
        string[] lines = m.Lines;
        if (command is EditCommand.Duplicate or EditCommand.Up or EditCommand.Down)
        {
            string body = string.Join("\n", lines[line..(last + 1)]);
            error = "Достигнута граница модуля";
            return command switch
            {
                EditCommand.Duplicate => new(line, last, body + "\n" + body, last + 1, col),
                EditCommand.Up when line > 0 => new(line - 1, last, body + "\n" + lines[line - 1], line - 1, col),
                EditCommand.Down when last + 1 < lines.Length => new(line, last + 1, lines[last + 1] + "\n" + body, line + 1, col),
                _ => null
            };
        }

        error = "Выберите код внутри завершённой процедуры или функции";
        if (m.MethodAt(line) is not { } caller || line <= caller.StartLine || last >= caller.EndLine ||
            !ModuleModel.IsEndLine(m.CodeLine(caller.EndLine))) return null;
        if (command == EditCommand.Variable)
        {
            error = "Выделите правую часть простого присваивания или значение возврата без «;»";
            if (line != last || selection.Contains('\n') || string.IsNullOrWhiteSpace(selection)) return null;
            string code = m.CodeLine(line);
            int end = col + length;
            if (end > code.Length || !Assignment.IsMatch(code[..col]) || code[end..].Trim() != ";" ||
                code[..end].Contains(';') || !CompleteStatements(m, line, line, null, Kind.Assignment, Kind.Return)) return null;
            string variable = FreeName(m, "НовоеЗначение");
            string prefix = Indent(lines[line]);
            var replacement = prefix + variable + " = " + selection.Trim() + ";\n" + lines[line][..col] + variable + lines[line][end..];
            return new(line, line, replacement, line, prefix.Length);
        }

        error = "Для нового метода нужен обычный модуль без неоднозначных директив в выделенной области";
        if (caller.Annotation != null && !Directive.IsMatch(caller.Annotation) ||
            Enumerable.Range(caller.StartLine, caller.EndLine - caller.StartLine).Any(i => m.CodeLine(i).TrimStart().StartsWith('#'))) return null;
        if (command == EditCommand.Create)
        {
            error = "Установите курсор на однострочный вызов отсутствующего метода модуля";
            string code = m.CodeLine(line);
            if (col > code.Length || col + length > code.Length) return null;
            var (word, member) = Navigation.WordAt(code[..col], code[col..]);
            if (word.Length == 0 || member || !Free(m, word) || m.FindVar(word, caller) != null ||
                m.Methods.Any(x => x.Name.Equals(word, StringComparison.OrdinalIgnoreCase))) return null;
            int start = col;
            while (start > 0 && CodeContext.IsIdentChar(code[start - 1])) start--;
            if (col + length > start + word.Length || !code[(start + word.Length)..].TrimStart().StartsWith('(') ||
                !CompleteStatements(m, line, line, start, Kind.Expression, Kind.Assignment, Kind.Return)) return null;
            var fix = Diagnostics.StubFix(m, caller, line, start, word);
            return new(fix.Line, fix.Line, lines[fix.Line] + fix.Text, fix.CaretLine, fix.CaretCol);
        }

        error = "Выделите целиком строки с простыми присваиваниями и вызовами";
        if (caller.Async || length == 0 || lines[line][..col].Trim().Length != 0 ||
            !selection.EndsWith('\n') && lines[last][(selection.LastIndexOf('\n') < 0 ? col + length : selection.Length - selection.LastIndexOf('\n') - 1)..].Trim().Length != 0)
            return null;
        if (!CompleteStatements(m, line, last, null, Kind.Expression, Kind.Assignment)) return null;
        // A name inside dynamically evaluated text may be either an input or a later read.
        error = "Извлечение недоступно в методе с динамическим выполнением кода";
        for (int i = caller.StartLine; i <= caller.EndLine; i++)
            if (DynamicScope.IsMatch(m.CodeLine(i))) return null;

        var bindings = m.Bindings.Values.Where(b => b.Symbol.Method == caller && line <= b.Site.Line && b.Site.Line <= last)
            .OrderBy(b => b.Site.Line).ThenBy(b => b.Site.Col).ToArray();
        var locals = bindings.Where(b => b.Declaration).Select(b => b.Symbol).ToHashSet();
        var outputs = m.Bindings.Values.Where(b => b.Site.Line > last && locals.Contains(b.Symbol)).Select(b => b.Symbol).Distinct().ToArray();
        error = "Для извлечения требуется не больше одной новой переменной, используемой ниже";
        if (outputs.Length > 1 || bindings.Any(b => locals.Contains(b.Symbol) && !b.Write && b.Site.Line <= b.Symbol.Line)) return null;
        // A later failure would skip the return and hide a value already assigned before the exception.
        if (outputs.Length == 1 && outputs[0].Line < last && InsideTry(m.Syntax.Root, line) &&
            Enumerable.Range(outputs[0].Line + 1, last - outputs[0].Line).Any(i => !string.IsNullOrWhiteSpace(m.CodeLine(i))))
        {
            error = "В блоке Попытка выделите код только до присваивания результата";
            return null;
        }
        var inputs = bindings.Select(b => b.Symbol).Where(s => !locals.Contains(s)).Distinct().Select(s => s.Name);
        string name = FreeName(m, "НовыйМетод");
        string call = name + "(" + string.Join(", ", inputs) + ")";
        string indent = Indent(lines[line]);
        string ret = outputs.Length == 0 ? "" : outputs[0].Name + " = ";
        string inner = string.Join("\n", lines[line..(last + 1)].Select(s => "\t" + s.TrimStart(' ', '\t')));
        string annotation = caller.Annotation == null ? "" : caller.Annotation + "\n";
        string declaration = outputs.Length == 0
            ? $"Процедура {call}\n{inner}\nКонецПроцедуры"
            : $"Функция {call}\n{inner}\n\tВозврат {outputs[0].Name};\nКонецФункции";
        string tail = string.Join("\n", lines[(last + 1)..(caller.EndLine + 1)]);
        return new(line, caller.EndLine, $"{indent}{ret}{call};\n{tail}\n\n{annotation}{declaration}", line, indent.Length + ret.Length);
    }

    private static bool InsideTry(Node root, int line)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            if (node.Line > line || node.End.line < line) continue;
            if (node.Kind == Kind.Block && node.Text.ToUpperInvariant() is "ПОПЫТКА" or "TRY" &&
                (node.Children.Length < 2 || line < node.Children[1].Line)) return true;
            foreach (var child in node.Children)
                if (child.Kind is Kind.Method or Kind.Block or Kind.Branch) stack.Push(child);
        }
        return false;
    }

    private static bool CompleteStatements(ModuleModel model, int first, int last, int? callColumn, params Kind[] kinds)
    {
        if (model.Syntax.Problems.Any(p => p.Line >= first && p.Line <= last)) return false;
        var required = new HashSet<int>();
        for (int line = first; line <= last; line++)
        {
            string text = model.Lines[line].TrimStart();
            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal)) continue;
            string code = model.CodeLine(line).TrimEnd();
            if (!code.EndsWith(';') || code.Count(c => c == ';') != 1) return false;
            required.Add(line);
        }
        if (required.Count == 0) return false;
        var stack = new Stack<Node>();
        var parts = new Stack<Node>();
        bool foundCall = callColumn == null;
        stack.Push(model.Syntax.Root);
        while (stack.TryPop(out var node))
        {
            int line = node.Line;
            if (required.Contains(line) && node.End.line == line && kinds.Contains(node.Kind))
            {
                if (node.Col != Indent(model.Lines[line]).Length) return false;
                if (node.Kind == Kind.Expression && node.Children[0].Kind != Kind.Call) return false;
                parts.Push(node);
                while (parts.TryPop(out var part))
                {
                    if (part.Kind is Kind.Missing or Kind.Await || part.Line != line) return false;
                    if (part.Kind == Kind.Call && part.Children[0].Kind == Kind.Name && part.Children[0].Col == callColumn)
                        foundCall = true;
                    foreach (var child in part.Children) parts.Push(child);
                }
                required.Remove(line);
                if (required.Count == 0) return foundCall;
                continue;
            }
            foreach (var child in node.Children) stack.Push(child);
        }
        return false;
    }

    private static string Indent(string s) => s[..(s.Length - s.TrimStart(' ', '\t').Length)];
    private static bool Free(ModuleModel m, string name) =>
        !ModuleModel.ReservedWords.Contains(name) && !BslLibrary.Globals.ContainsKey(name) &&
        m.Md?.GlobalModuleMethods().Contains(name, StringComparer.OrdinalIgnoreCase) != true;

    private static string FreeName(ModuleModel m, string stem)
    {
        string name = stem;
        for (int n = 2; m.Words.ContainsKey(name) || !Free(m, name); n++) name = stem + n;
        return name;
    }
}
