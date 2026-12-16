using System.Collections.Generic;
using System.Linq;

namespace OneCAssist.Completion;

internal readonly record struct SigParam(string Text, bool Optional);

/// <summary>A signature split into parts so the UI can colour it (name, parameters, return type).</summary>
internal sealed class SigParts
{
    public string Prefix = "";          // "Процедура ", "ТаблицаЗначений.", "Новый "
    public string Name = "";
    public List<SigParam>? Params;      // null: property / variable (no parentheses)
    public string Returns = "";         // "→ Тип" for methods, ": Тип" for values

    public static List<SigParam> ParseParams(string? text)
    {
        var list = new List<SigParam>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var raw in ModuleModel.SplitTopLevel(text))
        {
            var t = raw.Trim();
            if (t.Length == 0) continue;
            bool opt = t.StartsWith('[') && t.EndsWith(']');
            list.Add(new SigParam(opt ? t[1..^1] : t, opt || t == "…"));
        }
        return list;
    }

    public override string ToString() =>
        Prefix + Name + (Params == null ? "" : "(" + string.Join(", ", Params.Select(p => p.Optional ? $"[{p.Text}]" : p.Text)) + ")") +
        (Returns.Length > 0 ? (Params == null ? " : " : " → ") + Returns : "");
}

/// <summary>Content of the documentation panel next to the list.</summary>
internal sealed class DocInfo
{
    public string Title = "";           // plain title, used when Sig is null
    public SigParts? Sig;
    public string Subtitle = "";
    public string Body = "";
    public readonly List<(string Name, string Doc)> Params = new();
    public string? Code;

    public string HeaderText => Sig?.ToString() ?? Title;
}

/// <summary>Parameter info shown above the line while typing call arguments.</summary>
internal sealed class SignatureInfo
{
    public SigParts Sig = new();
    public int Active;                  // index of the parameter under the caret
    public string Description = "";
    public string? ActiveDoc;           // description of the active parameter, if known
}
