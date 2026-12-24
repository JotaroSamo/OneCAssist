using System;
using System.Drawing;
using System.Windows.Forms;

namespace OneCAssist.UI;

/// <summary>The guessed next statement to the right of the caret on an empty line. Click-through, never takes focus.</summary>
internal sealed class GhostForm : NoActivateForm
{
    private string _code = "", _note = "";
    private int _codeWidth;
    private const TextFormatFlags Flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    internal GhostForm() => Opacity = 0.94;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 | 0x20; // layered and click-through
            cp.ClassStyle &= ~0x20000;
            return cp;
        }
    }

    internal void Set(string code, double probability)
    {
        _code = code;
        _note = $"Tab · {probability * 100:0} %";
    }

    internal Size Measure(int lineHeight)
    {
        if (Fonts == null) return Size.Empty;
        _codeWidth = TextRenderer.MeasureText(_code, Fonts.Ui, Size.Empty, Flags).Width;
        int note = TextRenderer.MeasureText(_note, Fonts.UiSmall, Size.Empty, Flags).Width;
        return new Size(_codeWidth + note + S(26), Math.Max(lineHeight, Fonts.Ui.Height));
    }

    internal bool ShowAt(Rectangle caret, string code, double probability)
    {
        Set(code, probability);
        var size = Measure(caret.Height);
        var area = Screen.FromRectangle(caret).WorkingArea;
        var bounds = new Rectangle(caret.Right + S(6), caret.Top - (size.Height - caret.Height) / 2, size.Width, size.Height);
        if (size.IsEmpty) return false;
        if (bounds.Right > area.Right)
        {
            bounds.Width = area.Right - bounds.Left; // a long line is cut by an ellipsis
            if (bounds.Width < S(160)) return false;
        }
        Bounds = bounds;
        if (!Visible) Show();
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, ClientSize);
    public override void Render(Graphics g, Size size)
    {
        g.Clear(Theme.DocBack);
        if (Fonts == null) return;
        int note = TextRenderer.MeasureText(_note, Fonts.UiSmall, Size.Empty, Flags).Width;
        int right = size.Width - S(8) - note;
        TextRenderer.DrawText(g, _code, Fonts.Ui, new Rectangle(S(6), 0, Math.Min(_codeWidth + 2, right - S(12)), size.Height), Theme.DocText, Flags | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _note, Fonts.UiSmall, new Rectangle(right, 0, note + 2, size.Height), Theme.DocMuted, Flags);
    }
}
