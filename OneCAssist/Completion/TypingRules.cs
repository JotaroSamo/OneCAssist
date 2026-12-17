using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

internal static class TypingRules
{
    internal sealed record Edit(int Line, int Col, string Text, int TargetCol);
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Header = new(@"^(?:(?<if>Если\s+.+\s+Тогда)|(?<loop>(?:Пока|Для)\s+.+\s+Цикл)|(?<proc>Процедура\s+\w+\s*\(.*\)(?:\s+Экспорт)?)|(?<func>Функция\s+\w+\s*\(.*\)(?:\s+Экспорт)?)|(?<try>Попытка))$", RO);
    private static readonly Regex Assignment = new(@"^[\p{L}_]\w*(?:\.[\p{L}_]\w*)*\s*=\s*(?<rhs>.+)$", RO);
    private static readonly Regex Literal = new(@"^(?:[+-]?\d+(?:\.\d+)?|""(?:[^""]|"""")*""|'\d{8,14}')$", RO);
    private static readonly Regex Boundary = new(@"^Конец(?:Процедуры|Функции)\b", RO);

    // Compare both sides of the physical key. Coalesced changes are never guessed.
    internal static bool ChangedByKey(string before, string after, string current, string next, char key)
    {
        if (after != next || before.Length == 0 && current.Length == 0) return false;
        int originalLength = current.Length;
        if (key == '\n') current = current.TrimEnd(' ', '\t');
        if (!current.EndsWith(key)) return false;
        var prefix = current[..^1];
        return before == prefix || before.Length >= EditorReader.TailLength / 2 &&
            prefix.Length >= EditorReader.TailLength / 2 && before.Length >= prefix.Length &&
            before.Length - prefix.Length <= originalLength - prefix.Length + 1 &&
            before.EndsWith(prefix, StringComparison.Ordinal);
    }

    private static bool Balanced(string text)
    {
        var stack = new System.Collections.Generic.Stack<char>();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"') quoted = !quoted;
            if (quoted) continue;
            if (c == ';') return false;
            if (c is '(' or '[') stack.Push(c == '(' ? ')' : ']');
            if (c is ')' or ']' && (!stack.TryPop(out char expected) || expected != c)) return false;
        }
        return !quoted && stack.Count == 0;
    }

    internal static Edit? Plan(ModuleModel model, int line, int col, char key, bool semicolon, bool blocks)
    {
        if (line < 0 || line >= model.LineCount || col < 0 || col > model.Lines[line].Length) return null;
        string text = model.Lines[line];
        if (key != '\n')
        {
            if (col < 1 || text[col - 1] != key || key is not ('(' or '[' or '"')) return null;
            string left = text[..(col - 1)];
            if (left.TrimStart().StartsWith('|') || CodeContext.Parse(left).InStringOrComment ||
                left.Count(c => c == '\'') % 2 != 0 || key == '"' && left.EndsWith('"')) return null;
            if (text[col..].Trim() is not ("" or ";")) return null;
            return new(line, col, key switch { '(' => ")", '[' => "]", _ => "\"" }, col);
        }
        if (line == 0 || text.Length != col || text.Trim().Length != 0) return null;
        string previous = model.Lines[line - 1], statement = previous.Trim();
        if (statement.Length == 0 || statement.StartsWith('|') || statement.EndsWith(';') ||
            CodeContext.Parse(previous).InStringOrComment || !Balanced(statement)) return null;
        string indent = previous[..(previous.Length - previous.TrimStart().Length)];
        string? following = model.Lines.Skip(line + 1).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
        if (blocks && Header.Match(statement) is { Success: true } match)
        {
            bool method = match.Groups["proc"].Success || match.Groups["func"].Success;
            if (following != null && (method || !Boundary.IsMatch(following))) return null;
            if (!text.StartsWith(indent, StringComparison.Ordinal)) return null;
            string extra = text == indent ? "\t" : "";
            string end = match.Groups["if"].Success ? "КонецЕсли;" :
                match.Groups["loop"].Success ? "КонецЦикла;" :
                match.Groups["proc"].Success ? "КонецПроцедуры" :
                match.Groups["func"].Success ? "КонецФункции" : "Исключение\n" + indent + "\t\n" + indent + "КонецПопытки;";
            return new(line, col, extra + "\n" + indent + end, col + extra.Length);
        }
        if (!semicolon || following != null && !Boundary.IsMatch(following) && !following.StartsWith("Конец", StringComparison.OrdinalIgnoreCase)) return null;
        var assignment = Assignment.Match(statement);
        string rhs = assignment.Success ? assignment.Groups["rhs"].Value : statement;
        if (rhs.StartsWith("Новый ", StringComparison.OrdinalIgnoreCase)) rhs = rhs[6..].TrimStart();
        var chain = Chain.Forward(rhs);
        if (assignment.Success ? chain == null && !Literal.IsMatch(rhs) :
            chain == null || !chain[^1].Call || ModuleModel.ReservedWords.Contains(chain[0].Name)) return null;
        if (chain is { Count: 1 } && ModuleModel.ReservedWords.Contains(rhs) &&
            rhs.ToUpperInvariant() is not ("ИСТИНА" or "ЛОЖЬ" or "НЕОПРЕДЕЛЕНО" or "NULL")) return null;
        return new(line - 1, previous.TrimEnd().Length, ";", col);
    }
}
