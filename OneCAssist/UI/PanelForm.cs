using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

/// <summary>What the side panel shows. Null Problems: the module is too long for the background check.</summary>
internal sealed record PanelData(DocumentId Document, IReadOnlyList<PanelMethod> Methods, IReadOnlyList<PanelProblem>? Problems);

/// <summary>
/// Side panel next to the Configurator: tabs "Структура" and "Проблемы", or a narrow strip when collapsed.
/// Never takes the focus: letters for the search field come from the keyboard hook. UI thread only.
/// </summary>
internal sealed class PanelForm : NoActivateForm
{
    private const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
        TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
    private const TextFormatFlags Plain = One & ~TextFormatFlags.EndEllipsis;
    private static readonly Size Wide = new(9999, 99);
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    private enum Hit { Structure, Problems, Toggle, Search, Group, Method, Problem, Fix }
    private sealed record Zone(Hit Kind, Rectangle Bounds, int Index = 0, string Key = "", object? Item = null);
    private sealed record Row(Hit Kind, int Top, int Height, int Index, string Key = "");

    private PanelData? _data;
    private readonly HashSet<string> _folded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Row> _rows = new();
    private readonly List<Zone> _zones = new(); // of the last drawing, in window coordinates
    private int _current = -1;   // method with the caret
    private int _selected = -1;  // method chosen with the arrows while searching
    private int _scroll, _content;
    private Zone? _hover, _pressed;
    private string _filter = "";
    private bool _searching, _collapsed, _problemsTab;

    public event Action<PanelMethod>? MethodClicked;
    public event Action<PanelProblem>? ProblemClicked, FixClicked;
    public event Action? ToggleClicked, SearchClicked;
    public event Action<bool>? TabClicked; // true: problems

    /// <summary>Beside the window, not above everything; PanelDock keeps the Z order.</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle &= ~Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    private int P(int px) => Math.Max(1, (int)Math.Round(px * UiScale * DeviceDpi / 96f));
    public int WantedWidth => _collapsed ? P(45) : P(352);
    public PanelData? Data => _data;
    public string Filter => _filter;

    public void Configure(bool collapsed, bool problemsTab)
    {
        if (_collapsed == collapsed && _problemsTab == problemsTab) return;
        if (_problemsTab != problemsTab) _scroll = 0;
        _collapsed = collapsed;
        _problemsTab = problemsTab;
        Rebuild();
    }

    public override void ApplyStyle(Theme theme, UiFonts fonts)
    {
        base.ApplyStyle(theme, fonts);
        Rebuild();
    }

    public void SetData(PanelData? data, int caretLine)
    {
        if (data?.Document != _data?.Document) { _scroll = 0; _folded.Clear(); }
        _data = data;
        _current = -1;
        Rebuild();
        SetCaret(caretLine);
    }

    public void SetCaret(int line)
    {
        int at = _data == null || line < 0 ? -1 : PanelModel.MethodAt(_data.Methods, line);
        if (at == _current) return;
        _current = at;
        if (!_searching && !_problemsTab && !_collapsed) Reveal(at);
        Invalidate();
    }

    public void SetSearch(bool searching, string filter)
    {
        _searching = searching;
        if (_filter != filter) _scroll = 0;
        _filter = filter;
        _selected = -1;
        Rebuild();
        if (searching) _selected = filter.Length == 0 && _rows.Any(r => r.Kind == Hit.Method && r.Index == _current) ? _current
            : _rows.FirstOrDefault(r => r.Kind == Hit.Method)?.Index ?? -1;
        Reveal(_selected);
        Invalidate();
    }

    public void MoveSelection(int delta)
    {
        var methods = _rows.Where(r => r.Kind == Hit.Method).Select(r => r.Index).ToList();
        if (methods.Count == 0) return;
        _selected = methods[Math.Clamp(methods.IndexOf(_selected) + delta, 0, methods.Count - 1)];
        Reveal(_selected);
        Invalidate();
    }

