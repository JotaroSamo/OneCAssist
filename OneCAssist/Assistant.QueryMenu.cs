using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private sealed class QueryMenu(List<QueryAction> actions, Action<int, QueryAction> apply)
    {
        internal readonly List<QueryAction> Actions = actions;
        internal readonly Action<int, QueryAction> Apply = apply;
        internal QueryAction? Picker;
        internal readonly HashSet<int> Selected = new();
        internal string Filter = "";

        internal void Toggle(int i)
        {
            if (!Selected.Add(i)) Selected.Remove(i);
        }

        internal string[] Selection() => Picker!.Fields!.Where((_, i) => Selected.Contains(i)).ToArray();

        internal List<NavItem> Rows() => Picker?.Fields is { } fields
            ? fields.Select((name, i) => new NavItem(i, 0, (Selected.Contains(i) ? "[x] " : "[ ] ") + name,
                "", CandidateKind.QueryField, name)).ToList()
            : Actions.Select((a, i) => new NavItem(i, 0, a.Title, a.Fields == null ? "" : "Выбор…", CandidateKind.Snippet)).ToList();

        internal string Footer => (Filter.Length == 0 ? "" : Filter + " · ") + (Picker == null
            ? "Действия · Enter — выбрать · Esc"
            : $"Выбрано {Selected.Count} · Пробел — выбор · Ctrl+A — все · Enter — вставить");
    }

    private QueryMenu? _queryMenu;

    // Explicit copy for transfer to a module. Never restore over a newer user copy.
    private readonly object _copyLock = new();
    private System.Threading.Timer? _copyTimer;
    private ClipboardSwap.Saved? _savedCopy;
    private uint _copyStamp;

    private void CopyQuery(int seq, DocumentId document, string code)
    {
        RestoreQueryCopy();
        var saved = ClipboardSwap.OnSta(ClipboardSwap.Save, readOnly: true);
        if (!Fresh(seq) || !EditorReader.IsFocused(document)) return;
        bool ok = false;
        lock (_copyLock)
        {
            if (_stopping || !Fresh(seq)) return;
            if (saved?.Ok == true)
            {
                uint stamp = ClipboardSwap.OnSta(() => ClipboardSwap.SetText(code, saved.Stamp));
                if (stamp != 0)
                {
                    _savedCopy = saved;
                    _copyStamp = stamp;
                    _copyTimer = new(_ => RestoreQueryCopy(stamp), null, 60000, System.Threading.Timeout.Infinite);
                    ok = true;
                }
            }
        }
        PostUi(() => _tray.ShowBalloonTip(3000, "OneCAssist",
            ok ? "Код запроса скопирован на 1 минуту. Вставьте его до следующей правки помощником." : "Не удалось скопировать запрос.",
            ok ? ToolTipIcon.Info : ToolTipIcon.Warning));
    }

    private void RestoreQueryCopy(uint expected = 0)
    {
        lock (_copyLock)
        {
            if (_savedCopy is not { } saved || expected != 0 && expected != _copyStamp) return;
            _copyTimer?.Dispose();
            _copyTimer = null;
            _savedCopy = null;
            ClipboardSwap.OnSta(() => { ClipboardSwap.Restore(saved, _copyStamp); return true; });
        }
    }

    private void ShowQueryMenu(int seq, List<QueryAction> actions, Rectangle caret, DocumentId document, Action<int, QueryAction> apply)
    {
        if (!Fresh(seq) || !_settings.Enabled || caret.IsEmpty || actions.Count == 0 ||
            !EditorReader.IsEditorForeground(out uint pid) || pid != document.ProcessId) return;
        HideAll();
        _queryMenu = new(actions, apply);
        _navDocument = document;
        _navItems = _queryMenu.Rows();
        _nav.FooterText = _queryMenu.Footer;
        _nav.ShowAt(caret, NavSuggestions(), 0, 0);
    }

    private void RefreshQueryMenu(QueryMenu menu, int keep = -1)
    {
        _navFilter = menu.Filter;
        _navItems = menu.Rows();
        var rows = NavSuggestions();
        if (rows.Count == 0) rows.Add(new(new("Совпадений нет", CandidateKind.Hint), 0, null));
        _nav.ToggleOnClick = menu.Picker != null;
        _nav.FooterText = menu.Footer;
        _nav.Replace(rows);
        int pos = rows.FindIndex(r => r.Candidate.Index == keep);
        if (pos > 0) _nav.MoveSelection(pos);
    }

    private void QueryMenuClick(Suggestion row)
    {
        if (_queryMenu is not { } menu || row.Candidate.Index < 0) return;
        int i = row.Candidate.Index;
        if (menu.Picker != null)
        {
            menu.Toggle(i);
            RefreshQueryMenu(menu, i);
        }
        else if (menu.Actions[i].Fields != null)
        {
            menu.Picker = menu.Actions[i];
            menu.Filter = "";
            RefreshQueryMenu(menu);
        }
        else SubmitQueryAction(menu, menu.Actions[i]);
    }

    private void SubmitQueryAction(QueryMenu menu, QueryAction action)
    {
        var fields = action.Fields == null ? null : menu.Selection();
        if (fields is { Length: 0 }) return;
        HideNav();
        QueueWorker(seq => menu.Apply(seq, fields == null ? action : action with { Text = action.Select!(fields) }));
    }

    private bool HandleQueryMenuKey(Keys vk, bool ctrl, bool alt, bool win, bool shift)
    {
        if (IsModifier(vk) || _queryMenu is not { } menu) return false;
        bool all = ctrl && !alt && !win && vk == Keys.A && menu.Picker != null;
        if (!all && (ctrl || alt || win)) { HideNav(); return false; }
        if (vk == Keys.Escape) { HideNav(); return true; }
        char c = Native.KeyChar((uint)vk, shift);
        bool letter = char.IsLetterOrDigit(c) || c == '_';
        if (!all && !letter && vk is not (Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Return or Keys.Tab or Keys.Back or Keys.Space))
        {
            HideNav();
            return false;
        }
        // Process keys in order, including selection after a filter change, outside the hook.
        _nav.BeginInvoke(() =>
        {
            if (_queryMenu != menu || !_nav.Visible) return;
            if (all && menu.Picker?.Fields is { } fields)
            {
                if (menu.Selected.Count == fields.Length) menu.Selected.Clear();
                else menu.Selected.UnionWith(Enumerable.Range(0, fields.Length));
                RefreshQueryMenu(menu, _nav.Selected?.Candidate.Index ?? 0);
                return;
            }
            switch (vk)
            {
                case Keys.Up: _nav.MoveSelection(-1); break;
                case Keys.Down: _nav.MoveSelection(1); break;
                case Keys.PageUp: _nav.MoveSelection(-8); break;
                case Keys.PageDown: _nav.MoveSelection(8); break;
                case Keys.Return or Keys.Tab when menu.Picker != null: SubmitQueryAction(menu, menu.Picker); break;
                case Keys.Space or Keys.Return or Keys.Tab:
                    if (_nav.Selected is { } row && (vk != Keys.Space || menu.Picker != null)) QueryMenuClick(row);
                    break;
                case Keys.Back:
                    if (menu.Filter.Length > 0) menu.Filter = menu.Filter[..^1];
                    RefreshQueryMenu(menu);
                    break;
                default:
                    if (letter) { menu.Filter += c; RefreshQueryMenu(menu); }
                    break;
            }
        });
        return true;
    }

    internal static void QueryMenuTests(Action<bool, string> check)
    {
        QueryIntegrationTests(check);
        var menu = SampleQueryMenu();
        check(menu.Selection().SequenceEqual(new[] { "Код", "Наименование" }), "Консоль: порядок отмеченных полей");
        menu.Toggle(1);
        check(menu.Rows()[1].Text == "[ ] Код" && menu.Selection().SequenceEqual(new[] { "Наименование" }),
            "Консоль: снятие отметки поля");
    }

    private static QueryMenu SampleQueryMenu()
    {
        var menu = new QueryMenu(new(), (_, _) => { })
        {
            Picker = new("Выбрать поля", "", Fields: new[] { "Ссылка", "Код", "Наименование", "Артикул", "ПометкаУдаления" })
        };
        menu.Toggle(2);
        menu.Toggle(1);
        return menu;
    }

    internal static (List<NavItem> Rows, string Footer) QueryPreview()
    {
        var menu = SampleQueryMenu();
        return (menu.Rows(), menu.Footer);
    }
}
