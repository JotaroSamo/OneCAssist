using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

internal sealed class FormatOptions
{
    public bool AlignAssignments;     // pad "А = 1;" blocks so the '=' line up
    public bool KeywordCase = true;   // если -> Если, конецесли -> КонецЕсли
    public int TabSize = 4;           // only to measure existing alignment made of spaces
}

/// <summary>
/// Code formatter for BSL: block indentation with tabs, spaces around operators and after commas,
/// canonical keyword case, collapsed blank lines, trailing whitespace. String literals, query text and
/// comments are kept as they are; continuation lines keep their own extra alignment.
/// Works line by line and survives half-typed code (unbalanced blocks never make the indent negative,
/// a method header always resets it).
/// </summary>
internal static class Formatter
{
    private static readonly HashSet<string> Closers = new(StringComparer.OrdinalIgnoreCase)
        { "КонецЕсли", "КонецЦикла", "КонецПопытки", "КонецПроцедуры", "КонецФункции", "EndIf", "EndDo", "EndTry", "EndProcedure", "EndFunction" };
    private static readonly HashSet<string> Middles = new(StringComparer.OrdinalIgnoreCase)
        { "ИначеЕсли", "Иначе", "Исключение", "ElsIf", "Else", "Except" };
    private static readonly HashSet<string> Openers = new(StringComparer.OrdinalIgnoreCase)
        { "Если", "Для", "Пока", "Попытка", "Процедура", "Функция", "If", "For", "While", "Try", "Procedure", "Function" };
    private static readonly HashSet<string> Headers = new(StringComparer.OrdinalIgnoreCase)
        { "Процедура", "Функция", "Асинх", "Procedure", "Function", "Async" };
    /// <summary>A line ending with one of these words ends the statement (no continuation follows).</summary>
    private static readonly HashSet<string> StatementEnders = new(StringComparer.OrdinalIgnoreCase)
        { "Тогда", "Цикл", "Попытка", "Иначе", "Исключение", "Экспорт", "Then", "Do", "Try", "Else", "Except", "Export" };
    /// <summary>Words after which '(' keeps a space and '-' is unary.</summary>
    private static readonly HashSet<string> OperatorWords = new(StringComparer.OrdinalIgnoreCase)
        { "Если", "ИначеЕсли", "Пока", "И", "Или", "Не", "Возврат", "Тогда", "Иначе", "Из", "По", "Цикл", "Ждать", "ВызватьИсключение",
          "If", "ElsIf", "While", "And", "Or", "Not", "Return", "Then", "Else", "In", "To", "Do", "Await", "Raise" };

    private static readonly Dictionary<string, string> Canonical = BuildCanonical();

