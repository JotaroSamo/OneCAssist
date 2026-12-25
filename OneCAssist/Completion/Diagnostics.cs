using System;
using System.Collections.Generic;
using System.Linq;
using OneCAssist.Metadata;
using Kind = OneCAssist.Completion.BslSyntax.Kind;
using Node = OneCAssist.Completion.BslSyntax.Node;

namespace OneCAssist.Completion;

internal enum Severity { Error, Warning, Hint }

/// <summary>
/// An edit that fixes a problem (Alt+Enter): replace columns Col..EndCol of line Line with Text (may contain line
/// breaks). CaretLine/CaretCol: where to put the caret afterwards in the new text (-1: at the end of the insertion).
/// </summary>
internal sealed record QuickFix(string Title, int Line, int Col, int EndCol, string Text, int CaretLine = -1, int CaretCol = 0);

internal sealed record Problem(int Line, int Col, Severity Severity, string Message, QuickFix? Fix = null);

/// <summary>
/// Module checks that are certain enough to show without a compiler: unbalanced blocks, a missing or extra ';',
/// a value returned from a procedure, client/server context errors in form modules, duplicate methods,
/// unused Перем, and likely typos (an unknown name one letter away from a known one).
/// Unknown names that are not close to anything are never reported: they may be platform functions
/// missing from the reference or attributes of the form/object.
/// </summary>
internal static class Diagnostics
{
    private static readonly Dictionary<string, string[]> CloserOf = new(StringComparer.OrdinalIgnoreCase)
    {
        ["КонецЕсли"] = new[] { "Если" }, ["КонецЦикла"] = new[] { "Для", "Пока" }, ["КонецПопытки"] = new[] { "Попытка" },
        ["EndIf"] = new[] { "If" }, ["EndDo"] = new[] { "For", "While" }, ["EndTry"] = new[] { "Try" },
    };
    private static readonly HashSet<string> BlockOpeners = new(StringComparer.OrdinalIgnoreCase) { "Если", "Для", "Пока", "Попытка", "If", "For", "While", "Try" };
    private static readonly Dictionary<string, string> CloserName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Если"] = "КонецЕсли", ["Для"] = "КонецЦикла", ["Пока"] = "КонецЦикла", ["Попытка"] = "КонецПопытки",
        ["If"] = "EndIf", ["For"] = "EndDo", ["While"] = "EndDo", ["Try"] = "EndTry",
    };
    private static readonly HashSet<string> BlockContinuers = new(StringComparer.OrdinalIgnoreCase)
    {
        "КонецЕсли", "КонецЦикла", "КонецПопытки", "КонецПроцедуры", "КонецФункции", "ИначеЕсли", "Иначе", "Исключение",
        "EndIf", "EndDo", "EndTry", "EndProcedure", "EndFunction", "ElsIf", "Else", "Except",
    };
    private static readonly HashSet<string> EmptyAfter = new(StringComparer.OrdinalIgnoreCase)
        { "Тогда", "Цикл", "Попытка", "Иначе", "Исключение", "Then", "Do", "Try", "Else", "Except" };

    private readonly record struct Word(string Text, int Col, bool AfterDot, char Next, string? Prev);

    /// <summary>Identifiers of a code line with the next significant character after each.</summary>
    private static List<Word> Words(string code)
    {
        var res = new List<Word>();
        string? prev = null;
        int i = 0;
        while (i < code.Length)
        {
            if (!(char.IsLetter(code[i]) || code[i] == '_')) { i++; continue; }
            int s = i;
            while (i < code.Length && CodeContext.IsIdentChar(code[i])) i++;
            int p = s - 1;
            while (p >= 0 && code[p] is ' ' or '\t') p--;
            int n = i;
            while (n < code.Length && code[n] is ' ' or '\t') n++;
            string w = code[s..i];
            res.Add(new Word(w, s, p >= 0 && code[p] == '.', n < code.Length ? code[n] : '\n', prev));
            prev = w;
        }
        return res;
    }

    public static List<Problem> Check(ModuleModel m, MetadataIndex? md = null, bool unusedLocals = false, bool strict = false)
    {
        var res = new List<Problem>();
        try
        {
            Duplicates(m, res);
            res.AddRange(m.Syntax.Problems);
            var ctx = new Ctx(m, md);
            foreach (var mi in m.Methods)
            {
                CheckMethod(m, mi, ctx, res);
                if (unusedLocals) UnreadAssignments(m, mi, ctx, res);
            }
            Semicolons(m, res);
            SemanticDiagnostics.Check(m, res, md);
            RepeatedQueries(m, res);
            QualityChecks.Check(m, res);
            if (md != null) QueryChecks.Check(m, md, res);
        }
        catch (Exception ex) when (!strict) { Log.Debug("diagnostics: " + ex.Message); }
        res.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Col.CompareTo(b.Col));
        return res;
    }

    // Report only locals with a confirmed assignment and no possible read.
    // Unparsed references count as reads, even in unfinished expressions.
    private static void UnreadAssignments(ModuleModel model, MethodInfo method, Ctx ctx, List<Problem> result)
    {
        if (!ModuleModel.IsEndLine(model.CodeLine(method.EndLine))) return;
        var candidates = method.Vars.Values.Where(v => v.Kind == VarKind.Local &&
            !ctx.Known.Contains(v.Name) && !v.Name.StartsWith('_')).ToHashSet();
        if (candidates.Count == 0) return;
        var writes = new Dictionary<VarInfo, Node>();
        for (int line = method.StartLine + 1; line < method.EndLine; line++)
        {
            string code = model.CodeLine(line);
            if (code.TrimStart().StartsWith('#')) return;
            foreach (var word in Words(code))
            {
                if (word.AfterDot) continue;
                if (word.Text.ToUpperInvariant() is "ВЫПОЛНИТЬ" or "ВЫЧИСЛИТЬ" or "EXECUTE" or "EVAL") return;
                if (!method.Vars.TryGetValue(word.Text, out var symbol) || !candidates.Contains(symbol)) continue;
                if (model.Bindings.TryGetValue((line, word.Col), out var binding) && binding.Symbol == symbol)
                {
                    if (binding.Write) { writes.TryAdd(symbol, binding.Site); continue; }
                    if (binding.Declaration) continue;
                }
                candidates.Remove(symbol);
            }
        }
        foreach (var (symbol, node) in writes)
            if (candidates.Contains(symbol))
                result.Add(new Problem(node.Line, node.Col, Severity.Hint,
                    $"Переменной «{symbol.Name}» присвоено значение, но оно не читается"));
    }

    private static void RepeatedQueries(ModuleModel m, List<Problem> res)
    {
        // A collection or range expression is evaluated before the loop body.
        var todo = new Stack<(Node node, bool repeated)>();
        todo.Push((m.Syntax.Root, false));
        while (todo.TryPop(out var entry))
        {
            var (node, repeated) = entry;
            if (node.Kind == Kind.Block && node.Text.ToUpperInvariant() is "ДЛЯ" or "FOR" or "ПОКА" or "WHILE")
            {
                foreach (var branch in node.Children)
                    foreach (var child in branch.Children)
                        todo.Push((child, repeated || child.Kind is not (Kind.ForEach or Kind.Range)));
                continue;
            }
            if (repeated && node.Kind == Kind.Call && node.Children is
                [{ Kind: Kind.Member, Children: [{ Kind: Kind.Name } receiver] } member] &&
                member.Text.ToUpperInvariant() is "ВЫПОЛНИТЬ" or "ВЫПОЛНИТЬПАКЕТ" or "ВЫПОЛНИТЬПАКЕТСПРОМЕЖУТОЧНЫМИДАННЫМИ" &&
                m.MethodAt(receiver.Line) is { } method && m.FindVar(receiver.Text, method) is { } variable &&
                string.Equals(m.FlowAt(method, receiver.Line, receiver.Col)?.TypeOf(variable)?.Name, "Запрос", StringComparison.OrdinalIgnoreCase))
                res.Add(new(member.Line, member.Col, Severity.Hint,
                    "Запрос в цикле может выполняться многократно. Проверьте, можно ли получить данные одним запросом до цикла."));
            foreach (var child in node.Children) todo.Push((child, repeated));
        }
    }

    private static void Duplicates(ModuleModel m, List<Problem> res)
    {
        var seen = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mi in m.Methods)
        {
            if (seen.TryGetValue(mi.Name, out var first) && !InPreprocessorBranches(m, first.EndLine, mi.StartLine))
                res.Add(new Problem(mi.StartLine, Navigation.ColOf(m, mi.StartLine, mi.Name), Severity.Error,
                    $"Метод «{mi.Name}» уже объявлен в строке {first.StartLine + 1}"));
            else seen[mi.Name] = mi;
        }
    }

    /// <summary>Per-module data shared by the checks of all methods (built once: big modules have thousands of methods).</summary>
    private sealed class Ctx
    {
        public readonly HashSet<string> Known;            // reserved words, globals, types, module vars and methods, metadata globals
        public readonly HashSet<string> FormAttributes;    // attributes of the recognized form (metadata), may be empty
        public readonly List<string> MethodNames;          // module methods + global functions: typo candidates
        public readonly Dictionary<string, string?> Typos = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Created = new(StringComparer.OrdinalIgnoreCase); // missing methods already reported
        public readonly MetadataIndex? Metadata;
        public readonly HashSet<string> GlobalExports = new(StringComparer.OrdinalIgnoreCase); // called without a prefix
        public readonly ExecSide ModuleSide;               // common module: from its flags
        public Ctx(ModuleModel m, MetadataIndex? md)
        {
            Metadata = md;
            if (md != null) GlobalExports.UnionWith(md.GlobalModuleMethods());
            if (!m.IsFormModule && m.Owner is { Kind: "Common", Object: { } common }) ModuleSide = Directives.SideOf(common);
            Known = new HashSet<string>(ModuleModel.ReservedWords, StringComparer.OrdinalIgnoreCase);
            Known.UnionWith(m.ModuleVars.Keys);
            Known.UnionWith(m.Methods.Select(x => x.Name));
            Known.UnionWith(BslLibrary.Globals.Keys);
            Known.UnionWith(BslLibrary.Types.Keys);
            Known.UnionWith(Directives.FormContext);
            if (m.IsFormModule && BslLibrary.Types.TryGetValue("ФормаКлиентскогоПриложения", out var formType)) Known.UnionWith(formType.Members.Keys);
            if (md != null)
            {
                Known.UnionWith(md.Globals(m.Owner).Select(g => g.name));
                Known.UnionWith(md.GlobalModuleMethods()); // exports of global common modules are called without a prefix
            }
            FormAttributes = m.Owner?.Form is { } f
                ? new HashSet<string>(f.Attributes.Select(a => a.Name), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            MethodNames = m.Methods.Select(x => x.Name).Concat(BslLibrary.Globals.Values.Where(g => g.IsMethod).Select(g => g.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>"#Если Клиент … #Иначе …" between two methods of the same name: a legal way to have two versions.</summary>
    private static bool InPreprocessorBranches(ModuleModel m, int from, int to)
    {
        for (int li = from; li <= to && li < m.LineCount; li++)
        {
            string t = m.Lines[li].TrimStart(' ', '\t');
            if (t.StartsWith("#Иначе", StringComparison.OrdinalIgnoreCase) || t.StartsWith("#Else", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("#КонецЕсли", StringComparison.OrdinalIgnoreCase) || t.StartsWith("#EndIf", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void CheckMethod(ModuleModel m, MethodInfo mi, Ctx ctx, List<Problem> res)
    {
        // blocks
        var stack = new Stack<(string word, int line, int col)>();
        bool closed = ModuleModel.IsEndLine(m.CodeLine(mi.EndLine));
        int last = closed ? mi.EndLine - 1 : mi.EndLine;
        var side = Directives.SideOf(mi, m.IsFormModule);
        var formAttrs = Directives.NoContext(side) ? ctx.FormAttributes : null;
        var runs = side != ExecSide.Unknown ? side : ctx.ModuleSide;

        for (int li = mi.StartLine + 1; li <= last; li++)
        {
            var words = Words(m.CodeLine(li));
            for (int k = 0; k < words.Count; k++)
            {
                var w = words[k];
                if (w.AfterDot) continue;
                if (BlockOpeners.Contains(w.Text)) stack.Push((w.Text, li, w.Col));
                else if (CloserOf.TryGetValue(w.Text, out var opens))
                {
                    if (stack.Count > 0 && opens.Contains(stack.Peek().word, StringComparer.OrdinalIgnoreCase)) stack.Pop();
                    else if (stack.Count > 0)
                    {
                        var top = stack.Pop();
                        res.Add(new Problem(li, w.Col, Severity.Error, $"{w.Text} закрывает «{top.word}» из строки {top.line + 1}: ожидался {CloserName[top.word]}"));
                    }
                    else res.Add(new Problem(li, w.Col, Severity.Error, $"Лишний {w.Text}: нет открывающего {string.Join("/", opens)}"));
                }
                else if (!mi.IsFunction && w.Text.Equals("Возврат", StringComparison.OrdinalIgnoreCase) && w.Next != ';' && w.Next != '\n'
                         && !(k + 1 < words.Count && BlockContinuers.Contains(words[k + 1].Text) && char.IsLetter(w.Next))) // "Возврат КонецЕсли;"
                    res.Add(new Problem(li, w.Col, Severity.Error, "Процедура не может возвращать значение: уберите значение после Возврат или сделайте метод функцией"));

                if (runs != ExecSide.Unknown && !m.InConditional(li)) Availability(m, mi, ctx, runs, li, w, res);
                // client/server context of form modules
                if (side == ExecSide.Unknown) continue;
                bool call = w.Next == '(' && !string.Equals(w.Prev, "Новый", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(w.Prev, "New", StringComparison.OrdinalIgnoreCase);
                if (call && m.FindMethod(w.Text) is { } callee)
                {
                    var cs = Directives.SideOf(callee, true);
                    if (!Directives.CanCall(side, cs))
                        res.Add(new Problem(li, w.Col, Severity.Error,
                            $"{Directives.Title(cs)} метод «{callee.Name}» нельзя вызвать из {Directives.Title(side)}"));
                }
                if (Directives.NoContext(side) && !call && (Directives.FormContext.Contains(w.Text) || formAttrs?.Contains(w.Text) == true && !(BslLibrary.Globals.TryGetValue(w.Text, out var global) && !global.IsMethod)) // without the form a global property of the same name is meant
                    && m.FindVar(w.Text, mi) == null)
                    res.Add(new Problem(li, w.Col, Severity.Error, $"«{w.Text}»: контекст формы недоступен в {Directives.Title(side)}"));
            }
        }
        foreach (var (word, line, col) in stack)
            res.Add(new Problem(line, col, Severity.Error, $"Не закрыт блок «{word}»: нет {CloserName[word]}"));
        if (!closed)
            res.Add(new Problem(mi.StartLine, Navigation.ColOf(m, mi.StartLine, mi.Name), Severity.Error,
                $"Нет {(mi.IsFunction ? "КонецФункции" : "КонецПроцедуры")} у метода «{mi.Name}»"));
        else if (FirstWord(m.CodeLine(mi.EndLine)) is var endWord && endWord.StartsWith("Конец", StringComparison.OrdinalIgnoreCase)
                 && endWord.Equals(mi.IsFunction ? "КонецПроцедуры" : "КонецФункции", StringComparison.OrdinalIgnoreCase))
            res.Add(new Problem(mi.EndLine, m.CodeLine(mi.EndLine).Length - m.CodeLine(mi.EndLine).TrimStart().Length, Severity.Error,
                $"{(mi.IsFunction ? "Функция" : "Процедура")} «{mi.Name}» закрыта словом {endWord}"));

        UnusedAndTypos(m, mi, ctx, res);
    }

    /// <summary>Platform functions, types, managers and common modules that do not exist where this code runs.</summary>
    private static void Availability(ModuleModel m, MethodInfo mi, Ctx ctx, ExecSide side, int line, Word w, List<Problem> res)
    {
        bool isNew = string.Equals(w.Prev, "Новый", StringComparison.OrdinalIgnoreCase) || string.Equals(w.Prev, "New", StringComparison.OrdinalIgnoreCase);
        void Report(string what) => res.Add(new Problem(line, w.Col, Severity.Error, what));
        string place = Directives.IsClient(side) ? "на клиенте" : Directives.IsServer(side) ? "на сервере" : "в коде для клиента и сервера";
        if (isNew)
        {
            if (Directives.TypeMissing(w.Text, side)) Report($"Тип «{w.Text}» недоступен {place}");
            return;
        }
        if (w.Next == '(')
        {
            if (Directives.FunctionMissing(w.Text, side) && m.FindMethod(w.Text) == null && !ctx.GlobalExports.Contains(w.Text))
                Report($"«{w.Text}» недоступно {place}" + (Directives.IsClient(side) ? ": вынесите код в серверный метод" :
                    Directives.IsServer(side) ? ": вызовите из метода &НаКлиенте" : ""));
            return;
        }
        if (m.FindVar(w.Text, mi) != null || ctx.FormAttributes.Contains(w.Text)) return;
        if (w.Next == '.' && Directives.IsClient(side) && Directives.ServerOnlyGlobals.Contains(w.Text))
        {
            // Without the dump the attributes of the form are unknown.
            bool unsure = m.Owner == null && Directives.MaybeAttribute.Contains(w.Text);
            res.Add(new Problem(line, w.Col, unsure ? Severity.Warning : Severity.Error, $"«{w.Text}» недоступно на клиенте" +
                (unsure ? ", если это не реквизит формы" : "") + (w.Text.Equals("Перечисления", StringComparison.OrdinalIgnoreCase)
                ? ": используйте ПредопределенноеЗначение(\"Перечисление.Имя.Значение\")" : ": вынесите код в метод &НаСервере")));
        }
        else if (w.Next == '.' && Directives.IsServer(side) && Directives.ClientOnlyGlobals.Contains(w.Text))
            Report($"«{w.Text}» недоступно на сервере");
        else if (w.Next == '.' && ctx.Metadata?.Config.Find(MdKind.CommonModule, w.Text) is { } module)
        {
            if (Directives.IsClient(side) && !module.Client && !module.ServerCall)
                Report($"Общий модуль «{module.Name}» недоступен на клиенте: в нём нет флагов «Клиент» и «Вызов сервера»");
            else if (Directives.IsServer(side) && !module.Server)
                Report($"Общий модуль «{module.Name}» недоступен на сервере: в нём нет флага «Сервер»");
        }
    }

    private static string FirstWord(string code)
    {
        string t = code.TrimStart(' ', '\t');
        int i = 0;
        while (i < t.Length && CodeContext.IsIdentChar(t[i])) i++;
        return t[..i];
    }

    private static void UnusedAndTypos(ModuleModel m, MethodInfo mi, Ctx ctx, List<Problem> res)
    {
        // Перем declared but never used in the method
        foreach (var v in mi.Vars.Values.Where(v => v.Declared && v.Kind == VarKind.Local))
        {
            int uses = 0;
            for (int li = mi.StartLine; li <= mi.EndLine; li++)
                uses += Navigation.Occurrences(m.CodeLine(li), v.Name).Count(o => !o.afterDot);
            if (uses <= 1)
                res.Add(new Problem(v.Line, Navigation.ColOf(m, v.Line, v.Name), Severity.Warning, $"Переменная «{v.Name}» объявлена, но не используется"));
        }

        var varNames = mi.Vars.Keys.Concat(m.ModuleVars.Keys).ToList();
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int li = mi.StartLine + 1; li <= mi.EndLine; li++)
            foreach (var w in Words(m.CodeLine(li)))
            {
                if (w.AfterDot || w.Text.Length < 5 || ctx.Known.Contains(w.Text) || mi.Vars.ContainsKey(w.Text) || reported.Contains(w.Text)) continue;
                if (string.Equals(w.Prev, "Новый", StringComparison.OrdinalIgnoreCase) || string.Equals(w.Prev, "New", StringComparison.OrdinalIgnoreCase)) continue;
                if (w.Next == '(')
                {
                    if (!ctx.Typos.TryGetValue(w.Text, out var sugg))
                        ctx.Typos[w.Text] = sugg = Closest(w.Text, ctx.MethodNames, w.Text.Length >= 8 ? 2 : 1);
                    if (sugg != null)
                    {
                        reported.Add(w.Text);
                        res.Add(new Problem(li, w.Col, Severity.Warning, $"Метод «{w.Text}» не найден. Возможно, «{sugg}»?",
                            new QuickFix($"Заменить на «{sugg}»", li, w.Col, w.Col + w.Text.Length, sugg)));
                    }
                    else if (LocalNamingRx.IsMatch(w.Text) && !ctx.Created.Contains(w.Text))
                    {
                        // "ЗаписатьНаСервере()" with no such method: the usual form pattern, offer to create it
                        reported.Add(w.Text);
                        ctx.Created.Add(w.Text);
                        res.Add(new Problem(li, w.Col, Severity.Hint, $"Метод «{w.Text}» не объявлен в модуле", StubFix(m, mi, li, w.Col, w.Text)));
                    }
                }
                else if (w.Text.Length >= 6 && m.Words.GetValueOrDefault(w.Text) == 1 && w.Next != '.' && w.Next != '='
                         && Closest(w.Text, varNames, 1) is { } vs)
                {
                    reported.Add(w.Text);
                    res.Add(new Problem(li, w.Col, Severity.Hint, $"«{w.Text}» нигде не присваивается. Возможно, опечатка в «{vs}»?"));
                }
            }
    }

    /// <summary>Names that by convention belong to this form module: "…НаСервере", "…НаКлиенте", "…НаСервереБезКонтекста".</summary>
    private static readonly System.Text.RegularExpressions.Regex LocalNamingRx = new(
        @"^[\p{L}_][\p{L}\p{Nd}_]*(?:НаСервере|НаКлиенте|НаСервереБезКонтекста|НаСервереБезКонтекста)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// A new method for an undeclared call, placed after the calling method. Parameters are named after the
    /// arguments when they are plain names; a call used as a value makes a function. The directive follows the
    /// name suffix (…НаСервере → &НаСервере), else the caller's.
    /// </summary>
    internal static QuickFix StubFix(ModuleModel m, MethodInfo caller, int line, int col, string name)
    {
        string code = m.CodeLine(line);
        int p = col - 1;
        while (p >= 0 && code[p] is ' ' or '\t') p--;
        bool isFunction = p >= 0 && (code[p] is '=' or '(' or ',' or '+' or '-' or '*' or '/' or '<' or '>' or '?'
                          || PrevWordIs(code, p, "Возврат", "Return", "Если", "If", "ИначеЕсли", "ElsIf", "Пока", "While", "И", "ИЛИ", "НЕ", "And", "Or", "Not"));
        var args = CallArgs(code, col + name.Length);
        var names = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i].Trim();
            string n = System.Text.RegularExpressions.Regex.IsMatch(a, @"^[\p{L}_][\p{L}\p{Nd}_]*$") && !ModuleModel.ReservedWords.Contains(a)
                ? a : (System.Text.RegularExpressions.Regex.Match(a, @"([\p{L}_][\p{L}\p{Nd}_]*)$") is { Success: true } mm && !ModuleModel.ReservedWords.Contains(mm.Value) ? mm.Value : "Параметр" + (i + 1));
            while (names.Contains(n, StringComparer.OrdinalIgnoreCase)) n += "1";
            names.Add(n);
        }
        string? dir = name.EndsWith("НаСервереБезКонтекста", StringComparison.OrdinalIgnoreCase) ? "&НаСервереБезКонтекста"
            : name.EndsWith("НаСервере", StringComparison.OrdinalIgnoreCase) ? "&НаСервере"
            : name.EndsWith("НаКлиенте", StringComparison.OrdinalIgnoreCase) ? "&НаКлиенте"
            : caller.Annotation?.Split(' ')[0];
        if (dir != null && !m.IsFormModule && caller.Annotation == null) dir = null;
        string kw = isFunction ? "Функция" : "Процедура", end = isFunction ? "КонецФункции" : "КонецПроцедуры";
        var sb = new System.Text.StringBuilder("\n\n");
        if (dir != null) sb.Append(dir).Append('\n');
        sb.Append(kw).Append(' ').Append(name).Append('(').Append(string.Join(", ", names)).Append(")\n\t\n");
        if (isFunction) sb.Append("\tВозврат Неопределено;\n");
        sb.Append(end);
        int endLine = Math.Min(caller.EndLine, m.LineCount - 1);
        int endCol = m.Lines[endLine].Length;
        return new QuickFix($"Создать {(isFunction ? "функцию" : "процедуру")} {(dir != null ? dir + " " : "")}{name}({string.Join(", ", names)})",
            endLine, endCol, endCol, sb.ToString(), endLine + 3 + (dir != null ? 1 : 0), 1);
    }

    private static bool PrevWordIs(string code, int p, params string[] words)
    {
        int e = p + 1, s = e;
        while (s > 0 && CodeContext.IsIdentChar(code[s - 1])) s--;
        if (s == e) return false;
        string w = code[s..e];
        return words.Any(x => x.Equals(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Top-level arguments of the call whose '(' follows position <paramref name="from"/> on the line.</summary>
    private static List<string> CallArgs(string code, int from)
    {
        var res = new List<string>();
        int i = from;
        while (i < code.Length && code[i] is ' ' or '\t') i++;
        if (i >= code.Length || code[i] != '(') return res;
        int depth = 0, start = i + 1;
        for (int k = i; k < code.Length; k++)
        {
            char c = code[k];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']')
            {
                depth--;
                if (depth == 0) { if (code[start..k].Trim().Length > 0 || res.Count > 0) res.Add(code[start..k]); return res; }
            }
            else if (c == ',' && depth == 1) { res.Add(code[start..k]); start = k + 1; }
        }
        return res;
    }

    /// <summary>The only candidate within the edit distance (ignoring case); null when none or ambiguous.</summary>
    private static string? Closest(string word, IEnumerable<string> candidates, int maxDist)
    {
        string? best = null; int bestD = int.MaxValue; bool tie = false;
        string wl = word.ToLowerInvariant();
        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Math.Abs(c.Length - word.Length) > maxDist) continue;
            int d = Distance(wl, c.ToLowerInvariant(), maxDist);
            if (d == 0) return null; // the name is known after all
            if (d > maxDist) continue;
            if (d < bestD) { best = c; bestD = d; tie = false; }
            else if (d == bestD) tie = true;
        }
        return tie ? null : best;
    }

    /// <summary>Damerau-Levenshtein (adjacent swaps count as one edit), capped.</summary>
    internal static int Distance(string a, string b, int cap)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int rowMin = int.MaxValue;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1);
                d[i, j] = v;
                rowMin = Math.Min(rowMin, v);
            }
            if (rowMin > cap) return cap + 1;
        }
        return d[a.Length, b.Length];
    }

    private static readonly HashSet<string> StatementStarters = new(StringComparer.OrdinalIgnoreCase)
    {
        "Возврат", "Если", "Для", "Пока", "Попытка", "ВызватьИсключение", "Прервать", "Продолжить", "Перем",
        "Return", "If", "For", "While", "Try", "Raise", "Break", "Continue", "Var",
    };
    private static readonly HashSet<string> ValueWords = new(StringComparer.OrdinalIgnoreCase)
        { "Истина", "Ложь", "Неопределено", "NULL", "True", "False", "Undefined" };
    private static readonly HashSet<string> HeaderWords = new(StringComparer.OrdinalIgnoreCase)
        { "Процедура", "Функция", "Асинх", "Procedure", "Function", "Async", "Если", "ИначеЕсли", "Пока", "Для", "If", "ElsIf", "While", "For" };
    private static readonly System.Text.RegularExpressions.Regex NextStatementRx = new(
        @"^(?<w>[\p{L}_][\p{L}\p{Nd}_]*)(?:\s*\.\s*[\p{L}_][\p{L}\p{Nd}_]*)*\s*(?:=(?!=)|\()", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// "А = 1" with no ';' and the next line clearly starts a new statement ("Б = 2;", "Ф();", "Возврат …").
    /// A finished expression followed by an assignment or a call cannot be one statement, so this is certain.
    /// </summary>
    private static void MissingSemicolon(ModuleModel m, int li, string code, List<Problem> res)
    {
        string t = code.Trim(' ', '\t');
        if (t.Length == 0 || t[0] is '#' or '&' or '~' || t.EndsWith(';') || IsMethodHeader(t)) return;
        char last = t[^1];
        if (!(CodeContext.IsIdentChar(last) || last is '"' or '\'' or ')' or ']')) return;
        if (CodeContext.IsIdentChar(last))
        {
            int ws = t.Length;
            while (ws > 0 && CodeContext.IsIdentChar(t[ws - 1])) ws--;
            string lw = t[ws..];
            if (!char.IsDigit(lw[0]) && ModuleModel.ReservedWords.Contains(lw) && !ValueWords.Contains(lw)) return;
        }
        // a lone word is an unfinished statement: ';' would only hide it
        string lone = t[(t.LastIndexOf(';') + 1)..].Trim(' ', '\t');
        bool alone = lone.Length > 0 && !char.IsDigit(lone[0]) && lone.All(CodeContext.IsIdentChar) && !ModuleModel.ReservedWords.Contains(lone);
        // the statement this line ends: its first line and bracket balance
        int start = li, depth = 0;
        for (int k = li - 1; k >= 0 && k >= li - 30; k--)
        {
            string p = m.CodeLine(k).Trim(' ', '\t');
            if (p.Length == 0) continue;
            if (p[0] is '#' or '&' || p.EndsWith(';') || EndsWithBlockWord(p) || IsMethodHeader(p) || BlockContinuers.Contains(FirstWord(p))) break;
            start = k;
        }
        for (int k = start; k <= li; k++)
            foreach (char c in m.CodeLine(k))
                depth += c is '(' or '[' ? 1 : c is ')' or ']' ? -1 : 0;
        if (depth != 0 || HeaderWords.Contains(FirstWord(m.CodeLine(start)))) return;

        for (int n = li + 1; n < m.LineCount; n++)
        {
            string next = m.CodeLine(n).Trim(' ', '\t');
            if (next.Length == 0) continue;
            if (next[0] is '#' or '&') return;
            string fw = FirstWord(next);
            bool starts = StatementStarters.Contains(fw)
                || NextStatementRx.Match(next) is { Success: true } mm && !ModuleModel.ReservedWords.Contains(mm.Groups["w"].Value);
            int end = code.TrimEnd(' ', '\t').Length;
            if (alone && (start == li || lone.Length < t.Length) && (starts || BlockContinuers.Contains(fw)))
                res.Add(new Problem(li, end - lone.Length, Severity.Error, $"Незаконченный оператор «{lone}»"));
            else if (starts) res.Add(new Problem(li, end, Severity.Error, "Пропущена «;» в конце строки", new QuickFix("Поставить «;»", li, end, end, ";")));
            else if (BlockContinuers.Contains(fw) && m.MethodAt(li) != null)
                // last statement of a block: 1C accepts it without ';', the standard asks for one
                res.Add(new Problem(li, end, Severity.Hint, "Нет «;» в конце оператора (допустимо перед концом блока, но принято ставить)",
                    new QuickFix("Поставить «;»", li, end, end, ";")));
            return;
        }
    }

    private static bool IsMethodHeader(string code) =>
        FirstWord(code) is var w && (w.Equals("Процедура", StringComparison.OrdinalIgnoreCase) || w.Equals("Функция", StringComparison.OrdinalIgnoreCase)
            || w.Equals("Асинх", StringComparison.OrdinalIgnoreCase) || w.Equals("Procedure", StringComparison.OrdinalIgnoreCase)
            || w.Equals("Function", StringComparison.OrdinalIgnoreCase) || w.Equals("Async", StringComparison.OrdinalIgnoreCase));

    private static bool EndsWithBlockWord(string code)
    {
        int ws = code.Length;
        while (ws > 0 && CodeContext.IsIdentChar(code[ws - 1])) ws--;
        string w = code[ws..];
        return EmptyAfter.Contains(w) || CloserOf.ContainsKey(w) || w.Equals("Экспорт", StringComparison.OrdinalIgnoreCase)
               || w.Equals("Export", StringComparison.OrdinalIgnoreCase);
    }

    private static void Semicolons(ModuleModel m, List<Problem> res)
    {
        for (int li = 0; li < m.LineCount; li++)
        {
            string code = m.CodeLine(li);
            if (code.TrimStart(' ', '\t').StartsWith('#')) continue; // #КонецЕсли, #Область: preprocessor, not statements
            // ;; and "Тогда;"
            for (int i = 0; i < code.Length; i++)
            {
                if (code[i] is '&' or '|' && i + 1 < code.Length && code[i + 1] == code[i])
                {
                    string op = code[i] == '&' ? "И" : "ИЛИ";
                    string replacement = (i > 0 && !char.IsWhiteSpace(code[i - 1]) ? " " : "") + op +
                        (i + 2 < code.Length && !char.IsWhiteSpace(code[i + 2]) ? " " : "");
                    res.Add(new(li, i, Severity.Error, $"В BSL используйте «{op}» вместо «{code.Substring(i, 2)}»",
                        new QuickFix($"Заменить на «{op}»", li, i, i + 2, replacement)));
                    i++;
                    continue;
                }
                if (code[i] != ';') continue;
                int p = i - 1;
                while (p >= 0 && code[p] is ' ' or '\t') p--;
                if (p >= 0 && code[p] == ';') { res.Add(new Problem(li, i, Severity.Warning, "Лишняя «;»", new QuickFix("Убрать «;»", li, i, i + 1, ""))); continue; }
                int e = p + 1, s = e;
                while (s > 0 && CodeContext.IsIdentChar(code[s - 1])) s--;
                if (e > s && EmptyAfter.Contains(code[s..e]) && (s == 0 || code[s - 1] != '.'))
                    res.Add(new Problem(li, i, Severity.Warning, $"Лишняя «;» после {code[s..e]}: получается пустой оператор",
                        new QuickFix("Убрать «;»", li, i, i + 1, "")));
            }

            MissingSemicolon(m, li, code, res);

            // "КонецЕсли" without ';' followed by another statement
            string t = code.TrimEnd(' ', '\t');
            int ws = t.Length;
            while (ws > 0 && CodeContext.IsIdentChar(t[ws - 1])) ws--;
            string lastWord = t[ws..];
            if (!CloserOf.ContainsKey(lastWord) || ws > 0 && t[..ws].TrimEnd().EndsWith('.')) continue;
            for (int n = li + 1; n < m.LineCount; n++)
            {
                string next = m.CodeLine(n).Trim();
                if (next.Length == 0) continue;
                if (next[0] is '#' or '&') break;
                if (!BlockContinuers.Contains(FirstWord(next)))
                    res.Add(new Problem(li, t.Length, Severity.Error, $"Нет «;» после {lastWord}", new QuickFix("Поставить «;»", li, t.Length, t.Length, ";")));
                break;
            }
        }
    }
}
