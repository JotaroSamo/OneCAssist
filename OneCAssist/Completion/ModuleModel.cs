using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

internal enum VarKind { Param, Local, Loop, Counter, Module }

internal sealed class VarInfo
{
    public string Name = "";
    public VarKind Kind;
    public int Line;                 // 0-based
    public MethodInfo? Method;
    public bool Export, ByVal;
    public bool Declared;            // declared with Перем (not just assigned)
    public string? Default;
    public string? Collection;       // loop: expression after Из
    public readonly List<string> Rhs = new();
    public readonly List<int> AssignLines = new();
    public readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase);       // Структура keys
    public readonly HashSet<string> RowMembers = new(StringComparer.OrdinalIgnoreCase); // ТаблицаЗначений columns
}

internal sealed class MethodInfo
{
    public string Name = "";
    public bool IsFunction, Export, Async;
    public string? Annotation;
    public int StartLine, EndLine;   // 0-based, inclusive
    public string ParamsText = "";
    public string DocComment = "";   // comment block above the header, without //
    public string? ReturnType;
    public readonly List<VarInfo> Params = new();
    public readonly Dictionary<string, VarInfo> Vars = new(StringComparer.OrdinalIgnoreCase);

    public string Signature =>
        $"{(Async ? "Асинх " : "")}{(IsFunction ? "Функция" : "Процедура")} {Name}({ParamsText}){(Export ? " Экспорт" : "")}";
}

internal sealed class MemberSeen
{
    public string Name = "";
    public bool Inferred;
    public int Count, Line;
}

/// <summary>An inferred type plus the dynamic members we learned from the code.</summary>
internal sealed class TypeRef
{
    public string? Name;
    public HashSet<string>? Extra;    // members of this value (structure keys, table row columns)
    public HashSet<string>? RowExtra; // members of rows of this table
    public TypeRef(string? name) { Name = name; }
    public TypeRef Clone() => new(Name) { Extra = Extra, RowExtra = RowExtra };
}

/// <summary>
/// Light-weight model of one BSL module: methods, parameters, variables (by scope), loop variables,
/// members seen after each access chain, query fields, and a small type inference on top of it.
/// Line-based and forgiving: it must survive half-typed code.
/// </summary>
internal sealed partial class ModuleModel
{
    private const string Id = @"[\p{L}_][\p{L}\p{Nd}_]*";
    private const RegexOptions RO = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex HeaderRx = new($@"^\s*(?<async>(?:Асинх|Async)\s+)?(?<kind>Процедура|Функция|Procedure|Function)\s+(?<name>{Id})\s*\(", RO);
    private static readonly Regex EndRx = new(@"^\s*(КонецПроцедуры|КонецФункции|EndProcedure|EndFunction)\b", RO);
    private static readonly Regex VarRx = new(@"^(?:Перем|Var)\s+(.+)$", RO);
    private static readonly Regex EachRx = new($@"\b(?:Для|For)\s+(?:Каждого|Each)\s+(?<v>{Id})\s+(?:Из|In)\s+(?<c>.+?)\s+(?:Цикл|Do)\b", RO);
    private static readonly Regex CounterRx = new($@"\b(?:Для|For)\s+(?<v>{Id})\s*=\s*.+?\s+(?:По|To)\b", RO);
    private static readonly Regex SplitRx = new(@"\b(?:Тогда|Иначе|Цикл|Попытка|Исключение|Then|Else|Do|Try|Except)\b", RO);
    private static readonly Regex AssignRx = new($@"^(?<v>{Id})\s*=\s*(?<rhs>.+)$", RO);
    private static readonly Regex InsertKeyRx = new($@"(?<v>{Id})\s*\.\s*Вставить\s*\(\s*""(?<k>[^""]*)""", RO);
    private static readonly Regex NewStructRx = new($@"(?<v>{Id})\s*=\s*Новый\s+(?:Фиксированная)?Структура\s*\(\s*""(?<k>[^""]*)""", RO);
    private static readonly Regex AddColumnRx = new($@"(?<v>{Id})\s*\.\s*Колонки\s*\.\s*Добавить\s*\(\s*""(?<k>[^""]*)""", RO);
    private static readonly Regex NewRx = new($@"^(?:Новый|New)\s+(?<t>{Id})", RO);
    private static readonly Regex AliasRx = new($@"\b(?:КАК|AS)\s+(?<a>{Id})", RO);
    private static readonly Regex SelectRx = new(@"\b(?:ВЫБРАТЬ|SELECT)\b", RO);
    private static readonly Regex SelectEndRx = new(@"\b(?:ИЗ|FROM|ПОМЕСТИТЬ|INTO)\b", RO);
    private static readonly Regex SelectPrefixRx = new(@"^\s*(?:(?:РАЗРЕШЕННЫЕ|РАЗЛИЧНЫЕ|ALLOWED|DISTINCT)\s+|(?:ПЕРВЫЕ|TOP)\s+\d+\s+)*", RO);