    private static Dictionary<string, string> BuildCanonical()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in BslLibrary.Globals.Keys) d[k] = k;   // сообщить -> Сообщить (BSL is case-insensitive)
        foreach (var k in BslLibrary.Keywords.Keys) d[k] = k;
        d["Или"] = "ИЛИ"; d["И"] = "И"; d["Не"] = "НЕ"; d["Каждого"] = "Каждого";
        foreach (var k in new[] { "If", "Then", "ElsIf", "Else", "EndIf", "For", "Each", "In", "To", "Do", "EndDo", "While", "Break",
                     "Continue", "Procedure", "EndProcedure", "Function", "EndFunction", "Var", "Export", "Val", "Return", "Try", "Except",
                     "EndTry", "Raise", "New", "True", "False", "Undefined", "Async", "Await" })
            d[k] = k;
        d["And"] = "AND"; d["Or"] = "OR"; d["Not"] = "NOT";
        return d;
    }

    private enum T { Word, Number, Op, Comma, Semi, LParen, RParen, LBr, RBr, Dot, Lit, Comment, Other }

    private readonly record struct Tok(T Kind, string Text, bool SpaceBefore);

    /// <summary>Formats the whole text.</summary>
    public static string Format(string text, FormatOptions? o = null)
    {
        var lines = ModuleModel.Normalize(text).Split('\n');
        return string.Join("\n", FormatLines(lines, o ?? new FormatOptions()).Where(l => l != null));
    }

    /// <summary>
    /// Formats every line; result[i] is the new text of input line i, or null when the line is dropped
    /// (a repeated blank line). Lines map 1:1 otherwise, so a range of lines can be cut out of the result.
    /// </summary>
    public static string?[] FormatLines(string[] lines, FormatOptions o)
    {
        var res = new string?[lines.Length];
        var isCode = new bool[lines.Length];   // the line is a plain code line (candidate for '=' alignment)
        bool inString = false;                 // inside a multi-line string literal
        int level = 0;                         // block depth
        int paren = 0;                         // open ( and [ across lines
        bool pending = false;                  // the statement started above is not finished
        int stmtLevel = 0;                     // indent level of the line that started the statement
        int stmtWidth = 0;                     // original indent width of that line
        bool stmtIsHeader = false;             // the statement is a method header (ends at its ')')
        bool prevBlank = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            string trimmed = raw.Trim(' ', '\t');
            int origWidth = Width(raw, o.TabSize);

            if (inString)
            {
                if (trimmed.Length == 0) { res[i] = raw; prevBlank = false; continue; } // may be inside the literal: keep as is
                if (trimmed.StartsWith("//")) { res[i] = LiteralIndent(stmtLevel, stmtWidth, origWidth, o) + trimmed; prevBlank = false; continue; }
                if (trimmed.StartsWith('|'))
                {
                    // the literal goes on: keep its content byte for byte, only re-indent the '|'
                    string body = raw.TrimStart(' ', '\t');
                    int close = ClosingQuote(body, 1);
                    string indent = LiteralIndent(stmtLevel, stmtWidth, origWidth, o);
                    if (close < 0) { res[i] = indent + body; prevBlank = false; continue; }
                    inString = false;
                    string head = body[..(close + 1)], rest = body[(close + 1)..];
                    var (code, endsInString) = FormatCode(rest, o, startAfterLiteral: true);
                    inString = endsInString;
                    res[i] = (indent + head + code).TrimEnd(endsInString ? Array.Empty<char>() : new[] { ' ', '\t' });
                    UpdateState(rest, ref level, ref paren, ref pending, ref stmtIsHeader, endsInString);
                    prevBlank = false;
                    continue;
                }
                inString = false; // never closed (being typed): treat as code, like ModuleModel does
                pending = false; paren = 0;
            }

            if (trimmed.Length == 0)
            {
                res[i] = prevBlank ? null : "";
                prevBlank = true;
                continue;
            }
            prevBlank = false;

            if (trimmed[0] == '#') { res[i] = trimmed; continue; }                 // preprocessor: column 0
            if (trimmed.StartsWith("//"))
            {
                int lv = pending ? -1 : level;
                res[i] = (lv < 0 ? ContIndent(stmtLevel, stmtWidth, origWidth, o) : Indent(lv)) + trimmed;
                continue;
            }
            if (trimmed[0] == '&') { res[i] = Indent(level) + trimmed; continue; } // compiler directive

            string first = FirstWord(trimmed);
            bool header = Headers.Contains(first);
            bool closerOrMiddle = Closers.Contains(first) || Middles.Contains(first);
            if (header) { level = 0; paren = 0; pending = false; }
            if (closerOrMiddle) { pending = false; paren = 0; }

            string ind;
            bool cont = pending;
            if (cont) ind = ContIndent(stmtLevel, stmtWidth, origWidth, o);
            else
            {
                int lineLevel = closerOrMiddle ? Math.Max(0, level - 1) : level;
                ind = Indent(lineLevel);
                stmtLevel = lineLevel;
                stmtWidth = origWidth;
                stmtIsHeader = header;
            }

            var (formatted, endsInStr) = FormatCode(raw.TrimStart(' ', '\t'), o, startAfterLiteral: false);
            inString = endsInStr;
            res[i] = ind + formatted;
            UpdateState(trimmed, ref level, ref paren, ref pending, ref stmtIsHeader, endsInStr);
            isCode[i] = !cont && !pending && !endsInStr;
        }

        if (o.AlignAssignments) AlignAssignments(res, isCode);
        return res;
    }

    /// <summary>Indent for a continuation line: one level deeper than the statement, or the original extra alignment.</summary>
    private static string ContIndent(int stmtLevel, int stmtWidth, int origWidth, FormatOptions o)
    {
        int delta = origWidth - stmtWidth;
        if (delta <= 0) return new string('\t', stmtLevel + 1);
        return new string('\t', stmtLevel + delta / o.TabSize) + new string(' ', delta % o.TabSize);
    }

    /// <summary>Indent for a '|' line of a multi-line string: the statement's level plus the original extra offset (often none).</summary>
    private static string LiteralIndent(int stmtLevel, int stmtWidth, int origWidth, FormatOptions o)
    {
        int delta = Math.Max(0, origWidth - stmtWidth);
        return new string('\t', stmtLevel + delta / o.TabSize) + new string(' ', delta % o.TabSize);
    }

    private static string Indent(int level) => new('\t', Math.Max(0, level));

    private static int Width(string raw, int tab)
    {
        int w = 0;
        foreach (char c in raw)
        {
            if (c == '\t') w += tab - w % tab;
            else if (c == ' ') w++;
            else break;
        }
        return w;
    }

    private static string FirstWord(string s)
    {
        int i = 0;
        while (i < s.Length && CodeContext.IsIdentChar(s[i])) i++;
        return s[..i];
    }

    /// <summary>Index of the quote that closes a string started before <paramref name="from"/>, or -1. "" is an escaped quote.</summary>
    private static int ClosingQuote(string s, int from)
    {
        for (int k = from; k < s.Length; k++)
            if (s[k] == '"')
            {
                if (k + 1 < s.Length && s[k + 1] == '"') { k++; continue; }
                return k;
            }
        return -1;
    }

    /// <summary>Block depth, open brackets and whether the statement continues on the next line.</summary>
    private static void UpdateState(string code, ref int level, ref int paren, ref bool pending, ref bool stmtIsHeader, bool endsInString)
    {
        var toks = Tokenize(code, out _);
        string? last = null; T lastKind = T.Other;
        bool afterDot = false;
        foreach (var t in toks)
        {
            if (t.Kind == T.Comment) break;
            if (t.Kind == T.Word && !afterDot)
            {
                if (Openers.Contains(t.Text)) level++;
                else if (Closers.Contains(t.Text)) level = Math.Max(0, level - 1);
            }
            if (t.Kind is T.LParen or T.LBr) paren++;
            else if (t.Kind is T.RParen or T.RBr) paren = Math.Max(0, paren - 1);
            afterDot = t.Kind == T.Dot;
            last = t.Text; lastKind = t.Kind;
        }
        if (last == null) return;  // comment only: no change
        if (endsInString) { pending = true; return; }
        bool done = lastKind == T.Semi
            || lastKind == T.Word && (StatementEnders.Contains(last) || Closers.Contains(last))
            || lastKind == T.Other && last == ":"                       // ~Метка:
            || lastKind == T.RParen && paren == 0 && stmtIsHeader;       // Процедура Имя(...)
        pending = !done || paren > 0;
        if (!pending) stmtIsHeader = false;
    }

    // ------------------------------------------------------------------ tokens

    private static List<Tok> Tokenize(string s, out bool endsInString, bool startAfterLiteral = false)
    {
        var list = new List<Tok>();
        endsInString = false;
        int i = 0;
        bool space = startAfterLiteral && s.Length > 0 && s[0] is ' ' or '\t';
        while (i < s.Length)
        {
            char c = s[i];
            if (c is ' ' or '\t') { space = true; i++; continue; }
            int st = i;
            T kind;
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { list.Add(new Tok(T.Comment, s[i..], space)); return list; }
            if (c == '"')
            {
                int close = ClosingQuote(s, i + 1);
                if (close < 0) { list.Add(new Tok(T.Lit, s[i..], space)); endsInString = true; return list; }
                i = close + 1; kind = T.Lit;
            }
            else if (c == '\'')
            {
                int close = s.IndexOf('\'', i + 1);
                i = close < 0 ? s.Length : close + 1; kind = T.Lit;
            }
            else if (char.IsLetter(c) || c == '_') { while (i < s.Length && CodeContext.IsIdentChar(s[i])) i++; kind = T.Word; }
            else if (char.IsDigit(c))
            {
                while (i < s.Length && char.IsDigit(s[i])) i++;
                if (i + 1 < s.Length && s[i] == '.' && char.IsDigit(s[i + 1])) { i++; while (i < s.Length && char.IsDigit(s[i])) i++; }
                kind = T.Number;
            }
            else if (i + 1 < s.Length && (s.Substring(i, 2) is "<>" or "<=" or ">=")) { i += 2; kind = T.Op; }
            else
            {
                i++;
                kind = c switch
                {
                    '=' or '<' or '>' or '+' or '-' or '*' or '/' or '%' => T.Op,
                    ',' => T.Comma, ';' => T.Semi, '(' => T.LParen, ')' => T.RParen, '[' => T.LBr, ']' => T.RBr, '.' => T.Dot,
                    _ => T.Other,
                };
            }
            list.Add(new Tok(kind, s[st..i], space));
            space = false;
        }
        return list;
    }

    /// <summary>Re-spaces one line of code (without its indent). Returns the text and whether a string stays open at the end.</summary>
    private static (string text, bool endsInString) FormatCode(string s, FormatOptions o, bool startAfterLiteral)
    {
        var toks = Tokenize(s, out bool endsInString, startAfterLiteral);
        var sb = new StringBuilder();
        Tok? prev = startAfterLiteral ? new Tok(T.Lit, "\"", false) : null;
        for (int k = 0; k < toks.Count; k++)
        {
            var t = toks[k];
            string text = t.Text;
            if (t.Kind == T.Word && o.KeywordCase && !(prev is { Kind: T.Dot }) && Canonical.TryGetValue(text, out var canon)
                && !(k + 1 < toks.Count && toks[k + 1].Kind == T.Dot)) // Если.Х is not a keyword
                text = canon;

            bool sp;
            var pk = prev?.Kind;
            if (prev == null) sp = false;
            else if (t.Kind == T.Comment) sp = true;
            else if (t.Kind is T.Comma or T.Semi or T.RParen or T.RBr or T.Dot) sp = false;
            else if (pk is T.Dot or T.LParen or T.LBr) sp = false;
            else if (t.Kind == T.Op) sp = true;
            else if (pk == T.Op) sp = !IsUnaryOp(toks, k - 1, startAfterLiteral);
            else if (t.Kind == T.LParen)
                sp = pk switch
                {
                    T.Word => OperatorWords.Contains(prev!.Value.Text) || Openers.Contains(prev.Value.Text),
                    T.Comma or T.Semi => true,
                    T.Other => prev!.Value.Text != "?" && t.SpaceBefore,
                    _ => t.SpaceBefore,
                };
            else if (t.Kind == T.LBr) sp = pk is T.Comma or T.Semi || pk == T.Word && OperatorWords.Contains(prev!.Value.Text);
            else if (pk is T.Comma or T.Semi) sp = true;
            else if (t.Kind == T.Other || pk == T.Other) sp = t.SpaceBefore;
            else sp = true; // words, numbers and literals next to each other

            if (sp) sb.Append(' ');
            sb.Append(text);
            prev = t with { Text = text };
        }
        return (sb.ToString(), endsInString);
    }

    /// <summary>'-' or '+' with no left operand: at the start, after an operator, '(', ',', '[', ';' or an operator word.</summary>
    private static bool IsUnaryOp(List<Tok> toks, int k, bool startAfterLiteral)
    {
        var t = toks[k];
        if (t.Text is not ("-" or "+")) return false;
        if (k == 0) return !startAfterLiteral;
        var p = toks[k - 1];
        return p.Kind is T.Op or T.LParen or T.LBr or T.Comma or T.Semi
            || p.Kind == T.Word && OperatorWords.Contains(p.Text);
    }

    // ------------------------------------------------------------------ alignment

    private static readonly Regex SimpleAssignRx = new(@"^(?<ind>\t*)(?<lhs>[\p{L}_][\p{L}\p{Nd}_]*(?:\.[\p{L}_][\p{L}\p{Nd}_]*)*) = (?<rhs>.+)$",
        RegexOptions.CultureInvariant);

    private static void AlignAssignments(string?[] res, bool[] isCode)
    {
        int i = 0;
        while (i < res.Length)
        {
            var group = new List<(int line, Match m)>();
            int j = i;
            while (j < res.Length && res[j] is { } l && isCode[j] && SimpleAssignRx.Match(l) is { Success: true } m
                   && (group.Count == 0 || m.Groups["ind"].Value == group[0].m.Groups["ind"].Value))
            {
                group.Add((j, m));
                j++;
            }
            if (group.Count >= 2)
            {
                int w = group.Max(g => g.m.Groups["lhs"].Length);
                if (w <= 40)
                    foreach (var (line, m) in group)
                        res[line] = m.Groups["ind"].Value + m.Groups["lhs"].Value.PadRight(w) + " = " + m.Groups["rhs"].Value;
            }
            i = Math.Max(j, i + 1);
        }
    }
}
