using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OneCAssist.Metadata;

namespace OneCAssist.Completion;

internal enum CandidateKind
{
    Keyword, Annotation, Preprocessor, GlobalFunction, GlobalProperty, Type,
    Method, ModuleVar, Param, Local, Loop, Word,
    TypeMethod, TypeProperty, Field, QueryField, Extra,
    Metadata, Snippet, QueryKeyword, QueryTable,
    Error, Warning, Hint,           // problems list (Ctrl+Alt+E)
}


internal sealed class Candidate
{
    public readonly string Text;
    public readonly CandidateKind Kind;
    public string Detail = "";        // right column: "→ Число", ": Структура", "цикл"...
    public string? IntentId;          // a guessed next statement: its id for learning
    public string? Insert;            // text to insert instead of Text (e.g. with "(")
    public int MatchFrom;             // > 0: the prefix was already matched at this index of Text (tail of a multi-word phrase)
    public int Bonus;
    public int Count;
    internal bool NativeOnly;
    public Func<DocInfo>? Doc;
    public Snippets.Snippet? Snippet;  // live template: expanded instead of inserting Text
    public int Index = -1;             // position in the source list (navigation items with equal texts)
    public readonly string Lower, LatA, LatB, Humps;
    public readonly int[] HumpPos;

    public Candidate(string text, CandidateKind kind)
    {
        Text = text;
        Kind = kind;
        Lower = text.ToLowerInvariant();
        LatA = Translit.ToLatin(Lower, false);
        LatB = Translit.ToLatin(Lower, true);
        var h = new StringBuilder();
        var pos = new List<int>();
        for (int i = 0; i < text.Length; i++)
            if (i == 0 || char.IsUpper(text[i]) && !char.IsUpper(text[i - 1]) || text[i - 1] == '_' && text[i] != '_')
            { h.Append(char.ToLowerInvariant(text[i])); pos.Add(i); }
        Humps = h.ToString();
        HumpPos = pos.ToArray();
    }
}

internal sealed class Suggestion
{
    public readonly Candidate Candidate;
    public readonly int Score;
    public readonly int[]? Highlight;   // indices of matched characters in Candidate.Text
    public DocInfo? Doc;
    public Suggestion(Candidate c, int score, int[]? hl) { Candidate = c; Score = score; Highlight = hl; }
}

/// <summary>
/// Builds the candidate pool for the caret context (scope-aware locals, members by inferred type,
/// keywords, globals...) and ranks it like Rider: prefix > CamelHumps > substring > fuzzy,
/// each also through layout swap (Cjj -> Соо) and transliteration (soob -> сооб).
/// Used from the worker thread only.
/// </summary>
internal sealed class CompletionEngine
{
    private readonly List<Candidate> _keywords = new(), _annotations = new(), _preproc = new(),
        _globals = new(), _types = new(), _extras = new();
    private ModuleModel? _model;
    private List<Candidate> _moduleCands = new();
    private List<Candidate> _wordCands = new();   // identifiers of the module, built once per model
    private List<Candidate> _mdCands = new();     // common modules, object/form attributes (metadata)
    private List<Candidate> _snippets = new();
    private MetadataIndex? _md;
    private readonly Dictionary<string, List<(MdObject Module, MdMethod Method)>> _exports = new(StringComparer.OrdinalIgnoreCase);


    public bool InsertParens = true;
    public volatile bool UseSnippets = true;
    public ModuleModel? Model => _model;
    public readonly UsageStats Usage;
    internal readonly IntentPredictor Intents;
    public volatile bool PredictNext = true;
    public MetadataIndex? Metadata => _md;
    internal LiveCatalog? Live { get; set; }

    /// <summary>Uses configuration metadata (or none). Worker thread.</summary>
    public void SetMetadata(MetadataIndex? md)
    {
        _md = md;
        _exports.Clear();
        if (md != null && md.Config.Objects.TryGetValue(MdKind.CommonModule, out var modules))
            foreach (var module in modules.Values)
                foreach (var method in module.ExportMethods)
                {
                    if (method.Name.Length < 3) continue;
                    string key = method.Name[..3];
                    if (!_exports.TryGetValue(key, out var bucket)) _exports[key] = bucket = new();
                    bucket.Add((module, method));
                }
        TypeRegistry.Dynamic = md == null ? null : md.Type;
        // a fresh model: types inferred with the previous metadata are cached inside the old one
        if (_model != null) SetModel(new ModuleModel(_model.Text, _model.LastCaret));
    }

