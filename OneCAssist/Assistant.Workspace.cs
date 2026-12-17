using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private sealed record SearchSession(WorkspaceIndex Index, string Word, bool Callers, bool Outgoing,
        string? Origin, MetadataIndex? Metadata, Dictionary<string, EditorReader.OpenModule> Editors,
        bool Symbols, LiveCatalog? Catalog);
    private sealed record SearchFilter(SearchSession Search, string Filter, int Gen, int Seq);
    private SearchSession? _search;
    private SearchFilter? _pendingFilter;
    private int _filterGen;
    private string _shownFilter = "";

    internal static List<string>? ModulePath(ModuleModel model, int? line, string before) =>
        line != null && PeekChain(before) is { } path && model.FindVar(path[0], model.MethodAt(line)) == null ? path : null;

    internal static int? ExportedLine(string text, string word)
    {
        var methods = BslScanner.Scan(text, true)
            .Where(m => m.Name.Equals(word, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return methods.Length == 1 ? methods[0].Line - 1 : null;
    }

    private bool JumpToMethod(MetadataIndex md, string path, string word, EditorSnapshot snap, int seq)
    {
        var editors = EditorReader.OpenModules(snap.Document, () => Fresh(seq))
            .Where(d => string.Equals(md.OwnerOf(d.Text)?.SourcePath, path, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToList();
        if (editors.Count != 1) return false;
        return ExportedLine(editors[0].Text, word) is { } line &&
            EditorReader.TryJump(snap.Document, editors[0], line, () => Fresh(seq));
    }

    private void StartSearch(Command cmd, string word, bool afterDot, ModuleModel model, EditorSnapshot snap, int seq)
    {
        var caret = snap.CaretRect;
        if (cmd != Command.Symbols && word.Length == 0) { Message(seq, "Поиск", "Установите курсор на имя", caret); return; }
        var md = _engine.Metadata;
        var docs = EditorReader.OpenModules(snap.Document, () => Fresh(seq))
            .Select(d => (editor: d, path: md?.OwnerOf(d.Text)?.SourcePath)).ToList();
        var paths = docs.ToLookup(d => d.path, StringComparer.OrdinalIgnoreCase);
        var editors = new Dictionary<string, EditorReader.OpenModule>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<(string, string, string)>();
        string? currentPath = null;
        foreach (var (editor, source) in docs)
        {
            if (!Fresh(seq)) return;
            var first = BslScanner.MethodNames(editor.Text).FirstOrDefault();
            string label = $"Открыт №{sources.Count + 1} · {first ?? "Модуль"}";
            string path = source != null && paths[source].Count() == 1 ? source : label;
            if (path == source) label = $"Открыт · {System.IO.Path.GetRelativePath(md!.Config.Root, path)}";
            if (editor.Id.Matches(snap.Document)) currentPath = path;
            editors.Add(label, editor);
            sources.Add((path, label, editor.Text));
        }
        var index = WorkspaceIndex.WithEditors(md?.Config.Workspace, sources);
        bool callers = cmd == Command.Callers, outgoing = cmd == Command.Callees;
        string? origin = null;
        if (callers || outgoing)
        {
            if (afterDot && PeekChain(snap.Before) is { } receiver)
                origin = md?.ResolveModule(receiver)?.SourcePath;
            else if (!afterDot && model.Methods.Any(m => m.Name.Equals(word, StringComparison.OrdinalIgnoreCase)))
                origin = currentPath ?? model.Owner?.SourcePath;
        }
        var catalog = md == null && _settings.LiveMetadata &&
            _catalogOwner == ((uint)snap.ProcessId, Native.GetForegroundWindow()) ? _catalog : null;
        var search = new SearchSession(index, word, callers, outgoing, origin, md, editors, cmd == Command.Symbols, catalog);
        var (rows, title) = SearchRows(search, "", () => !Fresh(seq));
        if (!Fresh(seq) || !EditorReader.IsFocused(snap.Document)) return;
        if (rows.Count == 0)
        {
            if (search.Symbols)
            {
                Message(seq, "Поиск", "Нет доступных методов или объектов. Откройте модуль или подключите выгрузку", caret);
                return;
            }
            Message(seq, "Поиск", md == null ? $"«{word}» не найдено в открытых модулях. Подключите выгрузку для поиска по конфигурации"
                : $"«{word}» не найдено", caret);
            return;
        }
        PostUi(() => ShowNav(seq, title, rows, caret, document: snap.Document, search: search));
    }

    private void FilterWorkspace(SearchFilter job)
    {
        bool Cancelled() => !Fresh(job.Seq) || job.Gen != Volatile.Read(ref _filterGen);
        if (Cancelled()) return;
        var (rows, title) = SearchRows(job.Search, job.Filter, Cancelled);
        if (Cancelled()) return;
        PostUi(() =>
        {
            if (Cancelled() || !_nav.Visible || !ReferenceEquals(_search, job.Search) || job.Filter != _navFilter) return;
            _shownFilter = job.Filter;
            _navItems = rows;
            _navTitle = title;
            _nav.FooterText = NavFooter();
            var suggestions = rows.Select((it, i) => new Suggestion(new Candidate(it.Text, it.Kind)
                { Detail = it.Detail, Index = i }, 0, null)).ToList();
            if (rows.Count == 0)
                suggestions.Add(new Suggestion(new Candidate("Совпадений нет", CandidateKind.Hint) { Index = -1 }, 0, null));
            _nav.Replace(suggestions);
        });
    }

    internal static bool MatchesSearch(WorkspaceIndex.Hit hit, string filter)
    {
        if (filter.Length == 0) return true;
        var text = $"{hit.File} {hit.Owner} {hit.Name} {hit.Preview}";
        return text.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            CompletionEngine.Match(new Candidate(text, CandidateKind.Hint), filter).score > 0;
    }

    private static (List<NavItem> items, string title) SearchRows(SearchSession search, string filter, Func<bool> cancelled)
    {
        if (search.Symbols) return SymbolRows(search.Index, search.Metadata, search.Catalog, filter, cancelled);
        var hits = search.Index.Find(search.Word, search.Callers, search.Outgoing, search.Origin,
            names => search.Metadata?.ResolveModule(names)?.SourcePath, (h, _) => MatchesSearch(h, filter), cancelled)
            .Take(501).ToArray();
        var rows = hits.Take(500).Select(pair =>
        {
            var h = pair.hit;
            string owner = h.Owner.Length > 0 ? h.Owner : "Код модуля";
            string prefix = search.Callers || search.Outgoing ? $"[{pair.depth + 1}] {owner} → {h.Name}" : h.Preview[..Math.Min(110, h.Preview.Length)];
            var preview = new DocInfo { Title = $"{owner} · строка {h.Row + 1}", Subtitle = h.File, Code = h.Context };
            return new NavItem(h.Row, 0, prefix, $"{h.File}:{h.Row+1}", CandidateKind.Hint, Preview: preview);
        }).ToList();
        var title = (search.Callers ? "Кто вызывает" : search.Outgoing ? "Что вызывает" : "Поиск") +
            $" «{search.Word}» · {rows.Count}" + (hits.Length > 500 ? "+" : "");
        return (rows, title);
    }
}