    public static readonly HashSet<string> ReservedWords = new(
        BslLibrary.Keywords.Keys.Concat(new[]
        {
            "If", "Then", "ElsIf", "Else", "EndIf", "For", "Each", "In", "To", "Do", "EndDo", "While", "Break", "Continue",
            "Procedure", "EndProcedure", "Function", "EndFunction", "Var", "Export", "Val", "Return", "Try", "Except",
            "EndTry", "Raise", "New", "True", "False", "Undefined", "And", "Or", "Not", "Async", "Await",
        }), StringComparer.OrdinalIgnoreCase);

    public readonly string Text;
    private BslSyntax? _syntax;
    internal BslSyntax Syntax => _syntax ??= new BslSyntax(this);
    public readonly string[] Lines;
    private readonly string[] _code;   // comments removed, string contents blanked (same length as Lines)
    private readonly string[] _codeS;  // comments removed, strings kept
    private readonly int[] _lineStart;

    public readonly List<MethodInfo> Methods = new();
    private readonly Dictionary<string, MethodInfo> _methodsByName = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, VarInfo> ModuleVars = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, int> Words = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, int> WordFirstLine = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, Dictionary<string, MemberSeen>> ChainMembers = new(StringComparer.Ordinal);
    public readonly Dictionary<string, MemberSeen> AllMembers = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, MemberSeen> QueryFields = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, Dictionary<string, MemberSeen>> RowsByCollection = new(StringComparer.OrdinalIgnoreCase);
    public readonly bool IsFormModule;
    public MetadataIndex? Md;          // configuration metadata, if loaded (set by the engine)
    public ModuleOwner? Owner;         // object/form this module belongs to, if recognized

    private int _lastCaret;
    private readonly Dictionary<VarInfo, TypeRef?> _typeCache = new();
    private readonly HashSet<MethodInfo> _resolvingReturns = new();
    private readonly Dictionary<MethodInfo, TypeRef> _returnTypes = new();
    private int _returnBudget;

    public static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    public ModuleModel(string raw, int lastCaret = 0)
    {
        Text = Normalize(raw);
        Lines = Text.Split('\n');
        _lineStart = new int[Lines.Length];
        for (int i = 1; i < Lines.Length; i++) _lineStart[i] = _lineStart[i - 1] + Lines[i - 1].Length + 1;
        _lastCaret = lastCaret;

        var literals = new List<(string text, int line)>();
        (_code, _codeS) = StripLines(Lines, literals);
        IsFormModule = _code.Any(l => l.TrimStart().StartsWith("&НаКлиенте", StringComparison.OrdinalIgnoreCase)
                                   || l.TrimStart().StartsWith("&НаСервере", StringComparison.OrdinalIgnoreCase));
        ParseMethods();
        ParseStatements();
        ScanIdentifiers();
        foreach (var (text, line) in literals) ParseQuery(text, line);
        BuildRowsByCollection();
    }

    public int LastCaret => _lastCaret;
    public int LineCount => Lines.Length;
    public string LineText(int line) => line >= 0 && line < Lines.Length ? Lines[line].Trim() : "";
    /// <summary>The line with comments removed and string contents blanked (columns match the original line).</summary>
    public string CodeLine(int line) => line >= 0 && line < _code.Length ? _code[line] : "";
    public static bool IsEndLine(string code) => EndRx.IsMatch(code);

    // ------------------------------------------------------------------ parsing