    public CompletionEngine(string? extraWordsFile = null, string? usageFile = null)
    {
        Usage = new UsageStats(usageFile);
        Intents = new IntentPredictor(Usage);
        foreach (var d in BslLibrary.Keywords.Values) _keywords.Add(Builtin(d, CandidateKind.Keyword, "Ключевое слово"));
        foreach (var d in BslLibrary.Annotations.Values) _annotations.Add(Builtin(d, CandidateKind.Annotation, "Директива компиляции", "&"));
        foreach (var d in BslLibrary.Preprocessor.Values) _preproc.Add(Builtin(d, CandidateKind.Preprocessor, "Препроцессор", "#"));
        foreach (var d in BslLibrary.Globals.Values)
            _globals.Add(Builtin(d, d.IsMethod ? CandidateKind.GlobalFunction : CandidateKind.GlobalProperty,
                d.IsMethod ? "Глобальный контекст · функция" : "Глобальный контекст · свойство"));
        foreach (var t in BslLibrary.Types.Values.Where(t => t.Constructor != null))
        {
            var td = t;
            _types.Add(new Candidate(t.Name, CandidateKind.Type)
            {
                Detail = "тип",
                Doc = () => new DocInfo
                {
                    Sig = ConstructorSig(td), Subtitle = "Тип",
                    Body = td.Description + (td.Members.Count > 0 ? "\n\nЧлены: " + string.Join(", ", td.Members.Keys.Take(14)) + (td.Members.Count > 14 ? ", …" : "") : ""),
                },
            });
        }
        SetUserSnippets(Array.Empty<Snippets.Snippet>());
        if (extraWordsFile != null && File.Exists(extraWordsFile))
            foreach (var w in File.ReadAllLines(extraWordsFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).Distinct())
                _extras.Add(new Candidate(w, CandidateKind.Extra)
                {
                    Detail = "словарь", Bonus = 5,
                    Doc = () => new DocInfo { Title = w, Subtitle = "Слово из extra-words.txt" },
                });
    }

