using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private sealed record QueryStops(DocumentId Document, string Source, int At, int[] Remaining);
    private QueryStops? _stops; // UI
    private bool _queryTray;
    private (int Seq, DocumentId Document)? _pendingEnums;

    internal static bool QueryText(EditorSnapshot snap, out string text, out int caret)
    {
        text = ModuleModel.Normalize(snap.Pattern.DocumentRange.GetText(-1));
        caret = 0;
        if (EditorReader.ReadPrefix(snap) is not { } raw) return false;
        var prefix = ModuleModel.Normalize(raw);
        caret = prefix.Length;
        return text.StartsWith(prefix, StringComparison.Ordinal) &&
            prefix.EndsWith(ModuleModel.Normalize(snap.Before), StringComparison.Ordinal);
    }

    private LiveCatalog? QueryCatalog(EditorSnapshot snap)
    {
        uint pid = (uint)snap.ProcessId;
        UpdateCatalog(pid, query: true);
        return _settings.LiveMetadata && _engine.Metadata == null &&
            _catalogOwner == (pid, Native.GetForegroundWindow()) ? _catalog : null;
    }

    private void RefreshQuery(int seq, bool open, bool forced)
    {
        if (EditorReader.ReadQuery() is not { Collapsed: true } snap ||
            !QueryText(snap, out string text, out int caret))
        {
            Post(new(seq, open, Rectangle.Empty, new(), "", 0, null));
            return;
        }
        if (!Fresh(seq)) return;
        var catalog = QueryCatalog(snap);
        var items = _engine.QueryConsole(text, caret, forced, catalog: catalog);
        var context = CodeContext.Parse(snap.Before);
        // The first dot may arrive before the background designer scan has finished.
        if (open && items.Count == 0 && _scan != null && _settings.LiveMetadata && _engine.Metadata == null &&
            QueryCompletion.EnumContext(snap.Before, context) != null)
        {
            _pendingEnums = (seq, snap.Document);
            PostUi(() => { if (Fresh(seq)) HidePopup(cancelRefresh: false); });
            return;
        }
        Log.Debug($"Консоль запросов: кандидатов {items.Count}, XML {(_engine.Metadata != null ? "есть" : "нет")}, каретка {(snap.CaretRect.IsEmpty ? "недоступна" : "видна")}");
        Post(new(seq, open, snap.CaretRect, items, context.Prefix,
            snap.CharWidth, null, snap.Document));
    }

    private static bool MissingQueryTables(string before)
    {
        var context = CodeContext.Parse(before);
        return context.AfterDot && !context.InStringOrComment &&
            Chain.Backward(before, context.DotIndex) is { Count: 1 } chain &&
            MetadataIndex.QueryClasses.Contains(chain[0].Name, StringComparer.OrdinalIgnoreCase);
    }

    private void IdleQuery()
    {
        int seq = Volatile.Read(ref _seq), gen = Volatile.Read(ref _hintGen);
        if (EditorReader.ReadQuery() is not { } snap) return;
        var catalog = QueryCatalog(snap);
        if (_pendingEnums is { } pending && _scan == null)
        {
            _pendingEnums = null;
            if (Fresh(pending.Seq) && pending.Document.Matches(snap.Document))
            {
                RefreshQuery(pending.Seq, true, true);
                return;
            }
        }
        if (!_caretCheck || !QueryText(snap, out var text, out int caret)) return;
        var problems = QueryChecks.Console(text, _engine.Metadata);
        var (line, col) = QueryPosition(text, caret);
        var problem = snap.Collapsed ? problems.FirstOrDefault(p => p.Line == line) : null;
        if (problem == null && snap.Collapsed && _engine.Metadata == null)
        {
            var name = QueryCompletion.EnumContext(snap.Before, CodeContext.Parse(snap.Before));
            if ((name != null || MissingQueryTables(snap.Before)) && _engine.QueryConsole(text, caret, catalog: catalog).Count == 0)
                problem = new(line, col, Severity.Hint, !_settings.LiveMetadata || name == null
                    ? "Для списка укажите папку XML в трее → Метаданные конфигурации"
                    : name.Length == 0 ? "Раскройте «Перечисления» в Конфигураторе или подключите XML"
                    : "Раскройте ветку «Значения» в Конфигураторе или подключите XML");
        }
        var underline = problem != null && _settings.UnderlineErrors
            ? ProblemBounds(snap, text.Split('\n')[line], col, problem.Col) : Rectangle.Empty;
        if (!Fresh(seq) || gen != Volatile.Read(ref _hintGen)) return;
        _caretCheck = false;
        PostUi(() =>
        {
            if (!Fresh(seq) || gen != Volatile.Read(ref _hintGen) ||
                !EditorReader.IsEditorForeground(out var pid) || pid != snap.ProcessId) return;
            _hintDocument = snap.Document;
            ShowHint(problem, snap.CaretRect, null, underline);
        });
    }

    private void QueryCommand(int seq, bool format)
    {
        if (EditorReader.ReadQuery() is not { } snap || !Fresh(seq) ||
            !QueryText(snap, out var text, out int caret)) return;
        if (format)
        {
            ReplaceQuery(snap, text, QueryActions.Format(text, _engine.Metadata), seq, "Форматирование запроса");
            return;
        }
        var actions = QueryActions.Get(text, caret, _engine.Metadata);
        int line = QueryPosition(text, caret).line;
        foreach (var problem in QueryChecks.Console(text, _engine.Metadata))
        {
            if (problem.Line != line || problem.Fix is not { } fix) continue;
            int start = EditorReader.NormOffset(text, fix.Line, fix.Col);
            int end = EditorReader.NormOffset(text, fix.Line, fix.EndCol);
            if (start >= 0 && end >= start)
                actions.Insert(0, new(fix.Title, text[..start] + fix.Text + text[end..]));
        }

        void Apply(int current, QueryAction action)
        {
            if (!Fresh(current) || EditorReader.ReadQuery() is not { } now || now.Document != snap.Document ||
                !QueryText(now, out var actual, out int at) || actual != text || at != caret) return;
            if (action.Copy) CopyQuery(current, now.Document, action.Text);
            else ReplaceQuery(now, actual, action.Text, current, action.Title);
        }
        PostUi(() => ShowQueryMenu(seq, actions, snap.CaretRect, snap.Document, Apply));
    }

    private void ReplaceQuery(EditorSnapshot snap, string text, string replacement, int seq, string title)
    {
        replacement = ModuleModel.Normalize(replacement);
        if (text == replacement || !Fresh(seq)) return;
        var model = new ModuleModel(text);
        int last = model.LineCount - 1;
        bool applied = false;
        BeginExpansion(seq);
        try { applied = ApplyEdit(snap, model, 0, 0, last, model.Lines[last].Length, text, replacement, seq, title); }
        finally
        {
            FinishExpansion(snap.Document, current => applied && QueryText(current, out var actual, out int at) &&
                actual == replacement && at == replacement.Length);
        }
    }

    private static (int line, int col) QueryPosition(string text, int offset)
    {
        var prefix = text.AsSpan(0, offset);
        return (prefix.Count('\n'), offset - prefix.LastIndexOf('\n') - 1);
    }

    private static (string Text, int[] Stops) QueryTemplate(string body)
    {
        var text = new StringBuilder();
        var stops = new SortedDictionary<char, int>();
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] == '$' && i + 1 < body.Length && char.IsAsciiDigit(body[i + 1]))
                stops[body[++i]] = text.Length;
            else text.Append(body[i]);
        }
        return (text.ToString(), stops.Values.ToArray());
    }

    private void ExpandQuery(string body, EditorSnapshot snap, int prefix, int tail, int seq)
    {
        if (!QueryText(snap, out var source, out int caret) || caret < prefix || caret + tail > source.Length) return;
        int start = caret - prefix;
        var (line, col) = QueryPosition(source, start);
        var indent = new string(source[(start - col)..start].TakeWhile(c => c is ' ' or '\t').ToArray());
        var (text, stops) = QueryTemplate(body.Replace("\n", "\n" + indent));
        if (!ApplyEdit(snap, new ModuleModel(source), line, col, line, col + prefix + tail,
            source[start..(caret + tail)], text, seq, "Шаблон запроса")) return;
        if (stops.Length > 0)
            MoveQuery(snap, source[..start] + text + source[(caret + tail)..], stops.Select(p => start + p).ToArray(), seq);
    }

    // Only the current placeholder may have changed since the preceding Tab.
    private static int[]? NextStops(QueryStops state, string text, int caret)
    {
        if (caret < state.At || !text.AsSpan(0, state.At).SequenceEqual(state.Source.AsSpan(0, state.At)) ||
            !text.AsSpan(caret).SequenceEqual(state.Source.AsSpan(state.At))) return null;
        return state.Remaining.Select(p => p < state.At ? p : p + caret - state.At).ToArray();
    }

    private void AdvanceQuery(int seq, QueryStops state)
    {
        if (EditorReader.ReadQuery() is not { Collapsed: true } snap || snap.Document != state.Document ||
            !QueryText(snap, out var text, out int caret) || NextStops(state, text, caret) is not { } remaining) return;
        MoveQuery(snap, text, remaining, seq);
    }

    private void MoveQuery(EditorSnapshot snap, string text, int[] stops, int seq)
    {
        var (line, col) = QueryPosition(text, stops[0]);
        string raw = snap.Pattern.DocumentRange.GetText(-1);
        if (ModuleModel.Normalize(raw) != text || !EditorReader.Select(snap.Pattern, line, col, line, col, null,
            () => Fresh(seq) && EditorReader.IsFocused(snap.Document), raw)) return;
        PostUi(() =>
        {
            if (Fresh(seq)) _stops = stops.Length > 1 ? new(snap.Document, text, stops[0], stops[1..]) : null;
        });
    }

    private static void QueryIntegrationTests(Action<bool, string> check)
    {
        check(MissingQueryTables("ИЗ Справочник.Но") && !MissingQueryTables("ВЫБРАТЬ Н.") &&
            !MissingQueryTables("// ИЗ Справочник."), "Консоль: подсказка о выгрузке для списка таблиц");
        var (text, stops) = QueryTemplate("ВЫБРАТЬ $0\nИЗ $1");
        check(text == "ВЫБРАТЬ \nИЗ " && stops.SequenceEqual(new[] { 8, 12 }), "Позиции шаблона консоли");
        var document = new DocumentId(7, "8", true);
        check(!document.Matches(new(7, "8")), "Разделение редакторов запроса и модуля");
        var state = new QueryStops(document, text, 8, stops[1..]);
        check(NextStops(state, text.Insert(8, "Н.Код"), 13) is [17], "Tab после ввода выражения");
        check(NextStops(state, text + "А", 8) == null, "Отмена Tab после посторонней правки");
        check(QueryPosition(text, 12) == (1, 3), "Строка и колонка в запросе");
    }
}
