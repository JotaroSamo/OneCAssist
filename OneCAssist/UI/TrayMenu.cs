using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OneCAssist.UI;

/// <summary>
/// The tray menu: grouped submenus drawn in the colors of the current theme. Switches and choices
/// (checkboxes, theme, size) apply at once and keep the menu open; actions (choose folder, exit) close it.
/// Items are updated in place by <see cref="Refresh"/>, so the menu is never rebuilt while it is open.
/// </summary>
internal sealed class TrayMenu : IDisposable
{
    public readonly ContextMenuStrip Strip = new() { ShowCheckMargin = true, ShowImageMargin = false };
    private readonly List<(ToolStripMenuItem item, Func<bool> get)> _checks = new();
    private readonly List<(ToolStripItem item, Func<string> text)> _texts = new();
    private readonly List<ToolStripDropDown> _dropDowns = new();
    private readonly List<(ToolStripItem item, Func<bool> enabled)> _enables = new();
    private long _keepOpenUntil;   // TickCount64: a switch was clicked, the menus stay open
    private Font? _font, _bold;

    public TrayMenu()
    {
        Hook(Strip);
        _font = new Font("Segoe UI", 9.5f);
        _bold = new Font("Segoe UI Semibold", 10f);
        Strip.Font = _font;
    }

    // ------------------------------------------------------------------ building

    public void Header(string title, Func<string> status)
    {
        Strip.Items.Add(new ToolStripMenuItem(title) { Enabled = false, Tag = Kind.Header, Font = _bold });
        var st = new ToolStripMenuItem(status()) { Enabled = false, Tag = Kind.Status };
        Strip.Items.Add(st);
        _texts.Add((st, status));
        Separator(Strip.Items);
    }

    public ToolStripMenuItem Sub(ToolStripItemCollection parent, Func<string> text)
    {
        var item = Sub(parent, text());
        _texts.Add((item, text));
        return item;
    }

    public ToolStripMenuItem Sub(ToolStripItemCollection parent, string text)
    {
        var m = new ToolStripMenuItem(text) { Padding = ItemPadding };
        m.DropDown = new ToolStripDropDownMenu { ShowCheckMargin = true, ShowImageMargin = false, Font = _font };
        Hook(m.DropDown);
        parent.Add(m);
        return m;
    }

    /// <summary>A checkbox: toggles, applies and keeps the menu open.</summary>
    public ToolStripMenuItem Toggle(ToolStripItemCollection parent, string text, Func<bool> get, Action<bool> set, string? keys = null)
    {
        var m = new ToolStripMenuItem(text) { Checked = get(), Padding = ItemPadding, ShortcutKeyDisplayString = keys, ShowShortcutKeys = keys != null };
        KeepOpen(m);
        m.Click += (_, _) => set(!get());
        _checks.Add((m, get));
        parent.Add(m);
        return m;
    }

    /// <summary>One of several choices (theme, size): selects, applies and keeps the menu open.</summary>
    public ToolStripMenuItem Choice(ToolStripItemCollection parent, string text, Func<bool> isSelected, Action select)
    {
        var m = new ToolStripMenuItem(text) { Checked = isSelected(), Padding = ItemPadding, Tag = Kind.Radio };
        KeepOpen(m);
        m.Click += (_, _) => select();
        _checks.Add((m, isSelected));
        parent.Add(m);
        return m;
    }

    /// <summary>An action: runs and closes the menu.</summary>
    public ToolStripMenuItem Action(ToolStripItemCollection parent, string text, Action run, string? keys = null)
    {
        var m = new ToolStripMenuItem(text, null, (_, _) => run()) { Padding = ItemPadding, ShortcutKeyDisplayString = keys, ShowShortcutKeys = keys != null };
        parent.Add(m);
        return m;
    }

    /// <summary>Read-only line (a hint or a status); the text may change.</summary>
    public ToolStripMenuItem Info(ToolStripItemCollection parent, Func<string> text, string? keys = null)
    {
        var m = new ToolStripMenuItem(text()) { Enabled = false, Tag = Kind.Info, Padding = ItemPadding, ShortcutKeyDisplayString = keys, ShowShortcutKeys = keys != null };
        _texts.Add((m, text));
        parent.Add(m);
        return m;
    }

    /// <summary>The item is enabled only while the condition holds (checked on <see cref="Refresh"/>).</summary>
    public T EnabledWhen<T>(T item, Func<bool> enabled) where T : ToolStripItem
    {
        item.Enabled = enabled();
        _enables.Add((item, enabled));
        return item;
    }

