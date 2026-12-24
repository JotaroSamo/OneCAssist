using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

/// <summary>
/// The completion list: kind icons, matched letters highlighted, type on the right, a footer with key hints.
/// Keys come through the keyboard hook; mouse clicks and wheel work directly.
/// </summary>
internal sealed class PopupForm : NoActivateForm
{
    private int Pad => S(4);
    private int MaxVisible => Math.Clamp(Rows, 3, 30);
    public int Rows = 10;            // visible rows (setting)
    public bool ShowFooter = true;   // key hints + position line (setting)
    public string? FooterText;       // replaces the key hints (navigation list: title and filter)
    private const TextFormatFlags One = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    private List<Suggestion> _items = new();
    private int _selected, _top, _stickyWidth;
    private int _rowH, _iconSize, _footerH;
    private readonly Dictionary<string, int> _names = new(), _details = new();
    public bool AcceptOnEnter = true;

    public event Action<Suggestion>? ItemClicked;
    internal bool ToggleOnClick;
    public event Action? SelectionChanged;

    public PopupForm()
    {
        VisibleChanged += (_, _) => { if (!Visible) _stickyWidth = 0; };
    }

    public override void ApplyStyle(Theme theme, UiFonts fonts)
    {
        base.ApplyStyle(theme, fonts);
        _names.Clear();
        _details.Clear();
        int codeH = TextRenderer.MeasureText("Ay", fonts.Code, Size.Empty, TextFormatFlags.NoPadding).Height;
        _rowH = codeH + S(8);
        _iconSize = codeH + 2;
        _footerH = ShowFooter ? TextRenderer.MeasureText("Ay", fonts.UiSmall, Size.Empty, TextFormatFlags.NoPadding).Height + S(13) : 0;
    }

    public Suggestion? Selected => _items.Count > 0 ? _items[_selected] : null;
    public int Count => _items.Count;

    /// <summary>X offset of the item text inside the window (used to align it under the typed word).</summary>
    private int TextX => Pad + S(9) + _iconSize + S(8);

    // Filtering often returns the same names. Bound both font-specific caches.
    private static int MeasureLabel(Dictionary<string, int> cache, string text, Font font)
    {
        if (text.Length == 0) return 0;
        if (cache.TryGetValue(text, out int width)) return width;
        width = TextRenderer.MeasureText(text, font, new Size(9999, 99), One).Width;
        if (cache.Count >= 1024) cache.Clear();
        if (text.Length <= 256) cache[text] = width;
        return width;
    }

    public void ShowAt(Rectangle caret, List<Suggestion> items, int prefixLen, int charWidth)
    {
        SetItems(items);
        var screen = Screen.FromPoint(caret.Location).WorkingArea;
        var size = new Size(Math.Min(Width, screen.Width), Height);
        int x = caret.Left - prefixLen * Math.Max(charWidth, 0) - TextX;
        var loc = new Point(x, caret.Bottom + 3);
        if (loc.Y + size.Height > screen.Bottom) loc.Y = Math.Max(screen.Top, caret.Top - size.Height - 3); // flip above the line
        if (loc.X + size.Width > screen.Right) loc.X = screen.Right - size.Width;
        if (loc.X < screen.Left) loc.X = screen.Left;

        Bounds = new Rectangle(loc, size);
        if (!Visible) Show();
        Invalidate();
        SelectionChanged?.Invoke();
    }

    /// <summary>New items in place (the window keeps its position): filtering the navigation list.</summary>
    public void Replace(List<Suggestion> items)
    {
        var loc = Location;
        SetItems(items, 0);
        var screen = Screen.FromPoint(loc).WorkingArea;
        var size = new Size(Math.Min(Width, screen.Width), Height);
        loc.X = Math.Clamp(loc.X, screen.Left, screen.Right - size.Width);
        loc.Y = Math.Max(screen.Top, Math.Min(loc.Y, screen.Bottom - size.Height));
        Bounds = new Rectangle(loc, size);
        Invalidate();
        SelectionChanged?.Invoke();
    }