    /// <summary>Templates: the user's first (a user template replaces a built-in one of the same name). Worker thread.</summary>
    public void SetUserSnippets(IReadOnlyCollection<Snippets.Snippet> user)
    {
        var list = new List<Candidate>();
        var names = new HashSet<string>(user.Select(u => u.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var (sn, own) in user.Select(u => (u, true)).Concat(Snippets.All.Where(b => !names.Contains(b.Name)).Select(b => (b, false))))
        {
            var s = sn;
            list.Add(new Candidate(sn.Name, CandidateKind.Snippet)
            {
                Detail = own ? "свой шаблон" : "шаблон", Bonus = 30, Snippet = sn,
                Doc = () => new DocInfo { Title = s.Description, Subtitle = (own ? "Свой шаблон" : "Шаблон") + " · Tab разворачивает", Code = Snippets.Preview(s) },
            });
        }
        _snippets = list;
    }

    private Candidate Builtin(BuiltinDoc d, CandidateKind kind, string subtitle, string sigil = "")
    {
        var c = new Candidate(d.Name, kind)
        {
            Detail = kind == CandidateKind.GlobalProperty ? d.Returns : d.IsMethod && d.Returns.Length > 0 ? "→ " + d.Returns : "",
            Bonus = kind == CandidateKind.Keyword ? 25 : 0,
            Doc = () => new DocInfo
            {
                Sig = new SigParts { Prefix = sigil, Name = d.Name, Params = d.IsMethod ? SigParts.ParseParams(d.Params) : null, Returns = d.Returns },
                Subtitle = subtitle, Body = d.Description,
            },
        };
        if (d.IsMethod && InsertParens) c.Insert = d.Name + (d.Params!.Length == 0 ? "()" : "(");
        return c;
    }

    // ------------------------------------------------------------------ module

    public void SetModel(ModuleModel model)
    {
        _model = model;

        var list = new List<Candidate>();
        foreach (var m in model.Methods)
        {
            var mm = m;
            list.Add(new Candidate(m.Name, CandidateKind.Method)
            {
                Detail = m.IsFunction ? (m.ReturnType != null ? "→ " + m.ReturnType : "функция") : "процедура",
                Insert = InsertParens ? m.Name + (m.ParamsText.Length == 0 ? "()" : "(") : null,
                Bonus = 45,
                Doc = () => DescribeMethod(mm),
            });
        }
        foreach (var v in model.ModuleVars.Values) list.Add(VarCandidate(v, null));
        _moduleCands = list;

        var words = new List<Candidate>();
        foreach (var (w, n) in model.Words)
        {
            if (ModuleModel.ReservedWords.Contains(w)) continue;
            int line = model.WordFirstLine.GetValueOrDefault(w);
            var word = w; var count = n;
            words.Add(new Candidate(w, CandidateKind.Word)
            {
                Detail = "×" + n, Bonus = 10, Count = n,
                Doc = () => new DocInfo
                {
                    Title = word, Subtitle = $"Идентификатор из модуля · встречается {count} раз(а)",
                    Body = "Объявление не найдено: возможно, реквизит формы/объекта, общий модуль или глобальное значение.",
                    Code = $"{line + 1}: {model.LineText(line)}",
                },
            });
        }
        _wordCands = words;

        model.Md = _md;
        model.Owner = _md?.OwnerOf(model.Text);
        var md = new List<Candidate>();
        if (_md != null)
            foreach (var (name, detail, subtitle, body, kind) in _md.Globals(model.Owner))
            {
                string n = name, st = subtitle, b = body;
                md.Add(new Candidate(name, kind) { Detail = detail, Bonus = 40, Doc = () => new DocInfo { Title = n, Subtitle = st, Body = b } });
            }
        _mdCands = md;
    }

    private Candidate VarCandidate(VarInfo v, int? caretLine, ModuleModel.Flow? flow = null)
    {
        var model = _model!;
        var kind = v.Kind switch
        {
            VarKind.Param => CandidateKind.Param,
            VarKind.Loop or VarKind.Counter => CandidateKind.Loop,
            VarKind.Module => CandidateKind.ModuleVar,
            _ => CandidateKind.Local,
        };
        var inferred = flow == null ? model.TypeOfVar(v) : flow.TypeOf(v);
        string? type = inferred?.Name;
        string kindWord = v.Kind switch
        {
            VarKind.Param => "парам.", VarKind.Loop => "цикл", VarKind.Counter => "счётчик", VarKind.Module => "модуль", _ => "",
        };
        int bonus = v.Kind == VarKind.Module ? 45 : 60;
        if (caretLine is int cl && v.Line > cl && v.Kind != VarKind.Param) bonus -= 15; // declared below the caret
        return new Candidate(v.Name, kind)
        {
            Detail = type != null ? ": " + type : kindWord,
            Bonus = bonus,
            Count = model.Words.GetValueOrDefault(v.Name),
            Doc = () => DescribeVar(v, inferred),
        };
    }

    private static SigParts? ConstructorSig(TypeDef td)
    {
        int open = td.Constructor!.IndexOf('('), close = td.Constructor.LastIndexOf(')');
        return new SigParts
        {
            Prefix = "Новый ", Name = td.Name,
            Params = open > 0 && close > open ? SigParts.ParseParams(td.Constructor[(open + 1)..close]) : null,
        };
    }

    private static DocInfo DescribeMethod(MethodInfo m)
    {
        var d = new DocInfo
        {
            Sig = SignatureHelp.MethodSig(m),
            Code = ModuleDoc.Example(m.DocComment),
            Subtitle = string.Join(" · ", new[] { "Метод модуля", m.Annotation, m.Export ? "Экспорт" : null, $"строка {m.StartLine + 1}" }
                .Where(s => s != null)),
        };
        string desc = ModuleDoc.Description(m.DocComment);
        string? ret = ModuleDoc.Returns(m.DocComment);
        d.Body = (desc.Length > 0 ? desc : "Без комментария-описания.") + (ret != null ? "\n\nВозвращает: " + ret : "");
        foreach (var p in m.Params)
            d.Params.Add((p.Name, ModuleModel.ParamDoc(m, p.Name) ?? (p.Default != null ? "необязательный, по умолчанию " + p.Default : "")));
        return d;
    }

    private DocInfo DescribeVar(VarInfo v, TypeRef? t)
    {
        var model = _model!;
        var d = new DocInfo { Sig = new SigParts { Name = v.Name, Returns = t?.Name ?? "" } };
        string where = v.Method != null ? $"{(v.Method.IsFunction ? "функция" : "процедура")} {v.Method.Name}" : "";
        var body = new StringBuilder();
        switch (v.Kind)
        {
            case VarKind.Param:
                d.Subtitle = $"Параметр · {where}" + (v.ByVal ? " · Знач" : " · по ссылке") + (v.Default != null ? $" · по умолчанию {v.Default}" : "");
                if (v.Method != null && ModuleModel.ParamDoc(v.Method, v.Name) is { } pd) body.AppendLine(pd);
                d.Code = v.Method?.Signature;
                break;
            case VarKind.Loop:
                d.Subtitle = $"Переменная цикла · {where} · строка {v.Line + 1}";
                if (v.Collection != null) body.AppendLine($"Обходит: {v.Collection}");
                d.Code = model.LineText(v.Line);
                break;
            case VarKind.Counter:
                d.Subtitle = $"Счётчик цикла · {where} · строка {v.Line + 1}";
                d.Code = model.LineText(v.Line);
                break;
            case VarKind.Module:
                d.Subtitle = "Переменная модуля" + (v.Export ? " · Экспорт" : "") + $" · строка {v.Line + 1}";
                d.Code = model.LineText(v.Line);
                break;
            default:
                d.Subtitle = $"Локальная переменная · {where} · строка {v.Line + 1}";
                d.Code = model.LineText(v.Line);
                break;
        }
        if (v.AssignLines.Count > 1)
            body.AppendLine("Присваивается в строках: " + string.Join(", ", v.AssignLines.Distinct().Take(12).Select(l => l + 1)));
        if (t?.Extra is { Count: > 0 }) body.AppendLine("Ключи/поля: " + string.Join(", ", t.Extra.Take(15)));
        if (t?.RowExtra is { Count: > 0 }) body.AppendLine("Колонки: " + string.Join(", ", t.RowExtra.Take(15)));
        if (t?.Name != null && TypeRegistry.TryGet(t.Name, out var td)) body.AppendLine(td.Description);
        d.Body = body.ToString().TrimEnd();
        return d;
    }

    private List<Candidate> LocalsOf(MethodInfo m, int? caretLine, ModuleModel.Flow? flow)
    {
        return m.Vars.Values.Select(v => VarCandidate(v, caretLine, flow)).ToList();
    }

    // ------------------------------------------------------------------ query

    public List<Suggestion> Query(string before, CodeContext ctx, bool atDocumentStart, bool forced = false, int max = 40,
        string[]? nativeNames = null)
    {
        var result = new List<Suggestion>();
        string norm = ModuleModel.Normalize(before);
        if (norm.Length != before.Length) ctx = CodeContext.Parse(norm); // indices must refer to the normalized text
        IEnumerable<Candidate> pool;
        int? caretLine = null;
        MethodInfo? method = null;

        if (ctx.InStringOrComment)
        {
            // query text: its own language, tables and fields
            var q = QueryCompletion.Extract(norm, _model, atDocumentStart);
            if (q == null) return result;
            var qctx = CodeContext.Parse(q.Before);
            if (qctx.Prefix.Length == 0 && !forced && !qctx.AfterDot && qctx.Sigil != '&') return result;
            pool = QueryCompletion.Pool(q.Before, q.Full, _model, _md);
            ctx = qctx;
        }
        else if (ctx.Prefix.Length == 0 && !forced && !ctx.AfterDot) return result;
        else
        {
            caretLine = _model?.LocateCaretLine(norm, atDocumentStart);
            method = _model?.MethodAt(caretLine);
            pool = PoolFor(norm, ctx, method, caretLine, forced);
            if (ctx.AfterDot && nativeNames is { Length: > 0 })
                pool = pool.Concat(nativeNames.Select(name => new Candidate(name, CandidateKind.Field)
                {
                    Detail = "1С", Bonus = 45, NativeOnly = true,
                    Doc = () => new DocInfo { Title = name, Subtitle = "Подсказка Конфигуратора у каретки" },
                }));
        }
        return Rank(pool, ctx, max);
    }

    public List<Suggestion> QueryConsole(string full, int caret, bool forced = false, int max = 40, LiveCatalog? catalog = null)
    {
        if ((uint)caret > (uint)full.Length) return new();
        var ctx = CodeContext.Parse(full[..caret]);
        if (ctx.InStringOrComment) return new();
        string text = QueryChecks.Mask(full);
        string before = text[..caret];
        bool afterOn = QueryCompletion.AfterOn(before);
        if (!forced && ctx.Prefix.Length == 0 && !ctx.AfterDot && ctx.Sigil != '&' && !afterOn) return new();
        var pool = QueryCompletion.Pool(before, text, null, _md, console: true, catalog: catalog);
        if (UseSnippets && !ctx.AfterDot && ctx.Sigil == '\0' && ctx.Prefix.Length >= 2)
            pool.AddRange(QueryConsoleTemplates.Match(ctx.Prefix));
        return Rank(pool, ctx, max);
    }

    private IEnumerable<Candidate> PoolFor(string norm, CodeContext ctx, MethodInfo? method, int? caretLine, bool forced)
    {
        IEnumerable<Candidate> pool;
        if (ctx.Sigil == '&') pool = _annotations;
        else if (ctx.Sigil == '#') pool = _preproc;
        else if (ctx.AfterNew)
        {
            pool = _types.Concat(_extras);
            var side = Directives.SideOf(method, _model?.IsFormModule == true);
            if (side != ExecSide.Unknown && !(caretLine is int at && _model!.InConditional(at))) pool = pool.Where(c => !Directives.TypeMissing(c.Text, side));
        }
        else if (ctx.AfterDot)
        {
            pool = MemberPool(norm, ctx, method, forced || ctx.Prefix.Length > 0, Flow());
            if (UseSnippets && ctx.Prefix.Length >= 2) pool = pool.Concat(PostfixPool(norm, ctx));
        }
        else
        {
            pool = GeneralPool(method, caretLine, Flow(), ctx.Prefix);
            if (UseSnippets && AtStatementStart(norm, ctx.Prefix.Length)) pool = _snippets.Concat(pool);
            if (PredictNext && AtStatementStart(norm, ctx.Prefix.Length)) pool = IntentPool(norm, ctx.Prefix, method, caretLine).Concat(pool);
        }
        return pool;

        ModuleModel.Flow? Flow() => _model?.FlowAt(method, caretLine, norm.Length - norm.LastIndexOf('\n') - 1);
    }

    /// <summary>The next statement for an empty line: the most probable first. Empty when the caret is not at a statement start.</summary>
    public List<Suggestion> PredictStatement(string before, bool atDocumentStart)
    {
        string norm = ModuleModel.Normalize(before);
        if (_model == null || !PredictNext || CodeContext.Parse(norm).InStringOrComment || !AtStatementStart(norm, 0)) return new();
        int? line = _model.LocateCaretLine(norm, atDocumentStart);
        return IntentPool(norm, "", _model.MethodAt(line), line).Select(c => new Suggestion(c, c.Bonus, null) { Doc = c.Doc?.Invoke() }).ToList();
    }

    private List<Candidate> IntentPool(string norm, string prefix, MethodInfo? method, int? caretLine)
    {
        var res = new List<Candidate>();
        if (_model == null || caretLine is not int line || prefix.Length == 1) return res;
        // code after the caret on this line would be glued to the inserted statement
        string typed = norm[(norm.LastIndexOf('\n') + 1)..].Trim();
        if (!typed.StartsWith(_model.LineText(line), StringComparison.OrdinalIgnoreCase)) return res;
        List<Intent> intents;
        try { intents = Intents.Predict(_model, method, line); }
        catch (Exception ex) { Log.Debug("предсказание: " + ex.Message); return res; }
        foreach (var i in intents)
        {
            var sn = new Snippets.Snippet(i.FirstLine, i.Why, i.Body);
            res.Add(new Candidate(i.FirstLine + (i.Several ? " …" : ""), CandidateKind.Snippet)
            {
                Detail = $"{i.Probability * 100:0} %", Snippet = sn, IntentId = i.Id,
                Bonus = prefix.Length == 0 ? 200 + (int)(i.Probability * 100) : (int)(i.Probability * 60),
                Doc = () => new DocInfo { Title = "Вероятное продолжение", Subtitle = $"{i.Probability * 100:0} % · Tab вставляет", Body = i.Why, Code = Snippets.Preview(sn) },
            });
        }
        return res;
    }

    private static readonly System.Text.RegularExpressions.Regex PostfixExprRx = new(
        @"^[\p{L}_][\p{L}\p{Nd}_]*(?:\.[\p{L}_][\p{L}\p{Nd}_]*|\([^()]*\)|\[[^\[\]]*\])*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>"Выражение.дк": postfix templates when the expression starts the statement.</summary>
    internal static IEnumerable<Candidate> PostfixPool(string norm, CodeContext ctx)
    {
        if (ctx.DotIndex < 0 || norm.Length - ctx.Prefix.Length != ctx.DotIndex + 1) yield break;
        int lineStart = norm.LastIndexOf('\n', Math.Max(0, ctx.DotIndex - 1)) + 1;
        int exprStart = lineStart;
        while (exprStart < ctx.DotIndex && norm[exprStart] is ' ' or '\t') exprStart++;
        string expr = norm[exprStart..ctx.DotIndex];
        if (!PostfixExprRx.IsMatch(expr) || ModuleModel.ReservedWords.Contains(expr) || !AtStatementStart(norm, norm.Length - exprStart)) yield break;
        foreach (var (name, desc, body) in Snippets.PostfixAll)
        {
            var sn = new Snippets.Snippet(name, desc, body.Replace("{e}", expr), expr);
            yield return new Candidate(name, CandidateKind.Snippet)
            {
                Detail = "постфикс", Snippet = sn,
                Doc = () => new DocInfo { Title = desc, Subtitle = "Постфиксный шаблон · Tab разворачивает", Code = Snippets.Preview(sn) },
            };
        }
    }

    private static readonly System.Text.RegularExpressions.Regex StatementEndRx = new(
        @"(?:;|(?<![\p{L}\p{Nd}_])(?:Тогда|Цикл|Попытка|Исключение|Иначе|Экспорт|Then|Do|Try|Except|Else|Export))$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex StatementLineRx = new(
        @"^(?:[&#]|(?:КонецПроцедуры|КонецФункции|EndProcedure|EndFunction)(?![\p{L}\p{Nd}_])|(?:(?:Асинх|Async)\s+)?(?:Процедура|Функция|Procedure|Function)\s.*\)$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// A template may start here: only whitespace between the line start and the prefix, and the previous significant
    /// line ends a statement (;, Тогда, Цикл, ..., a method header, a directive) — not inside a continued expression.
    /// </summary>
    private static bool AtStatementStart(string norm, int prefixLen)
    {
        int end = norm.Length - prefixLen, i = end - 1;
        while (i >= 0 && norm[i] is ' ' or '\t') i--;
        if (i >= 0 && norm[i] != '\n') return false;
        // walk back over empty and comment-only lines; pos = the '\n' that ends the previous line
        for (int pos = i; pos > 0;)
        {
            int start = norm.LastIndexOf('\n', pos - 1);
            string line = StripLineComment(norm[(start + 1)..pos]).Trim();
            if (line.Length > 0) return StatementEndRx.IsMatch(line) || StatementLineRx.IsMatch(line);
            pos = start;
        }
        return true; // start of the text
    }

    private static string StripLineComment(string line)
    {
        bool inStr = false;
        for (int k = 0; k + 1 < line.Length; k++)
        {
            if (line[k] == '"') inStr = !inStr;
            else if (!inStr && line[k] == '/' && line[k + 1] == '/') return line[..k];
        }
        return line;
    }

    private List<Suggestion> Rank(IEnumerable<Candidate> pool, CodeContext ctx, int max)
    {
        var result = new List<Suggestion>();
        string q = ctx.Prefix, ql = q.ToLowerInvariant();
        bool latin = Translit.IsLatin(q);
        string? swapped = latin ? Translit.SwapLayout(ql) : null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in pool)
        {
            if (q.Length > 0 && c.Lower == ql && c.Count <= 1 && c.Kind is CandidateKind.Word or CandidateKind.Local) continue;
            if (q.Length > 0 && c.Text == q && c.Snippet?.Postfix == null) continue; // "Массив.дк" fully typed still expands
            int score; int[]? hl;
            if (q.Length == 0) { score = 1; hl = null; }
            else if (c.MatchFrom > 0 && c.MatchFrom + q.Length <= c.Text.Length) { score = 1000 - c.Text.Length; hl = Enumerable.Range(c.MatchFrom, q.Length).ToArray(); }
            else (score, hl) = Score(c, q, ql, latin, swapped);
            if (score <= 0) continue;
            if (!seen.Add(c.Text)) continue; // pools are ordered by priority: first one wins
            result.Add(new Suggestion(c, score + c.Bonus + Math.Min(c.Count, 10) + Usage.Boost(c.Text), hl));
        }

        result.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score)
            : a.Candidate.Text.Length != b.Candidate.Text.Length ? a.Candidate.Text.Length.CompareTo(b.Candidate.Text.Length)
            : string.Compare(a.Candidate.Text, b.Candidate.Text, StringComparison.OrdinalIgnoreCase));
        if (result.Count > max) result.RemoveRange(max, result.Count - max);
        foreach (var m in result)
        {
            try { m.Doc = m.Candidate.Doc?.Invoke(); }
            catch (Exception ex) { m.Doc = new DocInfo { Title = m.Candidate.Text, Body = "Ошибка описания: " + ex.Message }; }
        }
        return result;
    }