    private static (string[] code, string[] codeS) StripLines(string[] lines, List<(string, int)> literals)
    {
        var code = new string[lines.Length];
        var codeS = new string[lines.Length];
        bool inStr = false;
        var lit = new StringBuilder();
        int litLine = 0;
        for (int li = 0; li < lines.Length; li++)
        {
            string line = lines[li];
            if (inStr)
            {
                // A multi-line string continues only on lines starting with '|' (or '//' comment lines inside it).
                // Anything else means the quote was never closed (code being typed): end the literal here
                // so the rest of the module is not swallowed.
                string tr = line.TrimStart(' ', '\t');
                if (tr.StartsWith("//")) { code[li] = ""; codeS[li] = ""; continue; }
                if (tr.Length == 0 && StringGoesOn(lines, li)) { code[li] = codeS[li] = line; lit.Append('\n'); continue; }
                if (!tr.StartsWith('|')) { inStr = false; literals.Add((lit.ToString(), litLine)); }
            }
            var a = line.ToCharArray();
            var b = line.ToCharArray();
            int cut = line.Length;
            bool atStart = true;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inStr)
                {
                    if (atStart && c is ' ' or '\t') { continue; }
                    if (atStart && c == '|') { atStart = false; a[i] = ' '; continue; }
                    atStart = false;
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { a[i] = a[i + 1] = ' '; lit.Append('"'); i++; continue; }
                        inStr = false;
                        literals.Add((lit.ToString(), litLine));
                        continue;
                    }
                    a[i] = ' ';
                    lit.Append(c);
                    continue;
                }
                atStart = false;
                if (c == '"') { inStr = true; lit.Clear(); litLine = li; continue; }
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') { cut = i; break; }
            }
            if (inStr) lit.Append('\n');
            code[li] = new string(a, 0, cut);
            codeS[li] = new string(b, 0, cut);
        }
        return (code, codeS);
    }

    /// <summary>Inside a string 1C skips empty lines and comments: is the next real line a continuation ('|')?</summary>
    internal static bool StringGoesOn(IReadOnlyList<string> lines, int from)
    {
        for (int li = from; li < lines.Count && li < from + 20; li++)
        {
            string t = lines[li].TrimStart(' ', '\t');
            if (t.Length > 0 && !t.StartsWith("//", StringComparison.Ordinal)) return t[0] == '|';
        }
        return false;
    }

    private void ParseMethods()
    {
        for (int i = 0; i < _code.Length; i++)
        {
            var m = HeaderRx.Match(_code[i]);
            if (!m.Success) continue;

            var mi = new MethodInfo
            {
                Name = m.Groups["name"].Value,
                IsFunction = m.Groups["kind"].Value.ToLowerInvariant() is "функция" or "function",
                Async = m.Groups["async"].Success,
                StartLine = i,
            };

            // parameters may span several lines
            var ps = new StringBuilder();
            int depth = 1, line = i, pos = m.Index + m.Length, firstLineLen = -1;
            string rest = "";
            while (line < _code.Length && depth > 0)
            {
                if (line > i && (line - i > 30 || EndRx.IsMatch(_code[line]) || HeaderRx.IsMatch(_code[line])))
                {
                    // "(" never closed (header being typed): keep what was on the header line only
                    ps.Length = Math.Max(0, firstLineLen);
                    line = i;
                    break;
                }
                string c = _code[line], s = _codeS[line];
                for (; pos < c.Length; pos++)
                {
                    if (c[pos] == '(') depth++;
                    else if (c[pos] == ')' && --depth == 0) { rest = c[(pos + 1)..]; break; }
                    ps.Append(s[pos]);
                }
                if (depth > 0) { if (firstLineLen < 0) firstLineLen = ps.Length; ps.Append(' '); line++; pos = 0; }
            }
            mi.ParamsText = Regex.Replace(ps.ToString(), @"\s+", " ").Trim();
            mi.Export = Regex.IsMatch(rest, @"\b(Экспорт|Export)\b", RO);

            int end = line;
            while (end < _code.Length && !EndRx.IsMatch(_code[end]))
            {
                // method still being typed (no КонецПроцедуры yet): stop before the next header,
                // otherwise the next method and its variables would be swallowed
                if (end > line && HeaderRx.IsMatch(_code[end])) { end--; break; }
                end++;
            }
            mi.EndLine = Math.Min(end, _code.Length - 1);

            // annotation(s) and doc comment above
            int k = i - 1;
            var ann = new List<string>();
            while (k >= 0 && Lines[k].TrimStart().StartsWith('&')) { ann.Insert(0, Lines[k].Trim()); k--; }
            mi.Annotation = ann.Count > 0 ? string.Join(" ", ann) : null;
            var doc = new List<string>();
            while (k >= 0 && Lines[k].TrimStart().StartsWith("//")) { doc.Insert(0, Lines[k].TrimStart()[2..]); k--; }
            mi.DocComment = string.Join("\n", doc).Trim('\n');
            mi.ReturnType = DocReturnType(mi.DocComment);

            foreach (var p in SplitTopLevel(mi.ParamsText))
            {
                var t = p.Trim();
                if (t.Length == 0) continue;
                bool byVal = Regex.IsMatch(t, @"^(Знач|Val)\s+", RO);
                if (byVal) t = Regex.Replace(t, @"^(Знач|Val)\s+", "", RO);
                string? def = null;
                int eq = t.IndexOf('=');
                if (eq > 0) { def = t[(eq + 1)..].Trim(); t = t[..eq].Trim(); }
                if (!Regex.IsMatch(t, $"^{Id}$")) continue;
                var v = new VarInfo { Name = t, Kind = VarKind.Param, Line = i, Method = mi, ByVal = byVal, Default = def };
                mi.Params.Add(v);
                mi.Vars[t] = v;
            }
            Methods.Add(mi);
            _methodsByName.TryAdd(mi.Name, mi); // Keep the first declaration in incomplete or conditional code.
            i = mi.EndLine;
        }
    }

    internal static IEnumerable<string> SplitTopLevel(string s)
    {
        int depth = 0, start = 0; bool str = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') str = !str;
            else if (str) continue;
            else if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == ',' && depth == 0) { yield return s[start..i]; start = i + 1; }
        }
        yield return s[start..];
    }

    private void ParseStatements()
    {
        var pending = new List<(MethodInfo? m, string var, char kind, string value)>();
        int mi = 0;
        for (int li = 0; li < _code.Length; li++)
        {
            while (mi < Methods.Count && Methods[mi].EndLine < li) mi++;
            MethodInfo? method = mi < Methods.Count && li > Methods[mi].StartLine
                && (li < Methods[mi].EndLine || li == Methods[mi].EndLine && !EndRx.IsMatch(_code[li])) ? Methods[mi] : null;
            bool isHeader = mi < Methods.Count && li == Methods[mi].StartLine;
            if (isHeader) continue;

            string code = _code[li], codeS = _codeS[li];
            int start = 0;
            for (int i = 0; i <= code.Length; i++)
            {
                if (i < code.Length && code[i] != ';') continue;
                string st = code[start..i], stS = codeS[start..i];
                start = i + 1;
                if (st.Trim().Length == 0) continue;

                foreach (Match d in InsertKeyRx.Matches(stS)) pending.Add((method, d.Groups["v"].Value, 'k', d.Groups["k"].Value));
                foreach (Match d in NewStructRx.Matches(stS))
                    foreach (var key in d.Groups["k"].Value.Split(','))
                        pending.Add((method, d.Groups["v"].Value, 'k', key.Trim()));
                foreach (Match d in AddColumnRx.Matches(stS)) pending.Add((method, d.Groups["v"].Value, 'r', d.Groups["k"].Value));

                if (method == null)
                {
                    var vm = VarRx.Match(st.Trim());
                    if (vm.Success) DeclareVars(vm.Groups[1].Value, null, li);
                    continue;
                }

                var each = EachRx.Match(st);
                if (each.Success)
                {
                    var v = GetOrAddVar(method, each.Groups["v"].Value, li, VarKind.Loop);
                    if (v.Kind == VarKind.Loop && v.Collection == null)
                        v.Collection = stS.Substring(each.Groups["c"].Index, each.Groups["c"].Length).Trim();
                }
                else
                {
                    var cnt = CounterRx.Match(st);
                    if (cnt.Success) GetOrAddVar(method, cnt.Groups["v"].Value, li, VarKind.Counter);
                }

                // split "Если … Тогда А = 1" into parts; offsets map 1:1 between st and stS
                int ps = 0;
                var parts = new List<(int s, int e)>();
                foreach (Match sm in SplitRx.Matches(st)) { parts.Add((ps, sm.Index)); ps = sm.Index + sm.Length; }
                parts.Add((ps, st.Length));
                foreach (var (s, e) in parts)
                {
                    string part = st[s..e].Trim();
                    if (part.Length == 0) continue;
                    var vm = VarRx.Match(part);
                    if (vm.Success) { DeclareVars(vm.Groups[1].Value, method, li); continue; }
                    var am = AssignRx.Match(part);
                    if (!am.Success || ReservedWords.Contains(am.Groups["v"].Value)) continue;
                    var v = GetOrAddVar(method, am.Groups["v"].Value, li, VarKind.Local);
                    string partS = stS[s..e].Trim();
                    int eq = partS.IndexOf('=');
                    if (eq > 0) v.Rhs.Add(partS[(eq + 1)..].Trim());
                    v.AssignLines.Add(li);
                }
            }
        }

        foreach (var (m, name, kind, value) in pending)
        {
            if (value.Length == 0) continue;
            var v = FindVar(name, m);
            if (v == null) continue;
            (kind == 'k' ? v.Keys : v.RowMembers).Add(value);
        }
    }

    private void DeclareVars(string list, MethodInfo? method, int line)
    {
        foreach (var raw in list.Split(','))
        {
            var t = raw.Trim();
            bool export = Regex.IsMatch(t, @"\b(Экспорт|Export)\s*$", RO);
            t = Regex.Replace(t, @"\s+(Экспорт|Export)\s*$", "", RO).Trim();
            if (!Regex.IsMatch(t, $"^{Id}$")) continue;
            if (method == null)
            {
                if (!ModuleVars.ContainsKey(t))
                    ModuleVars[t] = new VarInfo { Name = t, Kind = VarKind.Module, Line = line, Export = export };
            }
            else
            {
                if (!method.Vars.TryGetValue(t, out var local))
                    method.Vars[t] = local = new VarInfo { Name = t, Method = method, Line = line, Kind = VarKind.Local };
                local.Declared = true;
            }
        }
    }

    private VarInfo GetOrAddVar(MethodInfo m, string name, int line, VarKind kind)
    {
        if (m.Vars.TryGetValue(name, out var v)) return v;
        if (ModuleVars.TryGetValue(name, out v)) return v;
        v = new VarInfo { Name = name, Kind = kind, Line = line, Method = m };
        m.Vars[name] = v;
        return v;
    }

    private void ScanIdentifiers()
    {
        for (int li = 0; li < _code.Length; li++)
        {
            string c = _code[li];
            int i = 0;
            while (i < c.Length)
            {
                if (!(char.IsLetter(c[i]) || c[i] == '_') || (i > 0 && CodeContext.IsIdentChar(c[i - 1]))) { i++; continue; }
                int s = i;
                while (i < c.Length && CodeContext.IsIdentChar(c[i])) i++;
                string w = c[s..i];
                int p = s - 1;
                while (p >= 0 && c[p] is ' ' or '\t') p--;
                if (p >= 0 && c[p] == '.')
                {
                    var segs = Chain.Backward(c, p);
                    if (segs != null)
                    {
                        string key = Chain.Key(segs);
                        if (!ChainMembers.TryGetValue(key, out var dict)) ChainMembers[key] = dict = new(StringComparer.OrdinalIgnoreCase);
                        Bump(dict, w, li);
                    }
                    Bump(AllMembers, w, li);
                }
                else if (w.Length > 1 && !(p >= 0 && c[p] is '&' or '#'))
                {
                    Words[w] = Words.TryGetValue(w, out var n) ? n + 1 : 1;
                    WordFirstLine.TryAdd(w, li);
                }
            }
        }
    }

    private static void Bump(Dictionary<string, MemberSeen> d, string name, int line)
    {
        if (!d.TryGetValue(name, out var m)) d[name] = m = new MemberSeen { Name = name, Line = line };
        m.Count++;
    }

    private void ParseQuery(string text, int line)
    {
        if (!SelectRx.IsMatch(text)) return;
        foreach (Match sel in SelectRx.Matches(text))
        {
            int from = sel.Index + sel.Length;
            var end = SelectEndRx.Match(text, from);
            string list = text[from..(end.Success ? end.Index : text.Length)];
            list = SelectPrefixRx.Replace(list, "");
            foreach (var item in SplitTopLevel(list))
            {
                var t = item.Trim();
                if (t.Length == 0) continue;
                var alias = AliasRx.Match(t);
                if (alias.Success) { Bump(QueryFields, alias.Groups["a"].Value, line); continue; }
                var m = Regex.Match(t, $@"^(?:{Id}\.)*(?<f>{Id})$", RO);
                if (m.Success) Bump(QueryFields, m.Groups["f"].Value, line);
            }
        }
    }

    private void BuildRowsByCollection()
    {
        void Add(string collection, Dictionary<string, MemberSeen>? members)
        {
            if (members == null) return;
            if (!RowsByCollection.TryGetValue(collection, out var d)) RowsByCollection[collection] = d = new(StringComparer.OrdinalIgnoreCase);
            foreach (var m in members.Values)
            {
                if (!d.TryGetValue(m.Name, out var x)) d[m.Name] = x = new MemberSeen { Name = m.Name, Line = m.Line };
                x.Count += m.Count;
            }
        }
        foreach (var m in Methods)
            foreach (var v in m.Vars.Values)
                if (v.Kind == VarKind.Loop && v.Collection != null && Chain.Forward(v.Collection) is { Count: > 0 } segs)
                    Add(segs[^1].Name, ChainMembers.GetValueOrDefault(v.Name.ToLowerInvariant()));
        foreach (var (key, members) in ChainMembers)
        {
            var parts = key.Split('.');
            if (parts.Length >= 2 && parts[^1] == "текущиеданные") Add(parts[^2], members);
            else if (parts[^1].EndsWith("[]")) Add(parts[^1][..^2].TrimEnd(')', '('), members);
        }
    }

    // ------------------------------------------------------------------ doc comments (BSP style)

    private static string? DocReturnType(string doc)
    {
        var lines = doc.Split('\n');
        for (int i = 0; i < lines.Length - 1; i++)
            if (lines[i].Contains("Возвращаемое значение", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(lines[i + 1], $@"^\s*(?<t>{Id})");
                if (m.Success && TypeRegistry.Contains(m.Groups["t"].Value)) return m.Groups["t"].Value;
            }
        return null;
    }

    /// <summary>"Имя - Тип - описание" line(s) for a parameter, from the method's comment.</summary>
    public static string? ParamDoc(MethodInfo m, string name)
    {
        var lines = m.DocComment.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var mm = Regex.Match(lines[i], $@"^\s*{Regex.Escape(name)}\s+-\s+(?<rest>.+)$", RO);
            if (!mm.Success) continue;
            var sb = new StringBuilder(mm.Groups["rest"].Value.Trim());
            for (int j = i + 1; j < lines.Length && j < i + 4; j++)
            {
                if (lines[j].Trim().Length == 0 || Regex.IsMatch(lines[j], $@"^\s*{Id}\s+-\s+")) break;
                if (Regex.IsMatch(lines[j], @"^\s*(Возвращаемое значение|Пример)", RO)) break;
                sb.Append(' ').Append(lines[j].Trim());
            }
            return TidyDoc(sb.ToString());
        }
        return null;
    }

    /// <summary>"Строка      - имя": columns aligned with spaces in a comment look torn in a proportional font.</summary>
    internal static string TidyDoc(string s) => Regex.Replace(Regex.Replace(s, @"[ \t]{2,}", " "), @"^(?<t>[\p{L}_][\p{L}\p{Nd}_.,\s]{0,80}?) - ", "${t} — ");

    // ------------------------------------------------------------------ caret & scope

    public int LineOf(int offset)
    {
        int i = Array.BinarySearch(_lineStart, offset);
        return i >= 0 ? i : ~i - 1;
    }

    private bool[]? _conditional;

    /// <summary>Is the line inside #Если … #КонецЕсли? There the author has already chosen where the code runs.</summary>
    public bool InConditional(int line)
    {
        if (_conditional == null)
        {
            var flags = new bool[LineCount];
            for (int i = 0, depth = 0; i < flags.Length; i++)
            {
                string t = Lines[i].TrimStart(' ', '\t');
                if (t.StartsWith('#'))
                {
                    string key = t[1..].TrimStart().Split(' ', '\t')[0].ToUpperInvariant();
                    if (key is "ЕСЛИ" or "IF") depth++;
                    else if (key is "КОНЕЦЕСЛИ" or "ENDIF") depth = Math.Max(0, depth - 1);
                }
                flags[i] = depth > 0;
            }
            _conditional = flags;
        }
        return line >= 0 && line < _conditional.Length && _conditional[line];
    }

    /// <summary>
    /// Are the complete lines before the caret already in this model? LocateCaretLine cannot tell near the start of a
    /// module: it only counts lines there. A long module tolerates small differences, re-reading it is slow.
    /// </summary>
    public bool HasLinesBefore(string beforeNorm, bool atDocumentStart)
    {
        var lines = beforeNorm.AsSpan(0, beforeNorm.LastIndexOf('\n') + 1);
        if (atDocumentStart) return Text.AsSpan().StartsWith(lines, StringComparison.Ordinal);
        if (LineCount < 3000) return Text.AsSpan().IndexOf(lines, StringComparison.Ordinal) >= 0;
        return LocateCaretLine(beforeNorm, false) != null;
    }

    /// <summary>
    /// Finds the caret's line by locating the text before it (taken from UIA) in the indexed text.
    /// Cheap: no extra cross-process call. Returns null if the anchor is not found (heavy edits since indexing).
    /// </summary>
    public int? LocateCaretLine(string beforeNorm, bool atDocumentStart)
    {
        int nl = beforeNorm.LastIndexOf('\n');
        if (atDocumentStart) return LineOf(Math.Min(nl + 1, Text.Length));
        if (nl < 0) return null;
        string anchor = beforeNorm[..(nl + 1)];
        foreach (int len in new[] { 160, 60, 25 })
        {
            string key = anchor.Length > len ? anchor[^len..] : anchor;
            int best = -1, idx = Text.IndexOf(key, StringComparison.Ordinal), count = 0;
            while (idx >= 0 && count++ < 200)
            {
                if (best < 0 || Math.Abs(idx - _lastCaret) < Math.Abs(best - _lastCaret)) best = idx;
                idx = Text.IndexOf(key, idx + 1, StringComparison.Ordinal);
            }
            if (best >= 0) { _lastCaret = best + key.Length; return LineOf(_lastCaret); }
            if (anchor.Length <= len) break;
        }
        return null;
    }

    internal MethodInfo? FindMethod(string name) => _methodsByName.GetValueOrDefault(name);

    public MethodInfo? MethodAt(int? line)
    {
        if (line is not int target) return null;
        // ParseMethods advances past each body, so intervals are ordered and disjoint.
        int lo = 0, hi = Methods.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            var method = Methods[mid];
            if (target < method.StartLine) hi = mid - 1;
            else if (target > method.EndLine) lo = mid + 1;
            else return method;
        }
        return null;
    }

    public VarInfo? FindVar(string name, MethodInfo? m) =>
        m != null && m.Vars.TryGetValue(name, out var v) ? v : ModuleVars.GetValueOrDefault(name);

    // ------------------------------------------------------------------ type inference

    public TypeRef? ResolveChain(IReadOnlyList<Seg> segs, MethodInfo? m, int depth = 0, Flow? flow = null)
    {
        if (segs.Count == 0 || depth > 8) return null;
        var t = ResolveHead(segs[0], m, depth, flow);
        if (segs[0].Index) t = ElementOf(t);
        for (int k = 1; k < segs.Count; k++)
        {
            t = MemberOf(t, segs[k]);
            if (segs[k].Index) t = ElementOf(t);
        }
        return t;
    }

    private TypeRef? ResolveHead(Seg s, MethodInfo? m, int depth, Flow? flow = null)
    {
        if (!s.Call && FindVar(s.Name, m) is { } v)
            return flow != null ? flow.TypeOf(v) : TypeOfVar(v, depth + 1);
        if (!s.Call && Md?.ResolveHead(Owner, s.Name) is { } mt) return mt;
        if (IsFormModule && !s.Call)
        {
            switch (s.Name.ToLowerInvariant())
            {
                case "элементы": return new TypeRef("ВсеЭлементыФормы");
                case "этаформа":
                case "этотобъект": return new TypeRef("ФормаКлиентскогоПриложения");
            }
        }
        if (BslLibrary.Globals.TryGetValue(s.Name, out var g) && g.Returns.Length > 0) return new TypeRef(g.Returns);
        if (s.Call && Methods.FirstOrDefault(x => x.IsFunction && x.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase)) is { } method)
        {
            if (method.ReturnType != null) return new TypeRef(method.ReturnType);
            if (_returnTypes.TryGetValue(method, out var known)) return known;
            if (_resolvingReturns.Count == 0) _returnBudget = 32;
            if (depth > 8 || _resolvingReturns.Count >= 8 || !Syntax.Returns.TryGetValue(method.StartLine, out var returns) ||
                (_returnBudget -= returns.Count) < 0 ||
                !_resolvingReturns.Add(method)) return null;
            try
            {
                TypeRef? result = null;
                foreach (var ret in returns)
                {
                    var type = Infer(ret.Children[0], method, depth + 1, FlowAt(method, ret.Line, ret.Col));
                    if (type?.Name == null || result != null && !string.Equals(result.Name, type.Name, StringComparison.OrdinalIgnoreCase)) return null;
                    result = result == null ? type : SharedType(result, type);
                }
                if (result != null) _returnTypes[method] = result;
                return result;
            }
            finally { _resolvingReturns.Remove(method); }
        }
        return null;
    }

    public static TypeRef? MemberOf(TypeRef? t, Seg s)
    {
        if (t?.Name != null && TypeRegistry.TryGet(t.Name, out var def))
        {
            if (def.Members.TryGetValue(s.Name, out var mem))
            {
                if (mem.Returns.Length == 0) return null;
                var r = new TypeRef(mem.Returns);
                if (mem.Returns == "СтрокаТаблицыЗначений" || mem.Returns == def.ElementType) r.Extra = t.RowExtra;
                if (mem.Returns == "ТаблицаЗначений") r.RowExtra = t.RowExtra;
                return r;
            }
            if (def.UnknownMemberType != null) return new TypeRef(def.UnknownMemberType);
        }
        if (s.Call && BslLibrary.ReturnsByName.TryGetValue(s.Name, out var rn)) return new TypeRef(rn);
        return null;
    }

    public static TypeRef? ElementOf(TypeRef? t)
    {
        if (t?.Name == null || !TypeRegistry.TryGet(t.Name, out var def) || def.ElementType == null) return null;
        var r = new TypeRef(def.ElementType);
        if (t.RowExtra != null) r.Extra = t.RowExtra;
        return r;
    }

    public TypeRef? TypeOfVar(VarInfo v, int depth = 0)
    {
        if (depth > 8) return null;
        if (_typeCache.TryGetValue(v, out var cached)) return cached;
        _typeCache[v] = null; // recursion guard (А = А.Следующий())

        TypeRef? t = null;
        switch (v.Kind)
        {
            case VarKind.Counter: t = new TypeRef("Число"); break;
            case VarKind.Loop: t = ElementOf(ResolveExpr(v.Collection, v.Method, depth)); break;
            case VarKind.Param when v.Method != null:
                var pd = ParamDoc(v.Method, v.Name);
                var tm = pd != null ? Regex.Match(pd, $@"^(?<t>{Id})") : null;
                if (tm is { Success: true } && TypeRegistry.Contains(tm.Groups["t"].Value)) t = new TypeRef(tm.Groups["t"].Value);
                break;
        }
        if (t == null)
            foreach (var line in v.AssignLines)
                if (Syntax.Assignments.TryGetValue(line, out var statements) &&
                    statements.FirstOrDefault(n => n.Text.Equals(v.Name, StringComparison.OrdinalIgnoreCase)) is { } assignment &&
                    (t = Infer(assignment.Children[1], v.Method, depth)) != null) break;
        if (t == null)
            foreach (var rhs in v.Rhs)
                if ((t = ResolveExpr(rhs, v.Method, depth)) != null) break;

        if (v.Keys.Count > 0 || v.RowMembers.Count > 0)
        {
            t = t?.Clone() ?? new TypeRef(null);
            if (v.Keys.Count > 0 && t.Name is null or "Структура" or "ФиксированнаяСтруктура")
                t.Extra = t.Extra == null ? v.Keys : new HashSet<string>(t.Extra.Concat(v.Keys), StringComparer.OrdinalIgnoreCase);
            if (v.RowMembers.Count > 0) t.RowExtra = v.RowMembers;
        }
        _typeCache[v] = t;
        return t;
    }

    private static TypeRef SharedType(TypeRef a, TypeRef b) => new(a.Name)
    {
        Extra = Flow.Common(new[] { a.Extra, b.Extra }),
        RowExtra = Flow.Common(new[] { a.RowExtra, b.RowExtra })
    };

    // The parser masks literal contents but preserves UTF-16 offsets.
    private string? LiteralText(BslSyntax.Node arg) =>
        arg.Kind == BslSyntax.Kind.Literal && arg.Text.Length >= 2 && arg.Text[0] == '"' && arg.Text[^1] == '"'
            ? Lines[arg.Line].Substring(arg.Col + 1, arg.Text.Length - 2) : null;

    private TypeRef? Infer(BslSyntax.Node node, MethodInfo? method, int depth, Flow? flow = null)
    {
        // Bound both left-deep binary chains and recursive calls in incomplete modules.
        if (depth > 12) return null;
        var children = node.Children;
        TypeRef? Child(int i) => Infer(children[i], method, depth + 1, flow);
        switch (node.Kind)
        {
            case BslSyntax.Kind.New: return new(node.Text);
            case BslSyntax.Kind.Name: return ResolveHead(new(node.Text, false, false), method, depth, flow);
            case BslSyntax.Kind.Literal:
                return new(node.Text[0] switch { '"' => "Строка", '\'' => "Дата", _ when char.IsDigit(node.Text[0]) => "Число", _ => "Булево" });
            case BslSyntax.Kind.Await when children.Length > 0:
                if (children[0].Kind == BslSyntax.Kind.Call && children[0].Children[0] is { } awaited)
                {
                    string? owner = awaited.Kind == BslSyntax.Kind.Member ? Infer(awaited.Children[0], method, depth + 1, flow)?.Name ?? "?" : null;
                    if (BslLibrary.Awaited.TryGetValue(owner == null ? awaited.Text : owner + "." + awaited.Text, out var result)) return new(result);
                }
                return Child(0) is { } value && value.Name != "Обещание" ? value : null; // an async method of this module
            case BslSyntax.Kind.Unary: return new(node.Text is "+" or "-" ? "Число" : "Булево");
            case BslSyntax.Kind.Binary:
                if (node.Text is not ("+" or "-" or "*" or "/" or "%")) return new("Булево");
                var lhs = Child(0)?.Name;
                var rhs = Child(1)?.Name;
                if (lhs == "Дата" && rhs == "Число" && node.Text is "+" or "-") return new("Дата");
                if (lhs == "Дата" && rhs == "Дата" && node.Text == "-") return new("Число");
                return lhs == "Число" && rhs == "Число" || lhs == "Строка" && node.Text == "+" ? new(lhs) : null;
            case BslSyntax.Kind.Index: return ElementOf(Child(0));
            case BslSyntax.Kind.Member: return MemberOf(Child(0), new(node.Text, false, false));
            case BslSyntax.Kind.Call:
                var callee = children[0];
                if (callee.Kind == BslSyntax.Kind.New)
                {
                    var type = new TypeRef(callee.Text);
                    if (children.Length > 1 && callee.Text.ToUpperInvariant() is "СТРУКТУРА" or "ФИКСИРОВАННАЯСТРУКТУРА" &&
                        LiteralText(children[1]) is { } keys)
                        type.Extra = new(keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .Where(key => Regex.IsMatch(key, "^" + Id + "$", RO)), StringComparer.OrdinalIgnoreCase);
                    return type;
                }
                if (callee.Kind == BslSyntax.Kind.Member)
                    return MemberOf(Infer(callee.Children[0], method, depth + 1, flow), new(callee.Text, true, false));
                if (callee.Text == "?" && children.Length == 4)
                {
                    var left = Child(2);
                    var right = Child(3);
                    return left?.Name != null && right != null && string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase)
                        ? SharedType(left, right) : null;
                }
                return ResolveHead(new(callee.Text, true, false), method, depth);
            default: return null;
        }
    }

    public TypeRef? ResolveExpr(string? e, MethodInfo? m, int depth)
    {
        if (string.IsNullOrWhiteSpace(e)) return null;
        e = e.Trim();
        var nm = NewRx.Match(e);
        if (nm.Success) return new TypeRef(nm.Groups["t"].Value);
        if (e[0] == '"') return new TypeRef("Строка");
        if (char.IsDigit(e[0])) return new TypeRef("Число");
        if (e[0] == '\'') return new TypeRef("Дата");
        if (Regex.IsMatch(e, @"^(Истина|Ложь|True|False)\s*;?$", RO)) return new TypeRef("Булево");
        var segs = Chain.Forward(e);
        return segs != null ? ResolveChain(segs, m, depth + 1) : null;
    }
}
