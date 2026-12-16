namespace OneCAssist.Completion;

/// <summary>Where the caret is, judged from the (normalized) text just before it.</summary>
internal readonly record struct CodeContext(
    string Prefix,           // identifier part typed so far
    bool AfterDot,
    int DotIndex,            // index of '.' in the text, -1 if none
    char Sigil,              // '&' (annotation), '#' (preprocessor) or '\0'
    bool AfterNew,           // previous word is Новый / New
    bool InStringOrComment)
{
    public static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    public static CodeContext Simple(string prefix, bool afterDot = false) => new(prefix, afterDot, -1, '\0', false, false);

    public static CodeContext Parse(string before)
    {
        int end = before.Length;
        int start = end;
        while (start > 0 && IsIdentChar(before[start - 1])) start--;
        string prefix = before[start..end];
        if (prefix.Length > 0 && char.IsDigit(prefix[0])) prefix = "";

        int p = start - 1;
        while (p >= 0 && before[p] is ' ' or '\t') p--;
        bool afterDot = p >= 0 && before[p] == '.';
        char sigil = start > 0 && before[start - 1] is '&' or '#' ? before[start - 1] : '\0';

        bool afterNew = false;
        if (!afterDot && p >= 0 && IsIdentChar(before[p]))
        {
            int we = p + 1, ws = p;
            while (ws > 0 && IsIdentChar(before[ws - 1])) ws--;
            string w = before[ws..we];
            afterNew = w.Equals("Новый", System.StringComparison.OrdinalIgnoreCase) || w.Equals("New", System.StringComparison.OrdinalIgnoreCase);
        }

        int lineStart = 0;
        for (int i = end - 1; i >= 0; i--)
            if (before[i] is '\n' or '\r') { lineStart = i + 1; break; }
        string line = before[lineStart..end];
        return new CodeContext(prefix, afterDot, afterDot ? p : -1, sigil, afterNew, LineIsStringOrComment(line));
    }

    /// <summary>
    /// Heuristic on the current line only: a line starting with '|' is a multi-line string
    /// continuation (query text); otherwise count quotes outside a // comment.
    /// </summary>
    private static bool LineIsStringOrComment(string line)
    {
        string t = line.TrimStart(' ', '\t');
        bool inStr = false;
        int start = 0;
        if (t.StartsWith('|')) { inStr = true; start = line.Length - t.Length + 1; } // continuation of a multi-line string
        for (int i = start; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') inStr = !inStr; // "" inside a string toggles twice
            else if (!inStr && c == '/' && i + 1 < line.Length && line[i + 1] == '/') return true;
        }
        return inStr;
    }
}