    /// <summary>Parameter info for the call the caret is inside of, or null.</summary>
    public SignatureInfo? Signature(string before, bool atDocumentStart)
    {
        string norm = ModuleModel.Normalize(before);
        var method = _model?.MethodAt(_model.LocateCaretLine(norm, atDocumentStart));
        try { return SignatureHelp.Find(norm, _model, method); }
        catch (Exception ex) { Log.Debug("signature: " + ex.Message); return null; }
    }

    private IEnumerable<Candidate> ExportPool(string prefix, MethodInfo? caller)
    {
        if (_md == null || prefix.Length < 3 || !_exports.TryGetValue(prefix[..3], out var bucket)) yield break;
        var side = Directives.SideOf(caller, _model?.IsFormModule == true);
        foreach (var (module, source) in bucket)
        {
            if (!source.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                module == _model?.Owner?.Object || _model?.FindVar(module.Name, caller) != null ||
                (Directives.IsClient(side) && !module.Client && !module.ServerCall) ||
                (Directives.IsServer(side) && !module.Server) ||
                (side is ExecSide.ClientServer or ExecSide.ClientServerNoContext && (!module.Server || !(module.Client || module.ServerCall)))) continue;
            string name = module.Global ? source.Name : module.Name + "." + source.Name;
            yield return new Candidate(name, CandidateKind.TypeMethod)
            {
                MatchFrom = name.Length - source.Name.Length,
                Detail = module.Global ? module.Name : "экспорт",
                Insert = InsertParens ? name + (source.ParamsText.Length == 0 ? "()" : "(") : null,
                Doc = () => ExportDoc(module, source.Name, name),
            };
        }
    }

