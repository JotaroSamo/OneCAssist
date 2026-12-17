using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private readonly ShiftTaps _shiftTaps = new();

    internal sealed class ShiftTaps
    {
        private IntPtr _window;
        private Keys _key;
        private long _start;
        private bool _first;

        internal void Reset() { _first = false; _key = Keys.None; }

        internal void Down(Keys key, IntPtr window, long now)
        {
            if (_key != Keys.None || window != _window || now - _start > 420) Reset();
            if (!_first) _start = now;
            _window = window;
            _key = key;
        }

        internal bool Up(Keys key, IntPtr window, long now)
        {
            if (key != _key || window != _window || window == IntPtr.Zero || now - _start > 420)
            {
                Reset();
                return false;
            }
            _key = Keys.None;
            _first = !_first;
            return !_first;
        }
    }

    private void OnShiftReleased(Keys key)
    {
        if (!_shiftTaps.Up(key, Native.GetForegroundWindow(), Environment.TickCount64) ||
            !_settings.Enabled || !_settings.DoubleShiftSearch || _expanding || _nav.Visible ||
            !EditorReader.IsConfiguratorForeground(out _)) return;
        HideAll();
        QueueCommand(Command.Symbols);
    }

    private readonly record struct Symbol(string Name, string Origin, int Row, string[]? Lines, MdObject? Object,
        string? Kind = null, MdAttribute? Field = null)
    {
        public NavItem Item()
        {
            if (Lines is { } lines)
            {
                int start = Math.Max(0, Row - 1);
                var preview = new DocInfo { Title = $"{Name} · строка {Row + 1}", Subtitle = Origin,
                    Code = string.Join("\n", lines.Skip(start).Take(7).Select(l => l[..Math.Min(l.Length, 180)])) };
                return new NavItem(Row, 0, Name, $"{Origin}:{Row + 1}", CandidateKind.Method, Preview: preview);
            }
            var doc = new DocInfo { Title = Origin + "." + Name, Subtitle = "Дерево конфигурации",
                Body = "Объект доступен в открытом дереве 1С" };
            if (Object is { } obj)
            {
                doc.Subtitle = "Выгрузка конфигурации";
                doc.Body = string.Join("\n", new[] { obj.Synonym, obj.Comment }.Where(s => s.Length > 0));
                doc.Code = string.Join("\n", obj.Attributes.Concat(obj.Dimensions).Concat(obj.Resources)
                    .Select(a => a.Name).Concat(obj.TabularSections.Select(s => s.Name))
                    .Concat(obj.ExportMethods.Select(m => m.Name + "()")).Take(12));
            }
            if (Kind != null)
            {
                doc.Subtitle = Kind + " · " + (Object == null ? "Дерево 1С" : "Выгрузка конфигурации");
                doc.Body = Field == null ? Origin : string.Join("\n", new[] { Field.Synonym, Field.Comment,
                    string.Join(", ", Field.Types) }.Where(s => s.Length > 0));
                doc.Code = null;
            }
            return new NavItem(0, 0, Name, Origin, CandidateKind.Metadata, Preview: doc);
        }
    }

    internal static (List<NavItem> items, string title) SymbolRows(WorkspaceIndex index,
        MetadataIndex? md, LiveCatalog? catalog, string filter, Func<bool> cancelled)
    {
        IEnumerable<Symbol> Symbols()
        {
            foreach (var (file, name, row, lines) in index.Headers(cancelled))
                yield return new(name, file, row, lines, null);
            if (md != null)
                foreach (var obj in md.Config.All)
                {
                    string kind = MetadataIndex.KindTitle(obj.Kind);
                    string path = kind + "." + obj.Name;
                    yield return new(obj.Name, kind, 0, null, obj);
                    foreach (var field in obj.Attributes.Concat(obj.Dimensions).Concat(obj.Resources))
                        yield return new(field.Name, path, 0, null, obj, "Поле", field);
                    foreach (var table in obj.TabularSections)
                    {
                        yield return new(table.Name, path, 0, null, obj, "Табличная часть");
                        foreach (var column in table.Attributes)
                            yield return new(column.Name, path + "." + table.Name, 0, null, obj, "Колонка", column);
                    }
                }
            else if (catalog != null)
            {
                foreach (var (group, name) in catalog.Objects) yield return new(name, group, 0, null, null);
                foreach (var (path, name, kind) in catalog.Children) yield return new(name, path, 0, null, null, kind);
            }
        }

        // Keep only the best matches; an exact name may occur after thousands of prefixes.
        var best = new PriorityQueue<Symbol, (int score, int order)>();
        string? swapped = Translit.IsLatin(filter) ? Translit.SwapLayout(filter.ToLowerInvariant()) : null;
        int count = 0;
        foreach (var symbol in Symbols())
        {
            if (cancelled()) return (new(), "");
            int score = Score(symbol.Name, filter);
            if (score == 0 && swapped is { Length: > 0 }) score = Score(symbol.Name, swapped);
            if (score == 0 && symbol.Origin.Contains(filter, StringComparison.OrdinalIgnoreCase)) score = 1;
            if (score == 0 && filter.Contains('.') && (symbol.Origin + "." + symbol.Name).Contains(filter, StringComparison.OrdinalIgnoreCase)) score = 2;
            if (score == 0) continue;
            best.Enqueue(symbol, (score, -count++));
            if (best.Count > 500) best.Dequeue();
            if (filter.Length == 0 && count > 500) break;
        }
        var rows = new List<NavItem>(best.Count);
        while (best.TryDequeue(out var symbol, out _) && !cancelled()) rows.Add(symbol.Item());
        rows.Reverse();
        return (rows, $"Методы и объекты · {rows.Count}{(count > 500 ? "+" : "")}");

        static int Score(string name, string text) =>
            name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 4 :
            name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 3 :
            name.Contains(text, StringComparison.OrdinalIgnoreCase) ? 2 : 0;
    }
}
