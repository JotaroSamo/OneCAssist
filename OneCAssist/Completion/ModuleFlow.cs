using System;
using System.Collections.Generic;
using System.Linq;
using Kind = OneCAssist.Completion.BslSyntax.Kind;
using Node = OneCAssist.Completion.BslSyntax.Node;

namespace OneCAssist.Completion;

internal sealed partial class ModuleModel
{
    internal sealed record Binding(VarInfo Symbol, Node Site, bool Declaration, bool Write);
    private Dictionary<(int, int), Binding>? _bindings;
    internal IReadOnlyDictionary<(int, int), Binding> Bindings => _bindings ??= BindNames();

    // Bind only bare names. A member token belongs to the receiver, even when it
    // has the same spelling as a local. Traverse iteratively for long expressions.
    private Dictionary<(int, int), Binding> BindNames()
    {
        var result = new Dictionary<(int, int), Binding>();
        var methods = Methods.ToDictionary(m => m.StartLine);
        var todo = new Stack<(Node node, MethodInfo? scope, Kind parent, int slot)>();
        todo.Push((Syntax.Root, null, Kind.Module, 0));
        var declared = new HashSet<VarInfo>();
        while (todo.TryPop(out var entry))
        {
            var (node, scope, parent, slot) = entry;
            if (node.Kind == Kind.Method) methods.TryGetValue(node.Line, out scope);
            if (node.Kind is Kind.Name or Kind.Parameter && !(parent == Kind.Call && slot == 0) &&
                FindVar(node.Text, scope) is { } symbol)
            {
                bool write = slot == 0 && parent is Kind.Assignment or Kind.ForEach or Kind.Range;
                bool declaration = node.Kind == Kind.Parameter || parent == Kind.Declaration ||
                    write && symbol.Method == scope && !symbol.Declared && symbol.Kind != VarKind.Param && declared.Add(symbol);
                result[(node.Line, node.Col)] = new Binding(symbol, node, declaration, write);
            }
            for (int i = node.Children.Length - 1; i >= 0; i--)
                todo.Push((node.Children[i], scope, node.Kind, i));
        }
        return result;
    }

    internal enum Certainty { Unassigned, Known, Unknown, MaybeUnassigned }
    internal readonly record struct Fact(Certainty State, TypeRef? Type = null);
    internal sealed class Flow
    {
        internal readonly Dictionary<VarInfo, Fact> Values = new();
        internal readonly Dictionary<VarInfo, string> Aliases = new();
        internal Fact Get(VarInfo symbol) => Values.GetValueOrDefault(symbol);
        internal TypeRef? TypeOf(VarInfo symbol) => Get(symbol).Type;
        internal Flow Copy()
        {
            var copy = new Flow();
            foreach (var kv in Values) copy.Values.Add(kv.Key, kv.Value);
            foreach (var kv in Aliases) copy.Aliases.Add(kv.Key, kv.Value);
            return copy;
        }

        internal static Flow Merge(List<Flow> paths)
        {
            if (paths.Count == 1) return paths[0];
            var result = new Flow();
            foreach (var (symbol, key) in paths[0].Aliases)
                if (paths.All(p => p.Aliases.GetValueOrDefault(symbol) == key))
                    result.Aliases[symbol] = key;
            foreach (var symbol in paths.SelectMany(p => p.Values.Keys).Distinct())
            {
                var facts = paths.Select(p => p.Get(symbol)).ToArray();
                var first = facts[0];
                if (facts.Any(f => f.State is Certainty.Unassigned or Certainty.MaybeUnassigned))
                    result.Values[symbol] = new(Certainty.MaybeUnassigned,
                        symbol.Kind is VarKind.Loop or VarKind.Counter ? facts.FirstOrDefault(f => f.Type != null).Type : null);
                else if (first.Type?.Name is { } name && facts.All(f => string.Equals(f.Type?.Name, name, StringComparison.OrdinalIgnoreCase)))
                    result.Values[symbol] = new(Certainty.Known, new(name)
                    {
                        Extra = Common(facts.Select(f => f.Type?.Extra)),
                        RowExtra = Common(facts.Select(f => f.Type?.RowExtra))
                    });
                else result.Values[symbol] = new(Certainty.Unknown);
            }
            return result;
        }

        internal static HashSet<string>? Common(IEnumerable<HashSet<string>?> values)
        {
            HashSet<string>? common = null;
            foreach (var set in values)
            {
                if (set == null) return null;
                if (common == null) common = new(set, StringComparer.OrdinalIgnoreCase);
                else common.IntersectWith(set);
            }
            return common;
        }
    }