    private DocInfo ExportDoc(MdObject module, string method, string name)
    {
        if (_md?.ExportSignature(module, method) is not { } signature)
            return new DocInfo { Title = name, Subtitle = "Общий модуль · " + module.Name };
        var doc = DescribeMethod(signature);
        doc.Sig!.Name = name;
        doc.Subtitle = $"Общий модуль · {module.Name} · Экспорт · строка {signature.StartLine + 1}";
        return doc;
    }

    private IEnumerable<Candidate> GeneralPool(MethodInfo? method, int? caretLine, ModuleModel.Flow? flow, string prefix)
    {
        var model = _model;
        var list = new List<Candidate>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddAll(IEnumerable<Candidate> cs) { foreach (var c in cs) { list.Add(c); known.Add(c.Text); } }

        if (method != null) AddAll(LocalsOf(method, caretLine, flow));
        AddAll(_moduleCands.Where(c => !known.Contains(c.Text)).Select(c =>
            flow != null && c.Kind == CandidateKind.ModuleVar && model!.ModuleVars.TryGetValue(c.Text, out var global)
                ? VarCandidate(global, caretLine, flow) : c));
        AddAll(_mdCands);
        AddAll(_keywords);
        AddAll(_globals);
        AddAll(ExportPool(prefix, method));
        AddAll(_extras);

        if (model != null)
        {
            // identifiers that are locals of *other* methods are noise here
            var foreign = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (method != null || caretLine != null)
                foreach (var m in model.Methods)
                    if (m != method) foreach (var n in m.Vars.Keys) foreign.Add(n);
            foreach (var c in _wordCands)
                if (!known.Contains(c.Text) && !foreign.Contains(c.Text)) list.Add(c);
        }
        var side = Directives.SideOf(method, model?.IsFormModule == true);
        return side == ExecSide.Unknown || caretLine is int at && model!.InConditional(at) ? list : list.Where(c => AvailableOn(c, side));
    }

