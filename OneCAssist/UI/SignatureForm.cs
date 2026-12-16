using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

/// <summary>Parameter info above the current line while typing call arguments (Rider's Ctrl+P).</summary>
internal sealed class SignatureForm : NoActivateForm
{
    private int Pad => S(9);
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    private SignatureInfo? _sig;

    protected override Color BackgroundColor => Theme.DocBack;
    private int MaxWidth => (int)(62 * (Fonts?.Size ?? 10));

    public SignatureInfo? Current => _sig;

    public void ShowAbove(Rectangle caret, SignatureInfo sig)
    {
        _sig = sig;
        var size = Measure();
        var screen = Screen.FromPoint(caret.Location).WorkingArea;
        int x = Math.Clamp(caret.Left - 40, screen.Left, Math.Max(screen.Left, screen.Right - size.Width));
        int y = caret.Top - size.Height - 4;
        if (y < screen.Top) y = caret.Bottom + 4;
        Bounds = new Rectangle(new Point(x, y), size);
        if (!Visible) Show();
        Invalidate();
    }

    public void SetForPreview(SignatureInfo sig) { _sig = sig; Size = Measure(); }

    private Size Measure()
    {
        // find the natural width of the signature line, capped
        int natural = RichTextWidth() + 2 * Pad + 4;
        int w = Math.Clamp(natural, S(220), MaxWidth);
        int h = LayoutContent(null, w);
        return new Size(w, h);
    }

    private int RichTextWidth()
    {
        if (_sig == null || Fonts == null) return 0;
        int w = 0;
        foreach (var r in RichText.Signature(_sig.Sig, Theme, Fonts, _sig.Active))
            w += TextRenderer.MeasureText(r.Text, r.Font, new Size(9999, 99), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        return w;
    }

    public override void Render(Graphics g, Size size)
    {
        using (var bg = new SolidBrush(Theme.DocBack)) g.FillRectangle(bg, 0, 0, size.Width, size.Height);
        LayoutContent(g, size.Width);
    }

    private int LayoutContent(Graphics? g, int width)
    {
        if (_sig == null || Fonts == null) return 0;
        var f = Fonts;
        int inner = width - 2 * Pad;
        int y = Pad;
        y += RichText.Layout(g, RichText.Signature(_sig.Sig, Theme, f, _sig.Active), new Rectangle(Pad, y, inner, 999));

        string? sub = _sig.ActiveDoc;
        if (sub == null && _sig.Sig.Params != null && _sig.Active < _sig.Sig.Params.Count)
        {
            var p = _sig.Sig.Params[_sig.Active];
            sub = p.Optional ? "необязательный параметр" : null;
        }
        string text = sub != null ? sub : _sig.Description;
        if (text.Length > 0)
        {
            y += 5;
            int h = RichText.Paragraph(g, text, f.UiSmall, Theme.DocMuted, new Rectangle(Pad, y, inner, 999));
            y += h;
        }
        return y + Pad;
    }
}