    public PanelMethod? Selected => _data != null && _selected >= 0 && _selected < _data.Methods.Count ? _data.Methods[_selected] : null;

    // ------------------------------------------------------------------ layout

    private int HeadHeight => P(42);
    private int FootHeight => P(36);
    private int ListTop => HeadHeight + P(_problemsTab ? 40 : 48);
    private int ViewHeight => Math.Max(1, ClientSize.Height - ListTop - FootHeight);

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Rebuild();
    }

    private void Rebuild()
    {
        _rows.Clear();
        _hover = null;
        int y = 0;
        if (_data != null && Fonts != null && !_collapsed)
        {
            if (_problemsTab)
            {
                for (int i = 0; i < (_data.Problems?.Count ?? 0); i++)
                {
                    var p = _data.Problems![i].Problem;
                    int h = P(10) + MessageHeight(p.Message) + P(5) + Fonts.UiSmall.Height + (p.Fix != null ? P(7) + P(28) : 0) + P(10);
                    _rows.Add(new Row(Hit.Problem, y, h, i));
                    y += h + P(4);
                }
            }
            else
            {
                string? region = null;
                bool grouped = _data.Methods.Any(m => m.Region.Length > 0);
                for (int i = 0; i < _data.Methods.Count; i++)
                {
                    var m = _data.Methods[i];
                    if (_filter.Length > 0 && !m.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (grouped && m.Region != region)
                    {
                        region = m.Region;
                        int g = P(12) + Fonts.UiSmall.Height + P(5);
                        _rows.Add(new Row(Hit.Group, y, g, i, region));
                        y += g;
                    }
                    if (_filter.Length == 0 && grouped && _folded.Contains(m.Region)) continue;
                    int h = P(7) + Fonts.Ui.Height + (HasMarks(m) ? P(4) + P(18) : 0) + P(7);
                    _rows.Add(new Row(Hit.Method, y, h, i));
                    y += h + P(2);
                }
            }
        }
        _content = y;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _content - ViewHeight));
        Invalidate();
    }

    private static bool HasMarks(PanelMethod m) => m.Client || m.Server || m.Export;

    private int MessageWidth => Math.Max(P(60), ClientSize.Width - 2 * P(8) - 2 * P(10) - P(26));

    private int MessageHeight(string text) =>
        SmoothText.MeasureText(text, Fonts!.Ui, new Size(MessageWidth, 9999), Wrap).Height;

    private void Reveal(int method)
    {
        var row = _rows.FirstOrDefault(r => r.Kind == Hit.Method && r.Index == method);
        if (row == null) return;
        if (row.Top < _scroll) _scroll = Math.Max(0, row.Top - P(32));
        else if (row.Top + row.Height > _scroll + ViewHeight) _scroll = row.Top + row.Height - ViewHeight;
    }

    // ------------------------------------------------------------------ drawing

    private bool Dark => PopupForm.Luma(Theme.Back) < 0.5;
    private Color ClientColor => Dark ? Color.FromArgb(0x7F, 0xB7, 0xFF) : Color.FromArgb(0x17, 0x46, 0xB0);
    private Color ServerColor => Dark ? Color.FromArgb(0xE9, 0xB3, 0x84) : Color.FromArgb(0x8A, 0x42, 0x00);
    private Color ErrorColor => Dark ? Color.FromArgb(0xFF, 0x8A, 0x8A) : Color.FromArgb(0xC2, 0x2B, 0x2B);
    private Color WarningColor => Dark ? Color.FromArgb(0xF0, 0xC0, 0x60) : Color.FromArgb(0x8A, 0x5B, 0x00);
    private Color HintColor => Dark ? Color.FromArgb(0x8D, 0xC4, 0xF0) : Color.FromArgb(0x1F, 0x62, 0x99);

    public override void Render(Graphics g, Size size)
    {
        if (Fonts == null) return;
        _zones.Clear();
        Fill(g, Theme.Back, new Rectangle(Point.Empty, size));
        if (_collapsed) RenderStrip(g);
        else
        {
            var view = new Rectangle(0, ListTop, size.Width, ViewHeight);
            var state = g.Save(); // the text is drawn last: without a clip a half-scrolled row would cover the header
            g.IntersectClip(view);
            RenderRows(g, view);
            g.Restore(state);
            RenderHead(g, size);
            RenderFoot(g, size);
        }
        Fill(g, Theme.Border, new Rectangle(0, 0, 1, size.Height));
    }

    private void RenderStrip(Graphics g)
    {
        int s = P(44);
        void Item(int n, Hit kind, Action<Graphics, Rectangle, Color> icon)
        {
            var r = new Rectangle(1, n * s, s, s);
            if (_hover?.Kind == kind) Fill(g, Theme.DocBack, r);
            icon(g, Center(r, P(16)), Theme.Muted);
            _zones.Add(new Zone(kind, r));
        }
        Item(0, Hit.Toggle, (gr, r, c) => Chevrons(gr, r, c, false));
        Item(1, Hit.Structure, ListIcon);
        Item(2, Hit.Problems, Triangle);
        if (_data?.Problems is { Count: > 0 } p) Badge(g, new Point(P(45) - BadgeWidth(p.Count) - P(2), 2 * s + P(2)), p.Count);
    }

    private void RenderHead(Graphics g, Size size)
    {
        int h = HeadHeight;
        Fill(g, Theme.DocBack, new Rectangle(0, 0, size.Width, h));
        Fill(g, Theme.Border, new Rectangle(0, h - 1, size.Width, 1));
        int x = P(8);
        void Tab(Hit kind, string name, bool on, Action<Graphics, Rectangle, Color> icon, int count)
        {
            var font = on ? Fonts!.UiBold : Fonts!.Ui;
            int text = SmoothText.MeasureText(name, font, Wide, Plain).Width;
            int w = P(10) + P(16) + P(7) + text + (count > 0 ? P(7) + BadgeWidth(count) : 0) + P(10);
            var r = new Rectangle(x, 0, w, h);
            var color = on || _hover?.Kind == kind ? Theme.Text : Theme.Muted;
            icon(g, new Rectangle(x + P(10), (h - P(16)) / 2, P(16), P(16)), color);
            SmoothText.DrawText(g, name, font, new Rectangle(x + P(33), 0, text + P(4), h), color, One);
            if (count > 0) Badge(g, new Point(x + P(33) + text + P(7), (h - P(18)) / 2), count);
            if (on) Fill(g, Theme.Match, new Rectangle(x, h - P(2), w, P(2)));
            _zones.Add(new Zone(kind, r));
            x += w;
        }
        Tab(Hit.Structure, "Структура", !_problemsTab, ListIcon, 0);
        Tab(Hit.Problems, "Проблемы", _problemsTab, Triangle, _data?.Problems?.Count ?? 0);
        var t = new Rectangle(size.Width - P(40), (h - P(32)) / 2, P(32), P(32));
        if (_hover?.Kind == Hit.Toggle) Round(g, Theme.CodeBack, t, P(6));
        Chevrons(g, Center(t, P(16)), Theme.Muted, true);
        _zones.Add(new Zone(Hit.Toggle, t));

        if (_problemsTab) RenderCounts(g, size);
        else RenderSearch(g, size);
    }

    private void RenderSearch(Graphics g, Size size)
    {
        Fill(g, Theme.Back, new Rectangle(0, HeadHeight, size.Width, ListTop - HeadHeight));
        var box = new Rectangle(P(12), HeadHeight + P(8), size.Width - P(24), P(32));
        Round(g, _searching ? Theme.Match : Theme.Border, box, P(6));
        Round(g, Dark ? Theme.CodeBack : Theme.Back, Rectangle.Inflate(box, -1, -1), P(5));
        Magnifier(g, new Rectangle(box.X + P(10), box.Y + (box.Height - P(16)) / 2, P(16), P(16)), Theme.Muted);
        var text = new Rectangle(box.X + P(34), box.Y, box.Width - P(44), box.Height);
        bool empty = _filter.Length == 0;
        SmoothText.DrawText(g, empty ? "Найти метод" : _filter, Fonts!.Ui, text, empty ? Theme.Muted : Theme.Text, One);
        if (_searching)
        {
            int at = empty ? 0 : SmoothText.MeasureText(_filter, Fonts.Ui, Wide, Plain).Width + 1;
            Fill(g, Theme.Text, new Rectangle(Math.Min(text.Right, text.X + at), box.Y + P(8), P(1), box.Height - P(16)));
        }
        _zones.Add(new Zone(Hit.Search, box));
    }

    private void RenderCounts(Graphics g, Size size)
    {
        Fill(g, Theme.Back, new Rectangle(0, HeadHeight, size.Width, ListTop - HeadHeight));
        if (_data?.Problems is not { Count: > 0 } list) return;
        int x = P(18);
        void Part(Severity s, Color color, string one, string few, string many)
        {
            int n = list.Count(p => p.Problem.Severity == s);
            if (n == 0) return;
            string text = PanelModel.Count(n, one, few, many);
            int w = SmoothText.MeasureText(text, Fonts!.UiSmall, Wide, Plain).Width;
            SmoothText.DrawText(g, text, Fonts.UiSmall, new Rectangle(x, HeadHeight, w + P(4), ListTop - HeadHeight), color, One);
            x += w + P(16);
        }
        Part(Severity.Error, ErrorColor, "ошибка", "ошибки", "ошибок");
        Part(Severity.Warning, WarningColor, "предупреждение", "предупреждения", "предупреждений");
        Part(Severity.Hint, HintColor, "совет", "совета", "советов");
    }

    private void RenderFoot(Graphics g, Size size)
    {
        var r = new Rectangle(0, size.Height - FootHeight, size.Width, FootHeight);
        Fill(g, Theme.Back, r);
        Fill(g, Theme.Border, new Rectangle(0, r.Y, r.Width, 1));
        string text = _problemsTab ? "Щелчок: перейти к строке" : _searching ? "Enter: перейти   Esc: в редактор" : "Щелчок: перейти к методу";
        SmoothText.DrawText(g, text, Fonts!.UiSmall, new Rectangle(P(18), r.Y, r.Width - P(30), r.Height), Theme.Muted, One);
    }

    private void RenderRows(Graphics g, Rectangle view)
    {
        string? note = _data == null ? "Поставьте курсор в модуль"
            : _problemsTab ? _data.Problems == null ? "Модуль длиннее 8000 строк. Проверить его можно командой «Проблемы в модуле»." : _data.Problems.Count == 0 ? "Проблем не найдено" : null
            : _data.Methods.Count == 0 ? "В модуле нет процедур и функций" : _rows.Count == 0 ? "Совпадений нет" : null;
        if (note != null)
        {
            SmoothText.DrawText(g, note, Fonts!.Ui, new Rectangle(P(18), view.Y + P(12), view.Width - P(36), P(120)), Theme.Muted, Wrap);
            return;
        }
        foreach (var row in _rows)
        {
            int y = view.Y + row.Top - _scroll;
            if (y + row.Height <= view.Y || y >= view.Bottom) continue;
            if (row.Kind == Hit.Group) RenderGroup(g, row, y, view);
            else if (row.Kind == Hit.Method) RenderMethod(g, row, y, view);
            else RenderProblem(g, row, y, view);
        }
        if (_content > view.Height)
        {
            int h = Math.Max(P(24), (int)((long)view.Height * view.Height / _content));
            int y = view.Y + (int)((long)(view.Height - h) * _scroll / Math.Max(1, _content - view.Height));
            Round(g, PopupForm.Blend(Theme.Muted, Theme.Back, 0.5), new Rectangle(view.Right - P(6), y, P(4), h), P(2));
        }
    }

    private void Add(Hit kind, Rectangle r, Rectangle view, int index, string key = "", object? item = null)
    {
        r.Intersect(view); // rows under the header or the footer are not clickable
        if (r.Height > 0) _zones.Add(new Zone(kind, r, index, key, item));
    }

    private void RenderGroup(Graphics g, Row row, int y, Rectangle view)
    {
        var r = new Rectangle(0, y, view.Width, row.Height);
        bool hot = _hover is { Kind: Hit.Group } hover && hover.Index == row.Index;
        int cy = y + P(12) + Fonts!.UiSmall.Height / 2;
        var c = hot ? Theme.Text : Theme.Muted;
        int a = P(4), x = P(20);
        bool folded = _filter.Length == 0 && _folded.Contains(row.Key);
        Lines(g, c, folded ? new[] { new Point(x - a / 2, cy - a), new Point(x + a / 2, cy), new Point(x - a / 2, cy + a) }
            : new[] { new Point(x - a, cy - a / 2), new Point(x, cy + a / 2), new Point(x + a, cy - a / 2) });
        SmoothText.DrawText(g, row.Key.Length > 0 ? row.Key : "Вне областей", Fonts.UiSmall,
            new Rectangle(P(34), y + P(12), view.Width - P(48), Fonts.UiSmall.Height), c, One);
        Add(Hit.Group, r, view, row.Index, row.Key);
    }

    private void RenderMethod(Graphics g, Row row, int y, Rectangle view)
    {
        var m = _data!.Methods[row.Index];
        var r = new Rectangle(P(8), y, view.Width - P(16), row.Height);
        bool on = _searching ? row.Index == _selected : row.Index == _current;
        bool hot = _hover is { Kind: Hit.Method } hover && hover.Index == row.Index;
        if (on) Round(g, Theme.SelBack, r, P(6));
        else if (hot) Round(g, PopupForm.Blend(Theme.SelBack, Theme.Back, 0.35), r, P(6));
        var text = on ? Theme.SelText : Theme.Text;
        var muted = on ? Theme.SelText : Theme.Muted;
        string line = (m.Line + 1).ToString();
        int lw = SmoothText.MeasureText(line, Fonts!.UiSmall, Wide, Plain).Width;
        int nh = Fonts.Ui.Height;
        SmoothText.DrawText(g, m.Name, on ? Fonts.UiBold : Fonts.Ui, new Rectangle(r.X + P(10), y + P(7), r.Width - P(28) - lw, nh), text, One);
        SmoothText.DrawText(g, line, Fonts.UiSmall, new Rectangle(r.Right - P(10) - lw, y + P(7), lw + 2, nh), muted, One);
        int x = r.X + P(10), py = y + P(7) + nh + P(4);
        void Pill(string name, Color color)
        {
            int w = SmoothText.MeasureText(name, Fonts.UiSmall, Wide, Plain).Width;
            var box = new Rectangle(x, py, w + P(14), P(18));
            var back = PopupForm.Blend(color, Theme.Back, Dark ? 0.2 : 0.12);
            Round(g, back, box, P(9));
            SmoothText.DrawText(g, name, Fonts.UiSmall, new Rectangle(x + P(7), py, w + 2, box.Height), color, One);
            x = box.Right + P(6);
        }
        if (m.Client) Pill("клиент", ClientColor);
        if (m.Server) Pill("сервер", ServerColor);
        if (m.Export) SmoothText.DrawText(g, "Экспорт", Fonts.UiSmall, new Rectangle(x, py, P(90), P(18)), muted, One);
        Add(Hit.Method, r, view, row.Index, item: m);
    }

    private void RenderProblem(Graphics g, Row row, int y, Rectangle view)
    {
        var (p, method) = _data!.Problems![row.Index];
        var r = new Rectangle(P(8), y, view.Width - P(16), row.Height);
        bool hot = _hover is { Kind: Hit.Problem or Hit.Fix } hover && hover.Index == row.Index;
        if (hot) Round(g, PopupForm.Blend(Theme.SelBack, Theme.Back, 0.35), r, P(6));
        var icon = new Rectangle(r.X + P(10), y + P(10) + (Fonts!.Ui.Height - P(16)) / 2, P(16), P(16));
        if (p.Severity == Severity.Error) CircleMark(g, icon, ErrorColor);
        else if (p.Severity == Severity.Warning) Triangle(g, icon, WarningColor);
        else CircleMark(g, icon, HintColor);
        int x = r.X + P(36), top = y + P(10), mh = MessageHeight(p.Message);
        SmoothText.DrawText(g, p.Message, Fonts.Ui, new Rectangle(x, top, MessageWidth, mh), Theme.Text, Wrap);
        top += mh + P(5);
        SmoothText.DrawText(g, (method.Length > 0 ? method + ", " : "") + $"строка {p.Line + 1}", Fonts.UiSmall,
            new Rectangle(x, top, MessageWidth, Fonts.UiSmall.Height), Theme.Muted, One);
        Add(Hit.Problem, r, view, row.Index, item: _data.Problems[row.Index]);
        if (p.Fix == null) return;
        top += Fonts.UiSmall.Height + P(7);
        int w = Math.Min(MessageWidth, SmoothText.MeasureText(p.Fix.Title, Fonts.Ui, Wide, Plain).Width + P(24));
        var b = new Rectangle(x, top, w, P(28));
        bool press = _hover is { Kind: Hit.Fix } h && h.Index == row.Index;
        Round(g, press ? Theme.SelBack : PopupForm.Blend(Theme.Muted, Theme.Back, 0.22), b, P(6));
        SmoothText.DrawText(g, p.Fix.Title, Fonts.Ui, new Rectangle(b.X + P(12), b.Y, b.Width - P(20), b.Height), press ? Theme.SelText : Theme.Text, One);
        Add(Hit.Fix, b, view, row.Index, item: _data.Problems[row.Index]); // after the row: the last zone wins
    }

    // ------------------------------------------------------------------ small shapes

    private static void Fill(Graphics g, Color c, Rectangle r) { using var b = new SolidBrush(c); g.FillRectangle(b, r); }

    private static Rectangle Center(Rectangle r, int s) => new(r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2, s, s);

    private static void Round(Graphics g, Color c, Rectangle r, int radius)
    {
        int d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
        if (d <= 0) return;
        using var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
        path.CloseFigure();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(c)) g.FillPath(b, path);
        g.SmoothingMode = SmoothingMode.None;
    }

    private void Lines(Graphics g, Color c, params Point[][] lines)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(c, 1.5f * UiScale * DeviceDpi / 96f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        foreach (var l in lines) g.DrawLines(pen, l);
        g.SmoothingMode = SmoothingMode.None;
    }

    // Icons are drawn on a 16 x 16 grid.
    private static Point At(Rectangle r, double x, double y) => new(r.X + (int)Math.Round(x * r.Width / 16), r.Y + (int)Math.Round(y * r.Height / 16));

    private void ListIcon(Graphics g, Rectangle r, Color c) => Lines(g, c,
        new[] { At(r, 2.5, 3.5), At(r, 13.5, 3.5) }, new[] { At(r, 5.5, 8), At(r, 13.5, 8) }, new[] { At(r, 5.5, 12.5), At(r, 13.5, 12.5) });

    private void Triangle(Graphics g, Rectangle r, Color c) => Lines(g, c,
        new[] { At(r, 8, 2), At(r, 14, 13), At(r, 2, 13), At(r, 8, 2) }, new[] { At(r, 8, 6), At(r, 8, 9) }, new[] { At(r, 8, 11), At(r, 8, 11.4) });

    private void CircleMark(Graphics g, Rectangle r, Color c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(c, 1.5f * UiScale * DeviceDpi / 96f)) g.DrawEllipse(pen, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
        Lines(g, c, new[] { At(r, 7.5, 4.5), At(r, 7.5, 8) }, new[] { At(r, 7.5, 10.5), At(r, 7.5, 11) });
    }

    private void Chevrons(Graphics g, Rectangle r, Color c, bool right)
    {
        Point X(double x, double y) => At(r, right ? x : 16 - x, y);
        Lines(g, c, new[] { X(4, 3.5), X(8.5, 8), X(4, 12.5) }, new[] { X(9, 3.5), X(13.5, 8), X(9, 12.5) });
    }

    private void Magnifier(Graphics g, Rectangle r, Color c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(c, 1.5f * UiScale * DeviceDpi / 96f)) g.DrawEllipse(pen, r.X + r.Width * 0.18f, r.Y + r.Height * 0.18f, r.Width * 0.52f, r.Height * 0.52f);
        Lines(g, c, new[] { At(r, 10.2, 10.2), At(r, 13.5, 13.5) });
    }

    private static string BadgeText(int n) => n > 99 ? "99+" : n.ToString();

    private int BadgeWidth(int n) => Math.Max(P(18), SmoothText.MeasureText(BadgeText(n), Fonts!.UiSmall, Wide, Plain).Width + P(10));

    private void Badge(Graphics g, Point at, int n)
    {
        bool errors = _data!.Problems!.Any(p => p.Problem.Severity == Severity.Error);
        var r = new Rectangle(at.X, at.Y, BadgeWidth(n), P(18));
        Round(g, errors ? ErrorColor : WarningColor, r, P(9));
        SmoothText.DrawText(g, BadgeText(n), Fonts!.UiSmall, r, Dark ? Color.FromArgb(0x10, 0x13, 0x1C) : Color.White, One | TextFormatFlags.HorizontalCenter);
    }

    // ------------------------------------------------------------------ mouse

    private Zone? ZoneAt(Point p) => _zones.LastOrDefault(z => z.Bounds.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(ZoneAt(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(null);
    }

    private void SetHover(Zone? zone)
    {
        if (zone?.Kind == _hover?.Kind && zone?.Index == _hover?.Index) return;
        _hover = zone;
        Cursor = zone == null ? Cursors.Default : zone.Kind == Hit.Search ? Cursors.IBeam : Cursors.Hand;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_collapsed) return;
        int to = Math.Clamp(_scroll - e.Delta * P(56) / 120, 0, Math.Max(0, _content - ViewHeight));
        if (to == _scroll) return;
        _scroll = to;
        _hover = null;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _pressed = ZoneAt(e.Location);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || ZoneAt(e.Location) is not { } z) return;
        // The list may have been replaced between the press and the release.
        if (_pressed is not { } pressed || pressed.Kind != z.Kind || pressed.Key != z.Key || !Equals(pressed.Item, z.Item)) return;
        switch (z.Kind)
        {
            case Hit.Structure: TabClicked?.Invoke(false); break;
            case Hit.Problems: TabClicked?.Invoke(true); break;
            case Hit.Toggle: ToggleClicked?.Invoke(); break;
            case Hit.Search: SearchClicked?.Invoke(); break;
            case Hit.Group:
                if (!_folded.Remove(z.Key)) _folded.Add(z.Key);
                Rebuild();
                break;
            case Hit.Method when z.Item is PanelMethod m: MethodClicked?.Invoke(m); break;
            case Hit.Problem when z.Item is PanelProblem p: ProblemClicked?.Invoke(p); break;
            case Hit.Fix when z.Item is PanelProblem p: FixClicked?.Invoke(p); break;
        }
    }
}