    /// <summary>Sets items and computes the size (no showing). Also used by --preview.</summary>
    public void SetItems(List<Suggestion> items, int selected = -1)
    {
        string? keep = Selected?.Candidate.Text;
        _items = items;
        _selected = 0;
        if (selected >= 0 && items.Count > 0) _selected = Math.Min(selected, items.Count - 1);
        else if (keep != null) { int i = items.FindIndex(m => m.Candidate.Text == keep); if (i >= 0) _selected = i; }
        _top = Math.Clamp(_top, 0, Math.Max(0, items.Count - MaxVisible));
        if (_selected < _top) _top = _selected;
        if (_selected >= _top + MaxVisible) _top = _selected - MaxVisible + 1;

        var f = Fonts!;
        int textW = S(120), detailW = 0;
        foreach (var m in items)
        {
            textW = Math.Max(textW, MeasureLabel(_names, m.Candidate.Text, f.CodeBold));
            detailW = Math.Max(detailW, MeasureLabel(_details, m.Candidate.Detail, f.UiSmall));
            if (textW >= S(820)) break;
        }
        int width = TextX + textW + S(28) + Math.Min(detailW, S(240)) + Pad + S(10);
        if (ShowFooter && ToggleOnClick && FooterText != null)
            width = Math.Max(width, MeasureLabel(_details, FooterText, f.UiSmall) + S(104));
        width = Math.Clamp(Math.Max(width, _stickyWidth), S(ShowFooter ? 326 : 200), S(820));
        _stickyWidth = width; // don't shrink while typing: the list must not jump
        int rows = Math.Min(items.Count, MaxVisible);
        Size = new Size(width, Pad + rows * _rowH + Pad + _footerH);
    }

    public void MoveSelection(int delta)
    {
        if (_items.Count == 0) return;
        int n = _selected + delta;
        if (delta == 1 && _selected == _items.Count - 1) n = 0;            // wrap around like Rider
        else if (delta == -1 && _selected == 0) n = _items.Count - 1;
        _selected = Math.Clamp(n, 0, _items.Count - 1);
        if (_selected < _top) _top = _selected;
        if (_selected >= _top + MaxVisible) _top = _selected - MaxVisible + 1;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        int i = _top + (e.Y - Pad) / _rowH;
        if (e.Button != MouseButtons.Left || e.Y < Pad || i < _top || i >= Math.Min(_items.Count, _top + MaxVisible)) return;
        if (i == _selected) { ItemClicked?.Invoke(_items[i]); return; }
        _selected = i;
        Invalidate();
        SelectionChanged?.Invoke();
        if (ToggleOnClick) ItemClicked?.Invoke(_items[i]);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _top = Math.Clamp(_top + (e.Delta > 0 ? -3 : 3), 0, Math.Max(0, _items.Count - MaxVisible));
        _selected = Math.Clamp(_selected, _top, Math.Min(_items.Count - 1, _top + MaxVisible - 1));
        Invalidate();
        SelectionChanged?.Invoke();
    }

    public override void Render(Graphics g, Size size)
    {
        var f = Fonts!;
        var t = Theme;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(t.Back)) g.FillRectangle(bg, 0, 0, size.Width, size.Height);
        var muted = Blend(t.Muted, t.Text, 0.68);
        var selectedMatch = Math.Abs(Luma(t.Match) - Luma(t.SelBack)) < 0.32
            ? Blend(t.SelText, t.Match, 0.8) : Blend(t.Match, t.SelText, 0.76);

