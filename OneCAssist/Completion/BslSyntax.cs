using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

// Source positions are UTF-16 columns, like the editor. A broken statement never consumes a new method.
internal sealed class BslSyntax
{
    internal enum Kind { Module, Method, Block, Branch, Condition, Assignment, Return, Expression, Binary, Unary,
                         Literal, Name, New, Call, Member, Index, Missing, Declaration, Parameter,
                         ForEach, Range, Jump, Raise, Handler, Await }
    internal sealed record Node(Kind Kind, string Text, int Line, int Col, params Node[] Children)
    {
        internal (int line, int col) End { get; init; } = (int.MaxValue, 0);
    }
    private readonly record struct Token(string Text, int Line, int Col)
    {
        public string Key => Text.ToUpperInvariant();
        public Node Make(Kind kind, params Node[] children) => new(kind, Text, Line, Col, children);
    }
    private static readonly Regex Lex = new(
        @""" *""?|'\d*'?|[\p{L}_][\p{L}\d_]*|\d+(?:\.\d+)?|<=|>=|<>|==|!=|\S",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    internal readonly Node Root;
    internal readonly List<Problem> Problems = new();
    internal readonly Dictionary<int, List<Node>> Returns = new();
    internal readonly Dictionary<int, List<Node>> Assignments = new();

    internal BslSyntax(ModuleModel model)
    {
        var roots = new List<Node>();
        var levels = new Stack<(Token start, List<Node> parent, List<Node> branches, Token branch)>();
        var body = roots;
        var tokens = new List<Token>();
        var open = new Stack<Token>();
        int method = -1;
        bool condition = false;
        int directives = 0;
        int equals = -1;
        void Close(Token? end = null)
        {
            if (!levels.TryPop(out var level)) return;
            level.branches.Add(level.branch.Make(Kind.Branch, body.ToArray()));
            level.parent.Add(level.start.Make(Kind.Block, level.branches.ToArray()) with
                { End = end is Token t ? (t.Line, t.Col + t.Text.Length) : (int.MaxValue, 0) });
            body = level.parent;
        }
        void Flush()
        {
            if (tokens.Count == 0) return;
            var first = tokens[0];
            bool ret = first.Key is "ВОЗВРАТ" or "RETURN";
            bool assignment = !condition && !ret && equals > 0;
            Node Parse(int start) => new ExpressionParser(tokens, start).Parse();
            Node node;
            if (condition && levels.TryPeek(out var level) && level.start.Key is "ДЛЯ" or "FOR")
            {
                int bound = tokens.FindIndex(t => t.Key is "ПО" or "TO");
                if (tokens.Count >= 3 && first.Key is "КАЖДОГО" or "EACH" && tokens[2].Key is "ИЗ" or "IN")
                    node = first.Make(Kind.ForEach, tokens[1].Make(Kind.Name), Parse(3));
                else if (equals == 1 && bound > 1)
                    node = first.Make(Kind.Range, first.Make(Kind.Name), Parse(2), Parse(bound + 1));
                else node = first.Make(Kind.Condition, Parse(0));
            }
            else if (first.Key is "ПЕРЕМ" or "VAR")
            {
                var names = new List<Node>();
                for (int i = 1; i < tokens.Count; i++)
                    if (i == 1 || tokens[i-1].Text == ",") names.Add(tokens[i].Make(Kind.Name));
                node = first.Make(Kind.Declaration, names.ToArray());
            }
            else if (first.Key is "ПРЕРВАТЬ" or "BREAK" or "ПРОДОЛЖИТЬ" or "CONTINUE" or "ПЕРЕЙТИ" or "GOTO")
                node = first.Make(Kind.Jump, Parse(tokens.Count > 1 && tokens[1].Text == "~" ? 2 : 1));
            else if (first.Key is "ВЫЗВАТЬИСКЛЮЧЕНИЕ" or "RAISE")
                node = first.Make(Kind.Raise, Parse(1));
            else if (first.Key is "ДОБАВИТЬОБРАБОТЧИК" or "УДАЛИТЬОБРАБОТЧИК" or "ADDHANDLER" or "REMOVEHANDLER")
            {
                int comma = tokens.FindIndex(t => t.Text == ",");
                node = first.Make(Kind.Handler, Parse(1), Parse(comma < 0 ? tokens.Count : comma + 1));
            }
            else node = assignment
                ? first.Make(Kind.Assignment, new ExpressionParser(tokens.GetRange(0, equals), 0).Parse(), Parse(equals + 1))
                : first.Make(ret ? Kind.Return : condition ? Kind.Condition : Kind.Expression, Parse(ret ? 1 : 0));
            node = node with { End = (tokens[^1].Line, tokens[^1].Col + tokens[^1].Text.Length) };
            body.Add(node);
            if (ret || node.Kind == Kind.Assignment && equals == 1)
            {
                var map = ret ? Returns : Assignments;
                int key = ret ? method : first.Line;
                if (!map.TryGetValue(key, out var list)) map[key] = list = new();
                list.Add(node);
            }
            tokens.Clear();
            equals = -1;
        }
        void FinishMethod()
        {
            Flush();
            while (levels.Count > 0) Close();
            if (method >= 0)
                roots.Add(new Node(Kind.Method, model.LineText(method), method, 0, body.ToArray()));
            body = roots;
            method = -1;
            condition = false;
            open.Clear();
        }
        int next = 0;
        for (int line = 0; line < model.LineCount; line++)
        {
            string code = model.CodeLine(line);
            if (next < model.Methods.Count && model.Methods[next].StartLine == line)
            {
                FinishMethod();
                next++;
                method = line;
                body = new();
            }
            if (ModuleModel.IsEndLine(code)) { FinishMethod(); continue; }
            var trimmed = code.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                string directive = trimmed[1..].TrimStart().Split(' ', '\t')[0].ToUpperInvariant();
                if (directive is "ЕСЛИ" or "IF") directives++;
                if (directive is "КОНЕЦЕСЛИ" or "ENDIF") directives = Math.Max(0, directives - 1);
                open.Clear();
                Flush();
                continue;
            }
            if (trimmed.StartsWith('&')) continue;
            foreach (Match match in Lex.Matches(code))
            {
                var t = new Token(match.Value, line, match.Index);
                if (t.Text is "(" or "[") open.Push(t);
                if (t.Text is ")" or "]")
                {
                    if (open.TryPop(out var left))
                    {
                        string expected = left.Text == "(" ? ")" : "]";
                        if (directives == 0 && t.Text != expected)
                            Report(t, expected, $"После «{left.Text}» ожидается «{expected}»");
                    }
                    else if (directives == 0) Report(t, "", $"Лишняя скобка «{t.Text}»");
                }
                if (t.Text == ";")
                {
                    if (directives == 0 && open.Count == 1)
                    {
                        string end = open.Peek().Text == "(" ? ")" : "]";
                        Problems.Add(new(line, t.Col, Severity.Error, $"Ожидается «{end}» перед точкой с запятой",
                            new QuickFix($"Вставить «{end}»", line, t.Col, t.Col, end)));
                    }
                    open.Clear();
                    Flush();
                    continue;
                }
                if (t.Text is "==" or "!=")
                {
                    string correct = t.Text == "==" ? "=" : "<>";
                    Report(t, correct, $"В BSL используйте «{correct}» вместо «{t.Text}»");
                }
                if (open.Count == 0 && (tokens.Count == 0 || tokens[^1].Text != "."))
                {
                    if (t.Text == "=" && equals < 0) equals = tokens.Count;
                    switch (t.Key)
                    {
                        case "КОНЕЦЕСЛИ": case "ENDIF": case "КОНЕЦЦИКЛА": case "ENDDO":
                        case "КОНЕЦПОПЫТКИ": case "ENDTRY":
                            Flush(); condition = false; Close(t); continue;
                        case "ЕСЛИ": case "IF": case "ДЛЯ": case "FOR": case "ПОКА": case "WHILE":
                        case "ПОПЫТКА": case "TRY":
                            Flush(); condition = t.Key is not ("ПОПЫТКА" or "TRY");
                            levels.Push((t, body, new(), t)); body = new(); continue;
                        case "ТОГДА": case "THEN": case "ЦИКЛ": case "DO":
                            Flush(); condition = false; continue;
                        case "ИНАЧЕ": case "ELSE": case "ИНАЧЕЕСЛИ": case "ELSIF":
                        case "ИСКЛЮЧЕНИЕ": case "EXCEPT":
                            Flush(); condition = t.Key is "ИНАЧЕЕСЛИ" or "ELSIF";
                            if (levels.TryPop(out var level))
                            {
                                level.branches.Add(level.branch.Make(Kind.Branch, body.ToArray()));
                                levels.Push((level.start, level.parent, level.branches, t));
                                body = new();
                            }
                            continue;
                        case "ВОЗВРАТ": case "RETURN": Flush(); break;
                    }
                }
                tokens.Add(t);
            }
            if (method >= 0 && open.Count == 0 && tokens.Count > 0 &&
                tokens[0].Key is "ПРОЦЕДУРА" or "ФУНКЦИЯ" or "PROCEDURE" or "FUNCTION" or "АСИНХ" or "ASYNC")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    if (tokens[i - 1].Text is not ("(" or ",")) continue;
                    int name = tokens[i].Key is "ЗНАЧ" or "VAL" ? i + 1 : i;
                    if (name >= tokens.Count || tokens[name].Text is ")" or ",") continue;
                    var parameter = tokens[name];
                    var defaults = name + 1 < tokens.Count && tokens[name + 1].Text == "="
                        ? new[] { new ExpressionParser(tokens, name + 2).Parse() } : Array.Empty<Node>();
                    body.Add(parameter.Make(Kind.Parameter, defaults));
                }
                tokens.Clear();
                equals = -1;
            }
        }
        FinishMethod();
        Root = new(Kind.Module, "", 0, 0, roots.ToArray());
    }

    private void Report(Token t, string replacement, string message) =>
        Problems.Add(new(t.Line, t.Col, Severity.Error, message, new QuickFix(
            replacement == "" ? "Удалить лишнюю скобку" : $"Заменить на «{replacement}»",
            t.Line, t.Col, t.Col + t.Text.Length, replacement)));

    private sealed class ExpressionParser(List<Token> tokens, int start)
    {
        private int _pos = start;
        private Token Current => _pos < tokens.Count ? tokens[_pos] : new("", -1, 0);
        private Token Take() => tokens[_pos++];
        private static int Power(string op) => op switch
        {
            "ИЛИ" or "OR" => 1, "И" or "AND" => 2,
            "=" or "<>" or "<" or ">" or "<=" or ">=" => 3,
            "+" or "-" => 4, "*" or "/" or "%" => 5, _ => 0
        };

        public Node Parse(int min = 1, int depth = 0)
        {
            if (depth > 64 || Current.Text is "" or "," or ")" or "]") return Current.Make(Kind.Missing);
            var t = Take();
            Node node;
            if (t.Text == "(")
            {
                node = Parse(1, depth + 1);
                if (Current.Text == ")") Take();
            }
            else if (t.Key is "ЖДАТЬ" or "AWAIT") node = t.Make(Kind.Await, Parse(6, depth + 1));
            else if (t.Key is "НЕ" or "NOT" or "+" or "-") node = t.Make(Kind.Unary, Parse(t.Text is "+" or "-" ? 6 : 3, depth + 1));
            else if (t.Key is "НОВЫЙ" or "NEW" && Current.Text is not ("" or "(")) node = Take().Make(Kind.New);
            else node = t.Make(t.Text[0] is '"' or '\'' || char.IsDigit(t.Text[0]) ||
                t.Key is "ИСТИНА" or "ЛОЖЬ" or "TRUE" or "FALSE" ? Kind.Literal : Kind.Name);
            while (_pos < tokens.Count)
            {
                if (Current.Text == "." && _pos + 1 < tokens.Count)
                {
                    Take();
                    node = Take().Make(Kind.Member, node);
                }
                else if (Current.Text is "(" or "[")
                {
                    var op = Take();
                    var args = new List<Node> { node };
                    while (_pos < tokens.Count && Current.Text is not (")" or "]"))
                    {
                        args.Add(Parse(1, depth + 1));
                        if (Current.Text != ",") break;
                        Take();
                    }
                    if (Current.Text is ")" or "]") Take();
                    node = op.Make(op.Text == "(" ? Kind.Call : Kind.Index, args.ToArray());
                }
                else
                {
                    int power = Power(Current.Key);
                    if (power < min) break;
                    node = Take().Make(Kind.Binary, node, Parse(power + 1, depth + 1));
                }
            }
            return node;
        }
    }
}
