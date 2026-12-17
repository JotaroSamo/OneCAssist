using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OneCAssist.Metadata;

namespace OneCAssist.Completion;

/// <summary>
/// Finds the call the caret is inside of ("СтрНайти(Текст, |") and builds parameter info for it:
/// built-in functions, members of inferred types, constructors after Новый, methods of this module.
/// </summary>
internal static class SignatureHelp
{
    private static readonly Regex NewBeforeRx = new(@"(?:Новый|New)\s+(?<t>[\p{L}_][\p{L}\p{Nd}_]*)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SignatureInfo? Find(string beforeNorm, ModuleModel? model, MethodInfo? method)
    {
        // The tail may start in the middle of a multi-line string (query text), which would flip quote parity.
        // Scan only the current statement: the caret line plus preceding lines that do not end a statement.
        var lines = beforeNorm.Split('\n');
        int first = lines.Length - 1;
        while (first > 0 && lines.Length - first < 8)
        {
            string prev = lines[first - 1].Trim();
            int cmt = prev.IndexOf("//", StringComparison.Ordinal);
            if (cmt >= 0 && prev.IndexOf('"') < 0) prev = prev[..cmt].TrimEnd();
            if (prev.Length == 0 || prev.EndsWith(';') || prev.StartsWith('|') || prev.StartsWith('&') || prev.StartsWith('#')) break;
            first--;
        }
        if (first > 0) beforeNorm = string.Join("\n", lines[first..]);

        // forward scan of the tail: open calls with their comma counts; strings and comments skipped
        var stack = new List<(int pos, int commas)>();
        bool str = false, comment = false;
        for (int i = 0; i < beforeNorm.Length; i++)
        {
            char c = beforeNorm[i];
            if (c == '\n') { comment = false; continue; }
            if (comment) continue;
            if (c == '"') { str = !str; continue; }
            if (str) continue;
            if (c == '/' && i + 1 < beforeNorm.Length && beforeNorm[i + 1] == '/') { comment = true; continue; }
            switch (c)
            {
                case '(': stack.Add((i, 0)); break;
                case ')': if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); break;
                case ',': if (stack.Count > 0) stack[^1] = (stack[^1].pos, stack[^1].commas + 1); break;
                case ';': stack.Clear(); break;
            }
        }
        if (comment || stack.Count == 0) return null;
        var (p, commas) = stack[^1];

        SignatureInfo? info = null;
        var nm = NewBeforeRx.Match(beforeNorm, 0, p);
        if (nm.Success && nm.Index + nm.Length == p)
            info = FromConstructor(nm.Groups["t"].Value);
        else
        {
            var segs = Chain.Backward(beforeNorm, p);
            if (segs == null || segs.Count == 0) return null;
            var name = segs[^1].Name;
            if (segs.Count == 1)
            {
                var mm = model?.Methods.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (mm != null) info = FromMethod(mm, commas);
                else if (BslLibrary.Globals.TryGetValue(name, out var g) && g.IsMethod) info = FromBuiltin(g, "");
            }
            else if (model != null)
            {
                var owner = model.ResolveChain(segs.Take(segs.Count - 1).ToList(), method);
                if (owner?.Name != null && TypeRegistry.TryGet(owner.Name, out var td)
                    && td.Members.TryGetValue(name, out var mem) && mem.IsMethod)
                {
                    info = FromBuiltin(mem, td.Name + ".");
                    if (td.Name.StartsWith("ОбщийМодуль.", StringComparison.OrdinalIgnoreCase) &&
                        model.Md?.Config.Find(MdKind.CommonModule, td.Name[12..]) is { } module &&
                        model.Md.ExportSignature(module, name) is { } export && commas < export.Params.Count)
                    {
                        info.Sig.Prefix = module.Name + ".";
                        info.ActiveDoc = ModuleModel.ParamDoc(export, export.Params[commas].Name);
                    }
                }
            }
        }
        if (info == null || info.Sig.Params == null || info.Sig.Params.Count == 0) return null;

        int last = info.Sig.Params.Count - 1;
        bool variadic = info.Sig.Params.Any(x => x.Text == "…");
        info.Active = variadic ? Math.Min(commas, last) : commas;
        if (info.Active > last) return null; // more arguments than parameters: probably a different call
        return info;
    }

    private static SignatureInfo FromBuiltin(BuiltinDoc d, string prefix) => new()
    {
        Sig = new SigParts { Prefix = prefix, Name = d.Name, Params = SigParts.ParseParams(d.Params), Returns = d.Returns },
        Description = d.Description,
    };

    private static SignatureInfo? FromConstructor(string type)
    {
        if (!TypeRegistry.TryGet(type, out var td) || td.Constructor == null) return null;
        int open = td.Constructor.IndexOf('('), close = td.Constructor.LastIndexOf(')');
        if (open < 0 || close <= open) return null;
        return new SignatureInfo
        {
            Sig = new SigParts { Prefix = "Новый ", Name = td.Name, Params = SigParts.ParseParams(td.Constructor[(open + 1)..close]) },
            Description = td.Description,
        };
    }

    private static SignatureInfo FromMethod(MethodInfo m, int active)
    {
        var info = new SignatureInfo { Sig = MethodSig(m), Description = ModuleDoc.Description(m.DocComment) };
        if (active < m.Params.Count) info.ActiveDoc = ModuleModel.ParamDoc(m, m.Params[active].Name);
        return info;
    }

    public static SigParts MethodSig(MethodInfo m) => new()
    {
        Prefix = m.IsFunction ? "Функция " : "Процедура ",
        Name = m.Name,
        Params = m.Params.Select(v => new SigParam((v.ByVal ? "Знач " : "") + v.Name + (v.Default != null ? " = " + v.Default : ""), v.Default != null)).ToList(),
        Returns = m.ReturnType ?? "",
    };
}

/// <summary>Splits a BSP-style comment into description / parameters / return value.</summary>
internal static class ModuleDoc
{
    private static readonly Regex SectionRx = new(@"^\s*(Параметры|Возвращаемое значение|Пример|Parameters|Returns|Example)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Description(string doc)
    {
        var lines = doc.Split('\n');
        var res = new List<string>();
        foreach (var l in lines)
        {
            if (SectionRx.IsMatch(l)) break;
            res.Add(l.Trim());
        }
        return string.Join("\n", res).Trim();
    }

    public static string? Example(string doc) => Section(doc, "Пример|Example", "\n");
    public static string? Returns(string doc) => Section(doc, "Возвращаемое значение|Returns", " ");

    private static string? Section(string doc, string headings, string separator)
    {
        var lines = doc.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var header = SectionRx.Match(lines[i]);
            if (!header.Success || !Regex.IsMatch(header.Groups[1].Value, "^(?:" + headings + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
            var res = new List<string> { lines[i][header.Length..].Trim() };
            for (int j = i + 1; j < lines.Length && !SectionRx.IsMatch(lines[j]); j++)
                res.Add(separator == " " ? lines[j].Trim() : lines[j].TrimEnd());
            var s = string.Join(separator, res).Trim();
            return s.Length > 0 ? s : null;
        }
        return null;
    }
}