    private (MethodInfo method, int line, int col, Flow flow)? _lastFlow;
    internal Flow? FlowAt(MethodInfo? method, int? line, int column)
    {
        if (method == null || !line.HasValue) return null;
        if (_lastFlow is { } cached && cached.method == method && cached.line == line && cached.col == column) return cached.flow;
        var body = Syntax.Root.Children.FirstOrDefault(n => n.Kind == Kind.Method && n.Line == method.StartLine);
        if (body == null) return null;
        var state = new Flow();
        foreach (var param in method.Params)
        {
            var type = param.AssignLines.Count == 0 ? TypeOfVar(param) : null;
            state.Values[param] = new(type == null ? Certainty.Unknown : Certainty.Known, type);
        }
        foreach (var global in ModuleVars.Values) state.Values[global] = new(Certainty.Unknown);
        // Assignments from unrelated methods are not initializers. Only use direct module-level writes.
        foreach (var init in Syntax.Root.Children)
            if (init.Kind == Kind.Assignment && init.Children[0].Kind == Kind.Name &&
                ModuleVars.TryGetValue(init.Text, out var variable) && variable.AssignLines.Count == 0)
            {
                var type = Infer(init.Children[1], null, 0, state);
                state.Values[variable] = new(type == null ? Certainty.Unknown : Certainty.Known, type);
            }
        var caret = (line.Value, column);
        state = Visit(body.Children, state, 0) ?? new Flow();
        _lastFlow = (method, line.Value, column, state);
        return state;

        Flow? Visit(Node[] nodes, Flow current, int depth)
        {
            if (depth > 64) return new Flow();
            foreach (var node in nodes)
            {
                if ((node.Line, node.Col).CompareTo(caret) >= 0) break;
                if (node.Kind == Kind.Block)
                {
                    if (node.End.CompareTo(caret) > 0)
                    {
                        var active = node.Children.LastOrDefault(b => (b.Line, b.Col).CompareTo(caret) <= 0);
                        return active == null ? current : Visit(active.Children, current, depth + 1);
                    }
                    var paths = new List<Flow>();
                    foreach (var branch in node.Children)
                        if (Visit(branch.Children, current.Copy(), depth + 1) is { } exit) paths.Add(exit);
                    // An if without else and every loop can execute zero times.
                    if (node.Children[^1].Text.ToUpperInvariant() is not ("ИНАЧЕ" or "ELSE" or "ИСКЛЮЧЕНИЕ" or "EXCEPT"))
                        paths.Add(current);
                    if (paths.Count == 0) return null;
                    current = Flow.Merge(paths);
                    continue;
                }
                if (node.Kind == Kind.Parameter) continue;
                if (node.End.CompareTo(caret) > 0) break;
                if (node.Kind is Kind.Return or Kind.Raise) return null;
                // A column can be added either as a statement or as the RHS of an assignment.
                if (node.Kind is Kind.Expression or Kind.Assignment &&
                    node.Children[^1] is { Kind: Kind.Call, Children: [ { Kind: Kind.Member } member, .. ] } call)
                {
                    var target = member.Children[0];
                    bool column = target.Kind == Kind.Member && target.Text.Equals("Колонки", StringComparison.OrdinalIgnoreCase);
                    if (column) target = target.Children[0];
                    string op = member.Text.ToUpperInvariant();
                    int slot = column && op == "ВСТАВИТЬ" ? 2 : 1;
                    if (target.Kind == Kind.Name && (column ? op is "ДОБАВИТЬ" or "ВСТАВИТЬ" : op == "ВСТАВИТЬ") &&
                        call.Children.Length > slot && LiteralText(call.Children[slot]) is { } field &&
                        System.Text.RegularExpressions.Regex.IsMatch(field, "^" + Id + "$", RO) &&
                        FindVar(target.Text, method) is { } receiver &&
                        current.TypeOf(receiver) is { } old &&
                        string.Equals(old.Name, column ? "ТаблицаЗначений" : "Структура", StringComparison.OrdinalIgnoreCase))
                    {
                        // Copy on write: a sibling branch still sees the pre-branch shape.
                        var updated = old.Clone();
                        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if ((column ? old.RowExtra : old.Extra) is { } known) fields.UnionWith(known);
                        fields.Add(field);
                        if (column) updated.RowExtra = fields; else updated.Extra = fields;
                        current.Values[receiver] = new(Certainty.Known, updated);
                    }
                }
                if (node.Kind is not (Kind.Assignment or Kind.Range or Kind.ForEach)) continue;
                var lhs = node.Children[0];
                if (lhs.Kind != Kind.Name || !Bindings.TryGetValue((lhs.Line, lhs.Col), out var binding)) continue;
                var symbol = binding.Symbol;
                UpdateAlias(node, symbol, method, current);
                var type = node.Kind switch
                {
                    Kind.Range => new TypeRef("Число"),
                    Kind.ForEach => ElementOf(Infer(node.Children[1], method, 0, current)),
                    _ => Infer(node.Children[1], method, 0, current)
                };
                current.Values[symbol] = new(type == null ? Certainty.Unknown : Certainty.Known, type);
            }
            return current;
        }
    }
}