    /// <summary>Client/server rules of form modules: what may be used in a method with this directive.</summary>
    private bool AvailableOn(Candidate c, ExecSide side)
    {
        var model = _model!;
        switch (c.Kind)
        {
            case CandidateKind.Method:
                var callee = model.FindMethod(c.Text);
                return callee == null || Directives.CanCall(side, Directives.SideOf(callee, true));
            case CandidateKind.GlobalFunction:
                return !Directives.FunctionMissing(c.Text, side);
            case CandidateKind.GlobalProperty:
                return !(Directives.IsClient(side) && Directives.ServerOnlyGlobals.Contains(c.Text) ||
                         Directives.IsServer(side) && Directives.ClientOnlyGlobals.Contains(c.Text));
            case CandidateKind.Field when model.Owner?.Form != null:
                return !Directives.NoContext(side); // form attributes
            case CandidateKind.Metadata when _md?.Config.Find(OneCAssist.Metadata.MdKind.CommonModule, c.Text) is { } cm:
                if (Directives.IsClient(side)) return cm.Client || cm.ServerCall;
                if (Directives.IsServer(side)) return cm.Server;
                return true;
        }
        return !(Directives.NoContext(side) && Directives.FormContext.Contains(c.Text));
    }

    private IEnumerable<Candidate> MemberPool(string norm, CodeContext ctx, MethodInfo? method, bool allowFallback, ModuleModel.Flow? flow)
    {
        var model = _model;
        var list = new List<Candidate>();
        if (model == null) return list;

        var segs = ctx.DotIndex >= 0 ? Chain.Backward(norm, ctx.DotIndex) : null;
        string chainText = segs == null ? "" : string.Join(".", segs.Select(s => s.Name + (s.Call ? "()" : "") + (s.Index ? "[]" : "")));
        var t = segs != null ? model.ResolveChain(segs, method, flow: flow) : null;

        Candidate Field(string name, string detail, int bonus, string subtitle, int line, int count) => new(name, CandidateKind.Field)
        {
            Detail = detail, Bonus = bonus, Count = count,
            Doc = () => new DocInfo
            {
                Title = $"{chainText}.{name}", Subtitle = subtitle,
                Code = line >= 0 ? $"{line + 1}: {model.LineText(line)}" : null,
            },
        };

        TypeRegistry.TryGet(t?.Name ?? "", out var typeDef);
        bool IsTypeMember(string n) => typeDef?.Members.ContainsKey(n) == true;

        // 1. members seen after exactly this chain in the module (built-in members are added in step 5 with their docs)
        Dictionary<string, MemberSeen>? seenHere = null;
        if (segs != null && (seenHere = model.SeenMembers(segs, method, flow)) != null)
            foreach (var m in seenHere.Values.Where(m => !IsTypeMember(m.Name)).OrderByDescending(m => m.Count))
                list.Add(m.Inferred
                    ? Field(m.Name, "возможно", 25, "Возможный реквизит по коду проведения", m.Line, m.Count)
                    : Field(m.Name, "×" + m.Count, 70, $"Используется после «{chainText}» · {m.Count} раз(а)", m.Line, m.Count));

        // 2. dynamic members of the inferred value: structure keys, table columns
        if (t?.Extra != null)
            foreach (var k in t.Extra)
                list.Add(Field(k, "поле", 65, t.Name == "СтрокаТаблицыЗначений" ? "Колонка таблицы значений" : "Ключ структуры", -1, 0));

        // 3. rows of the same collection seen elsewhere (Объект.Товары rows ~ Элементы.Товары.ТекущиеДанные)
        if (segs != null && RowCollectionName(segs, method) is { } coll && model.RowsByCollection.TryGetValue(coll, out var rows))
            foreach (var m in rows.Values.OrderByDescending(m => m.Count))
                list.Add(Field(m.Name, "колонка", 55, $"Колонка строки «{coll}» (встречается в модуле)", m.Line, m.Count));

        // 4. query fields for query selections / unloaded tables
        if (t?.Name is "ВыборкаИзРезультатаЗапроса" || t?.Name == "СтрокаТаблицыЗначений" && (t.Extra == null || t.Extra.Count == 0))
            foreach (var f in model.QueryFields.Values)
                list.Add(new Candidate(f.Name, CandidateKind.QueryField)
                {
                    Detail = "поле запроса", Bonus = 40,
                    Doc = () => new DocInfo { Title = f.Name, Subtitle = "Поле из текста запроса в этом модуле", Code = $"{f.Line + 1}: {model.LineText(f.Line)}" },
                });

        // 5. members of the inferred built-in type
        if (typeDef != null)
            foreach (var mem in typeDef.Members.Values)
            {
                var md = mem;
                var c = new Candidate(mem.Name, mem.IsMethod ? CandidateKind.TypeMethod : CandidateKind.TypeProperty)
                {
                    Detail = mem.Returns.Length > 0 ? (mem.IsMethod ? "→ " : ": ") + MetadataIndex.Short(mem.Returns) : "",
                    Bonus = seenHere?.ContainsKey(mem.Name) == true ? 72 : 30, // already used on this chain: rank first
                    Doc = () => new DocInfo
                    {
                        Sig = new SigParts { Prefix = md.Owner + ".", Name = md.Name, Params = md.IsMethod ? SigParts.ParseParams(md.Params) : null, Returns = md.Returns },
                        Subtitle = (md.IsMethod ? "Метод" : "Свойство") + $" · {md.Owner}", Body = md.Description,
                    },
                };
                if (mem.IsMethod && InsertParens) c.Insert = mem.Name + (mem.Params!.Length == 0 ? "()" : "(");
                if (mem.IsMethod && t?.Name?.StartsWith("ОбщийМодуль.", StringComparison.OrdinalIgnoreCase) == true &&
                    _md?.Config.Find(MdKind.CommonModule, t.Name[12..]) is { } module)
                    c.Doc = () => ExportDoc(module, md.Name, module.Name + "." + md.Name);
                list.Add(c);
            }

        // Existing candidates retain their type, parameter info and insertion behavior.
        if (segs is { Count: > 0 } && !segs[0].Call && !segs[0].Index && Live != null && _md == null &&
            !Directives.IsClient(Directives.SideOf(method, model.IsFormModule)))
        {
            string? path = model.FindVar(segs[0].Name, method) is { } symbol
                ? flow?.Aliases.GetValueOrDefault(symbol) : segs[0].Name;
            if (path != null)
            {
                if (segs.Count == 1) list.AddRange(Live.Members(path));
                if (segs.Count > 1) path += Chain.Key(segs)[segs[0].Name.Length..];
                foreach (string field in Live.Attributes(path))
                    list.Add(Field(field, "дерево 1С", 55, "Реквизит или табличная часть из дерева конфигурации", -1, 0));
            }
        }

        // 6. nothing known: every member name used in the module
        if (list.Count == 0 && allowFallback && seenHere == null)
            foreach (var m in model.AllMembers.Values)
                list.Add(Field(m.Name, "×" + m.Count, 0, $"Член, встречающийся в модуле {m.Count} раз(а) (тип «{chainText}» не определён)", m.Line, m.Count));
        return list;
    }

