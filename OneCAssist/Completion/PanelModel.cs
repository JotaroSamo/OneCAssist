using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

/// <summary>A method row of the side panel. Region is the innermost region of the header, "" outside regions.</summary>
internal sealed record PanelMethod(string Name, int Line, int EndLine, int Col, bool Client, bool Server, bool Export, string Region);

/// <summary>A problem row of the side panel; Method is the name of the method with the problem, "" outside methods.</summary>
internal sealed record PanelProblem(Problem Problem, string Method);

/// <summary>Data for the side panel, computed on the worker from <see cref="ModuleModel"/>. No UI here.</summary>
internal static class PanelModel
{
    private static readonly Regex RegionRx = new(@"^\s*#\s*(?:(?<end>КонецОбласти|EndRegion)|(?:Область|Region)\s+(?<n>[\p{L}\p{Nd}_]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static List<PanelMethod> Methods(ModuleModel m)
    {
        var res = new List<PanelMethod>();
        var open = new Stack<string>();
        int li = 0;
        foreach (var mi in m.Methods.OrderBy(x => x.StartLine))
        {
            for (; li < mi.StartLine && li < m.LineCount; li++)
            {
                var r = RegionRx.Match(m.Lines[li]);
                if (!r.Success) continue;
                if (!r.Groups["end"].Success) open.Push(r.Groups["n"].Value);
                else if (open.Count > 0) open.Pop(); // an extra end while the code is being edited
            }
            var side = Directives.SideOf(mi, m.IsFormModule);
            bool both = side is ExecSide.ClientServer or ExecSide.ClientServerNoContext;
            res.Add(new PanelMethod(mi.Name, mi.StartLine, mi.EndLine, Navigation.ColOf(m, mi.StartLine, mi.Name),
                both || Directives.IsClient(side), both || Directives.IsServer(side), mi.Export, open.Count > 0 ? open.Peek() : ""));
        }
        return res;
    }

    /// <summary>Errors first, then in the order of the text.</summary>
    public static List<PanelProblem> Problems(ModuleModel m, IEnumerable<Problem> problems) =>
        problems.OrderBy(p => p.Severity).ThenBy(p => p.Line).ThenBy(p => p.Col)
            .Select(p => new PanelProblem(p, m.MethodAt(p.Line)?.Name ?? "")).ToList();

    /// <summary>Index of the method with the line, -1 between methods.</summary>
    public static int MethodAt(IReadOnlyList<PanelMethod> methods, int line)
    {
        for (int i = 0; i < methods.Count; i++)
            if (methods[i].Line <= line && line <= methods[i].EndLine) return i;
        return -1;
    }

    /// <summary>"1 ошибка", "2 ошибки", "5 ошибок".</summary>
    public static string Count(int n, string one, string few, string many)
    {
        int d = n % 100;
        return $"{n} {(d is >= 11 and <= 14 ? many : (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many })}";
    }
}
