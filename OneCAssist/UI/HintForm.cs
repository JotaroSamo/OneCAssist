using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

/// <summary>One-line problem note above the caret line ("Пропущена «;»  ·  Alt+Enter — поставить «;»").</summary>
internal sealed class HintForm : NoActivateForm
{
    private const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
    private string _text = "", _action = "";
    private CandidateKind _kind = CandidateKind.Error;

    protected override Color BackgroundColor => Theme.DocBack;
    private int Pad => S(7);
    private int IconSize => S(15);
    private int MaxWidth => (int)(95 * (Fonts?.Size ?? 10));

    private Underline? _underline;

    // Let clicks and drags reach the editor underneath the marker.
    private sealed class Underline : NoActivateForm
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x20; // WS_EX_LAYERED | WS_EX_TRANSPARENT
                cp.ClassStyle &= ~0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        internal Underline() => Opacity = 0.90;
        public override void Render(Graphics g, Size size) => g.Clear(BackColor);
        protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, ClientSize);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible) _underline?.Hide();
        base.OnVisibleChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _underline?.Dispose(); _underline = null; }
        base.Dispose(disposing);
    }

    public void ShowAbove(Rectangle caret, CandidateKind kind, string text, string action, Rectangle mark = default)
    {
        Set(kind, text, action);
        var screen = Screen.FromPoint(caret.Location).WorkingArea;
        int x = Math.Clamp(caret.Left - 20, screen.Left, Math.Max(screen.Left, screen.Right - Width));
        int y = caret.Top - Height - 4;
        if (y < screen.Top) y = caret.Bottom + 4;
        Location = new Point(x, y);
        if (!Visible) Show();
        if (mark.Width > 0 && screen.Contains(mark))
        {
            _underline ??= new Underline();
            _underline.BackColor = Theme.IconColor(kind);
            _underline.Bounds = mark;
            if (!_underline.Visible) _underline.Show();
        }
        else _underline?.Hide();
        Invalidate();
    }

    public void SetForPreview(CandidateKind kind, string text, string action) => Set(kind, text, action);

    private void Set(CandidateKind kind, string text, string action)
    {
        _kind = kind; _text = text; _action = action;
        if (Fonts == null) return;
        int w = Pad + IconSize + S(7) + Measure(_text, Fonts.Ui) + (_action.Length > 0 ? S(14) + Measure(_action, Fonts.UiSmall) : 0) + Pad;
        int h = Math.Max(IconSize, Fonts.Ui.Height) + 2 * Pad;
        Size = new Size(Math.Min(w, MaxWidth), h);
    }

    private static int Measure(string s, Font f) => TextRenderer.MeasureText(s, f, new Size(9999, 99), One).Width;

    public override void Render(Graphics g, Size size)
    {
        if (Fonts == null) return;
        using (var bg = new SolidBrush(Theme.DocBack)) g.FillRectangle(bg, 0, 0, size.Width, size.Height);
        int cy = size.Height / 2;
        var color = Theme.IconColor(_kind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var icon = new Rectangle(Pad, cy - IconSize / 2, IconSize, IconSize);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, icon);
        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, Theme.IconLetter(_kind), Fonts.UiBold, icon, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        int x = icon.Right + S(7);
        // the message has priority; the action ("Alt+Enter — …") is cut first
        int textW = Math.Min(Measure(_text, Fonts.Ui), size.Width - x - Pad);
        var tr = new Rectangle(x, 0, Math.Max(0, textW), size.Height);
        TextRenderer.DrawText(g, _text, Fonts.Ui, tr, Theme.DocText, One | TextFormatFlags.VerticalCenter);
        int ax = tr.Right + S(14), aw = size.Width - Pad - ax;
        if (_action.Length > 0 && aw > S(60))
            TextRenderer.DrawText(g, _action, Fonts.UiSmall, new Rectangle(ax, 0, aw, size.Height), Theme.DocMuted, One | TextFormatFlags.VerticalCenter);
    }
}