    private string? RowCollectionName(List<Seg> segs, MethodInfo? method)
    {
        var last = segs[^1];
        if (last.Index) return last.Name;
        if (segs.Count >= 2 && last.Name.Equals("ТекущиеДанные", StringComparison.OrdinalIgnoreCase)) return segs[^2].Name;
        if (segs.Count == 1 && _model!.FindVar(last.Name, method) is { Kind: VarKind.Loop, Collection: { } c }
            && Chain.Forward(c) is { Count: > 0 } cs) return cs[^1].Name;
        return null;
    }

    // ------------------------------------------------------------------ scoring

    /// <summary>Score of one candidate for a typed filter (navigation list). Pure: safe on any thread.</summary>
    public static (int score, int[]? highlight) Match(Candidate c, string q)
    {
        string ql = q.ToLowerInvariant();
        bool latin = Translit.IsLatin(q);
        return Score(c, q, ql, latin, latin ? Translit.SwapLayout(ql) : null);
    }

    private static (int, int[]?) Score(Candidate c, string q, string ql, bool latin, string? swapped)
    {
        int len = c.Text.Length;
        int best = 0; int[]? hl = null;
        void Take(int v, int[]? h) { if (v > best) { best = v; hl = h; } }
        int[] Range(int s, int n) => Enumerable.Range(s, Math.Min(n, len - s)).ToArray();

        if (c.Lower.StartsWith(ql, StringComparison.Ordinal))
            Take(1000 - len + (c.Text.StartsWith(q, StringComparison.Ordinal) ? 5 : 0), Range(0, ql.Length));
        if (swapped != null && c.Lower.StartsWith(swapped, StringComparison.Ordinal))
            Take(960 - len, Range(0, swapped.Length));
        if (ql.Length >= 2)
        {
            if (c.Humps.StartsWith(ql, StringComparison.Ordinal)) Take(900 - len, c.HumpPos[..ql.Length]);
            if (swapped != null && c.Humps.StartsWith(swapped, StringComparison.Ordinal)) Take(880 - len, c.HumpPos[..swapped.Length]);
        }
        if (latin && (c.LatA.StartsWith(ql, StringComparison.Ordinal) || c.LatB.StartsWith(ql, StringComparison.Ordinal)))
            Take(850 - len, null);
        if (ql.Length >= 2)
        {
            int idx = c.Lower.IndexOf(ql, StringComparison.Ordinal);
            if (idx > 0) Take(700 - idx * 5 - len / 2, Range(idx, ql.Length));
            if (swapped != null && (idx = c.Lower.IndexOf(swapped, StringComparison.Ordinal)) > 0)
                Take(680 - idx * 5 - len / 2, Range(idx, swapped.Length));
            if (latin)
            {
                idx = c.LatA.IndexOf(ql, StringComparison.Ordinal);
                if (idx < 0) idx = c.LatB.IndexOf(ql, StringComparison.Ordinal);
                if (idx > 0) Take(600 - idx * 5 - len / 2, null);
            }
        }
        if (ql.Length >= 3 && best == 0)
        {
            var (fs, fp) = Fuzzy(c.Lower, ql); Take(fs, fp);
            if (swapped != null) { (fs, fp) = Fuzzy(c.Lower, swapped); Take(fs - 10, fp); }
            if (latin) { Take(Fuzzy(c.LatA, ql).Item1 - 20, null); Take(Fuzzy(c.LatB, ql).Item1 - 20, null); }
        }
        return (best, hl);
    }

    /// <summary>Subsequence match anchored at the first letter ("стрзам" ~ "стрзаменить").</summary>
    private static (int, int[]?) Fuzzy(string text, string q)
    {
        if (text.Length == 0 || text[0] != q[0]) return (0, null);
        var pos = new int[q.Length];
        int ti = 1, gaps = 0;
        for (int qi = 1; qi < q.Length; qi++)
        {
            int found = text.IndexOf(q[qi], ti);
            if (found < 0) return (0, null);
            pos[qi] = found;
            gaps += found - ti;
            ti = found + 1;
        }
        return (Math.Max(1, 400 - gaps * 4 - text.Length / 2), pos);
    }
}