        for (int row = 0; row < MaxVisible && _top + row < _items.Count; row++)
        {
            int i = _top + row;
            var m = _items[i];
            var c = m.Candidate;
            var r = new Rectangle(Pad, Pad + row * _rowH, size.Width - 2 * Pad, _rowH);
            bool sel = i == _selected;
            if (sel)
            {
                using var path = RoundRect(r, 5);
                using var b = new SolidBrush(t.SelBack);
                g.FillPath(b, path);
                using var rail = new SolidBrush(selectedMatch);
                g.FillRectangle(rail, r.X + S(2), r.Y + S(5), S(2), r.Height - S(10));
            }

            // kind badge
            var ir = new Rectangle(r.X + S(9), r.Y + (r.Height - _iconSize) / 2, _iconSize, _iconSize);
            var ic = t.IconColor(c.Kind);
            using (var path = RoundRect(ir, 4))
            using (var ib = new SolidBrush(ic)) g.FillPath(ib, path);
            var letterColor = Luma(ic) > 0.6 ? Color.FromArgb(30, 30, 30) : Color.White;
            TextRenderer.DrawText(g, Theme.IconLetter(c.Kind), f.UiBold, ir, letterColor,
                TextFormatFlags.HorizontalCenter | One);

            // name with matched characters highlighted
            int x = r.X + TextX - Pad;
            var textColor = sel ? t.SelText : t.Text;
            var hl = m.Highlight != null ? new HashSet<int>(m.Highlight) : null;
            int pos = 0;
            int right = r.Right - S(10);
            if (c.Detail.Length > 0)
                right -= Math.Min(MeasureLabel(_details, c.Detail, f.UiSmall), r.Width / 3) + S(16);
            while (pos < c.Text.Length)
            {
                bool h = hl?.Contains(pos) == true;
                int end = pos;
                while (end < c.Text.Length && (hl?.Contains(end) == true) == h) end++;
                string run = c.Text[pos..end];
                var font = h ? f.CodeBold : f.Code;
                int w = TextRenderer.MeasureText(g, run, font, new Size(9999, r.Height), One).Width;
                var ink = h ? (sel ? selectedMatch : t.Match) : textColor;
                if (x + w > right || (end < c.Text.Length && x + w + S(14) > right))
                {
                    if (right > x)
                        TextRenderer.DrawText(g, c.Text[pos..], font, new Rectangle(x, r.Y, right - x, r.Height),
                            ink, One | TextFormatFlags.EndEllipsis);
                    x = right;
                    break;
                }
                TextRenderer.DrawText(g, run, font, new Rectangle(x, r.Y, w + 2, r.Height), ink, One);
                x += w;
                pos = end;
            }

            if (c.Detail.Length > 0 && x + S(26) < r.Right)
                TextRenderer.DrawText(g, c.Detail, f.UiSmall, new Rectangle(x + S(16), r.Y, r.Right - x - S(26), r.Height),
                    sel ? Blend(t.SelText, t.SelBack, 0.84) : muted, One | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        }

        if (_items.Count > MaxVisible) // thin scrollbar
        {
            float h = MaxVisible * _rowH, thumb = Math.Max(16, h * MaxVisible / _items.Count);
            float y = Pad + (h - thumb) * _top / Math.Max(1, _items.Count - MaxVisible);
            using var path = RoundRect(new Rectangle(size.Width - 6, (int)y, 3, (int)thumb), 1);
            using var sb = new SolidBrush(Color.FromArgb(120, t.Muted));
            g.FillPath(sb, path);
        }

        // footer: key hints + position
        if (!ShowFooter) return;
        int fy = size.Height - _footerH;
        using (var fill = new SolidBrush(Blend(t.Border, t.Back, 0.14))) g.FillRectangle(fill, 0, fy, size.Width, _footerH);
        using (var pen = new Pen(Blend(t.Border, t.Back, 0.6))) g.DrawLine(pen, 0, fy, size.Width, fy);
        string hints = FooterText ?? (AcceptOnEnter ? "Tab/Enter — вставить" : "Tab — вставить") + "  ·  Ctrl+Q — описание";
        var fr = new Rectangle(Pad + 6, fy, size.Width - 2 * Pad - 12, _footerH);
        if (_items.Count > 0)
        {
            string pos = $"{_selected + 1} / {_items.Count}";
            int pw = TextRenderer.MeasureText(pos, f.UiSmall, new Size(999, 99), One).Width;
            TextRenderer.DrawText(g, pos, f.UiSmall, fr, muted, One | TextFormatFlags.Right);
            fr.Width -= pw + 12;
        }
        if (FooterText == null)
        {
            string key = AcceptOnEnter ? "Tab / Enter" : "Tab";
            int total = KeyWidth(key) + KeyWidth("Ctrl+Q") + MeasureLabel(_details, "вставить", f.UiSmall) +
                MeasureLabel(_details, "описание", f.UiSmall) + S(24);
            if (total <= fr.Width)
            {
                DrawKey(key, "вставить");
                DrawKey("Ctrl+Q", "описание");
                return;
            }
        }
        TextRenderer.DrawText(g, hints, f.UiSmall, fr, muted, One | TextFormatFlags.EndEllipsis);

        int KeyWidth(string key) => MeasureLabel(_details, key, f.UiSmall) + S(10);
        void DrawKey(string key, string action)
        {
            var rect = new Rectangle(fr.X, fy + S(5), KeyWidth(key), _footerH - S(10));
            using var path = RoundRect(rect, S(3));
            double borderMix = Math.Abs(Luma(t.Border) - Luma(t.Back)) > 0.55 ? 0.26 : 0.6;
            using var fill = new SolidBrush(Blend(t.Border, t.Back, borderMix));
            g.FillPath(fill, path);
            TextRenderer.DrawText(g, key, f.UiSmall, rect, t.Text, One | TextFormatFlags.HorizontalCenter);
            fr.X = rect.Right + S(6);
            TextRenderer.DrawText(g, action, f.UiSmall, fr, muted, One);
            fr.X += MeasureLabel(_details, action, f.UiSmall) + S(12);
        }
    }

    internal static GraphicsPath RoundRect(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        int d = rad * 2;
        if (d <= 0 || r.Width < d || r.Height < d) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    internal static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    internal static Color Blend(Color a, Color b, double k) =>
        Color.FromArgb((int)(a.R * k + b.R * (1 - k)), (int)(a.G * k + b.G * (1 - k)), (int)(a.B * k + b.B * (1 - k)));
}