    public void Separator(ToolStripItemCollection parent) => parent.Add(new ToolStripSeparator());

    private static readonly Padding ItemPadding = new(2, 3, 2, 3);

    private enum Kind { Header, Status, Info, Radio }

    private void KeepOpen(ToolStripMenuItem m)
    {
        void Mark() => _keepOpenUntil = Environment.TickCount64 + 400;
        m.MouseDown += (_, _) => Mark();
        m.Click += (_, _) => Mark();
    }

    private void Hook(ToolStripDropDown d)
    {
        _dropDowns.Add(d);
        d.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && Environment.TickCount64 < _keepOpenUntil) e.Cancel = true;
        };
        d.Opened += (_, _) => RoundCorners(d.Handle);
    }

    // ------------------------------------------------------------------ state

    /// <summary>Re-reads checkboxes and texts (after a setting changed or the status moved on).</summary>
    public void Refresh()
    {
        foreach (var (item, get) in _checks) item.Checked = get();
        foreach (var (item, text) in _texts) item.Text = text();
        foreach (var (item, en) in _enables) item.Enabled = en();
    }

    public void ApplyTheme(Theme t)
    {
        var r = new TrayRenderer(t);
        foreach (var d in _dropDowns) d.Renderer = r;
        foreach (var d in _dropDowns) d.Invalidate();
    }

    public void Dispose()
    {
        Strip.Dispose();
        _font?.Dispose();
        _bold?.Dispose();
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private static void RoundCorners(IntPtr hwnd)
    {
        if (!NoActivateForm.IsWin11) return;
        int pref = 3; // DWMWCP_ROUNDSMALL
        try { DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int)); } catch { }
    }

    // ------------------------------------------------------------------ drawing

    private sealed class TrayRenderer : ToolStripProfessionalRenderer
    {
        private readonly Theme _t;
        public TrayRenderer(Theme t) { _t = t; RoundedEdges = false; }

        private Color Accent => _t.Match;

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(_t.Back);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(_t.Back);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (NoActivateForm.IsWin11) return; // DWM draws the border with rounded corners
            using var p = new Pen(_t.Border);
            var r = e.AffectedBounds;
            e.Graphics.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using (var bg = new SolidBrush(_t.Back)) e.Graphics.FillRectangle(bg, 0, 0, e.Item.Width, e.Item.Height);
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = PopupForm.RoundRect(r, 4);
            using var b = new SolidBrush(_t.SelBack);
            e.Graphics.FillPath(b, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool header = e.Item.Tag is Kind.Header;
            e.TextColor = header ? _t.Text
                : !e.Item.Enabled ? _t.Muted
                : e.Item.Selected ? _t.SelText : _t.Text;
            if (e.Item.Tag is Kind.Status) e.TextColor = Accent;
            if (e.Item is ToolStripMenuItem { ShortcutKeyDisplayString: { } keys } && e.Text == keys && !e.Item.Selected) e.TextColor = _t.Muted;
            // drawn here: the base renderer paints disabled items in the system gray, ignoring the theme
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.TextColor, e.TextFormat);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var p = new Pen(PopupForm.Blend(_t.Border, _t.Back, 0.7));
            e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int s = Math.Min(e.ImageRectangle.Height, e.ImageRectangle.Width) - 2;
            var r = new Rectangle(e.ImageRectangle.X + (e.ImageRectangle.Width - s) / 2, e.ImageRectangle.Y + (e.ImageRectangle.Height - s) / 2, s, s);
            var fg = PopupForm.Luma(Accent) > 0.6 ? Color.FromArgb(30, 30, 30) : Color.White;
            if (e.Item.Tag is Kind.Radio)
            {
                var dot = Rectangle.Inflate(r, -s / 4, -s / 4);
                using var b = new SolidBrush(Accent);
                g.FillEllipse(b, dot);
                return;
            }
            using (var path = PopupForm.RoundRect(r, 3))
            using (var b = new SolidBrush(Accent)) g.FillPath(b, path);
            using var pen = new Pen(fg, Math.Max(1.5f, s / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[]
            {
                new PointF(r.X + s * 0.24f, r.Y + s * 0.52f),
                new PointF(r.X + s * 0.43f, r.Y + s * 0.70f),
                new PointF(r.X + s * 0.77f, r.Y + s * 0.32f),
            });
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item is { Selected: true } ? _t.SelText : _t.Muted;
            base.OnRenderArrow(e);
        }
    }
}
