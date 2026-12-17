using System;
using System.Collections.Generic;
using System.Linq;
using Kind = OneCAssist.Completion.BslSyntax.Kind;
using Node = OneCAssist.Completion.BslSyntax.Node;

namespace OneCAssist.Completion;

internal sealed partial class ModuleModel
{
    private Dictionary<string, Dictionary<string, MemberSeen>>? _observed;
    private readonly HashSet<VarInfo> _aliasSymbols = new();

    private string? ObservedRoot(string name, MethodInfo? method, Flow? flow)
    {
        if (FindVar(name, method) is { } symbol) return flow?.Aliases.GetValueOrDefault(symbol);
        return MetadataRoot(name);
    }

    private static string? MetadataRoot(string name)
    {
        string key = name.ToLowerInvariant();
        return key is "объект" or "этотобъект" or "элементы" or "движения" or "справочники" or "документы" ? key : null;
    }

    private string? ObservedKey(Node node, MethodInfo? method, Flow flow, int depth = 0)
    {
        if (depth > 16) return null;
        if (node.Kind == Kind.Name) return ObservedRoot(node.Text, method, flow);
        if (node.Kind is not (Kind.Member or Kind.Call or Kind.Index)) return null;
        if (ObservedKey(node.Children[0], method, flow, depth + 1) is not { Length: < 512 } key) return null;
        return key + (node.Kind == Kind.Member ? "." + node.Text.ToLowerInvariant() : node.Kind == Kind.Call ? "()" : "[]");
    }

    private void UpdateAlias(Node node, VarInfo symbol, MethodInfo? method, Flow flow)
    {
        if (node.Kind == Kind.Assignment && ObservedKey(node.Children[1], method, flow) is { } key)
        {
            flow.Aliases[symbol] = key;
        }
        else flow.Aliases.Remove(symbol);
    }

    internal Dictionary<string, MemberSeen>? SeenMembers(List<Seg> segments, MethodInfo? method, Flow? flow)
    {
        var first = segments[0];
        string? root = first.Call ? null : ObservedRoot(first.Name, method, flow);
        if (root == null)
        {
            if (FindVar(first.Name, method) is { } variable)
            {
                if (_observed == null) IndexObserved();
                if (_aliasSymbols.Contains(variable) || MetadataRoot(first.Name) != null) return new();
            }
            return ChainMembers.GetValueOrDefault(Chain.Key(segments));
        }
        if (_observed == null) IndexObserved();
        string key = root + Chain.Key(segments)[first.Name.Length..];
        return _observed!.GetValueOrDefault(key) ?? new();
    }

    // Index reads and writes at their use site. Reusing the same local for a
    // second register must not copy fields from the first movement into it.
    private void IndexObserved()
    {
        var index = new Dictionary<string, Dictionary<string, MemberSeen>>(StringComparer.Ordinal);
        var methods = Methods.ToDictionary(m => m.StartLine);
        var candidates = new List<(MethodInfo scope, Node source)>();
        var posting = new HashSet<MethodInfo>();
        Visit(Syntax.Root.Children, null, new Flow(), 0);
        foreach (var (scope, source) in candidates)
        {
            if (!posting.Contains(scope) || FindVar(source.Text, scope) != null ||
                ReservedWords.Contains(source.Text) || MetadataRoot(source.Text) != null ||
                methods.Values.Any(m => m.Name.Equals(source.Text, StringComparison.OrdinalIgnoreCase))) continue;
            // Bare Дата is a document field, unlike the global constructor Дата(...).
            if (BslLibrary.Globals.ContainsKey(source.Text) && !source.Text.Equals("Дата", StringComparison.OrdinalIgnoreCase)) continue;
            if (!index.TryGetValue("этотобъект", out var fields)) index["этотобъект"] = fields = new(StringComparer.OrdinalIgnoreCase);
            fields.TryAdd(source.Text, new MemberSeen { Name = source.Text, Count = 1, Line = source.Line, Inferred = true });
        }
        _observed = index;

        Flow Visit(Node[] nodes, MethodInfo? scope, Flow flow, int depth)
        {
            if (depth > 64) return new Flow();
            var todo = new Stack<Node>();
            foreach (var node in nodes)
            {
                if (node.Kind == Kind.Method)
                {
                    if (methods.TryGetValue(node.Line, out var method)) Visit(node.Children, method, new Flow(), depth + 1);
                    continue;
                }
                if (node.Kind == Kind.Block)
                {
                    var paths = node.Children.Select(branch => Visit(branch.Children, scope, flow.Copy(), depth + 1)).ToList();
                    if (node.Children.LastOrDefault()?.Text.ToUpperInvariant() is not ("ИНАЧЕ" or "ELSE" or "ИСКЛЮЧЕНИЕ" or "EXCEPT"))
                        paths.Add(flow);
                    flow = Flow.Merge(paths);
                    continue;
                }
                if (Md == null && scope != null && scope.Name.Equals("ОбработкаПроведения", StringComparison.OrdinalIgnoreCase))
                {
                    if (node.Kind == Kind.ForEach && node.Children[1].Kind == Kind.Name)
                        candidates.Add((scope, node.Children[1]));
                    if (node.Kind == Kind.Assignment && node.Children[0].Kind == Kind.Member &&
                        ObservedKey(node.Children[0].Children[0], scope, flow)?.Split('.') is
                            ["движения", _, "добавить()" or "добавитьприход()" or "добавитьрасход()"])
                    {
                        posting.Add(scope);
                        if (node.Children[1].Kind == Kind.Name) candidates.Add((scope, node.Children[1]));
                    }
                }
                todo.Push(node);
                while (todo.TryPop(out var part))
                {
                    if (part.Kind == Kind.Member && part.Text.Length > 0 && CodeContext.IsIdentChar(part.Text[0]) &&
                        ObservedKey(part.Children[0], scope, flow) is { } key)
                    {
                        if (!index.TryGetValue(key, out var fields)) index[key] = fields = new(StringComparer.OrdinalIgnoreCase);
                        Bump(fields, part.Text, part.Line);
                    }
                    foreach (var child in part.Children) todo.Push(child);
                }
                if (node.Kind is Kind.Assignment or Kind.ForEach or Kind.Range && node.Children[0].Kind == Kind.Name &&
                    FindVar(node.Children[0].Text, scope) is { } symbol)
                {
                    UpdateAlias(node, symbol, scope, flow);
                    if (flow.Aliases.ContainsKey(symbol)) _aliasSymbols.Add(symbol);
                }
            }
            return flow;
        }
    }
}
