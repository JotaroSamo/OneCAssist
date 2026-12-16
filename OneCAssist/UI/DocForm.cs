using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

/// <summary>
/// Quick documentation next to the list (like Rider's Ctrl+Q): coloured signature, kind line,
/// description, parameter list, and the source line where the symbol comes from.
/// </summary>
internal sealed class DocForm : NoActivateForm
{
    private int Pad => S(12);
    private int MaxHeight => S(560);
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    private DocInfo? _doc;

    protected override Color BackgroundColor => Theme.DocBack;

    private int PanelWidth => (int)(44 * (Fonts?.Size ?? 10));

    /// <summary>Shows the doc beside <paramref name="anchor"/> (the list): right if it fits, else left.</summary>
    public void ShowFor(DocInfo? doc, Rectangle anchor)
    {
        if (doc == null || doc.HeaderText.Length == 0 && doc.Body.Length == 0) { Hide(); return; }
        _doc = doc;
        int w = PanelWidth;
        int h = Math.Min(Measure(w), MaxHeight);

        var screen = Screen.FromPoint(anchor.Location).WorkingArea;
        int x = anchor.Right + 6;
        if (x + w > screen.Right) x = anchor.Left - w - 6;
        if (x < screen.Left) x = screen.Left;
        int top = Math.Max(screen.Top, Math.Min(anchor.Top, screen.Bottom - h));
        Bounds = new Rectangle(x, top, w, h);
        if (!Visible) Show();
        Invalidate();
    }

    /// <summary>For --preview: lay out without showing.</summary>
    public void SetForPreview(DocInfo doc) { _doc = doc; Size = new Size(PanelWidth, Math.Min(Measure(PanelWidth), MaxHeight)); }

    private int Measure(int width) => LayoutContent(null, new Size(width, MaxHeight)) + Pad;

    public override void Render(Graphics g, Size size)
    {
        using (var bg = new SolidBrush(Theme.DocBack)) g.FillRectangle(bg, 0, 0, size.Width, size.Height);
        LayoutContent(g, size);
    }

    /// <summary>Draws (g != null) or measures (g == null); returns the content bottom.</summary>
    private int LayoutContent(Graphics? g, Size size)
    {
        if (_doc == null || Fonts == null) return 0;
        var f = Fonts;
        var t = Theme;
        int inner = size.Width - 2 * Pad;
        int y = Pad;

        // header: coloured signature or plain title
        var runs = _doc.Sig != null ? RichText.Signature(_doc.Sig, t, f) : new List<Run> { new(_doc.Title, f.CodeBold, t.DocTitle) };
        y += RichText.Layout(g, runs, new Rectangle(Pad, y, inner, 999)) + 4;

        if (_doc.Subtitle.Length > 0)
            y += DrawWrapped(g, _doc.Subtitle, f.UiSmall, t.DocMuted, y, inner) + 6;

        if (_doc.Body.Length > 0 || _doc.Params.Count > 0 || !string.IsNullOrEmpty(_doc.Code))
        {
            if (g != null) using (var pen = new Pen(PopupForm.Blend(t.Border, t.DocBack, 0.5))) g.DrawLine(pen, Pad, y, size.Width - Pad, y);
            y += 8;
        }

        if (_doc.Body.Length > 0)
            y += DrawWrapped(g, _doc.Body, f.Ui, t.DocText, y, inner) + 8;

        if (_doc.Params.Count > 0)
        {
            y += DrawWrapped(g, "Параметры", f.UiBold, t.DocTitle, y, inner) + 3;
            foreach (var (name, doc) in _doc.Params)
            {
                var pr = new List<Run> { new(name, f.CodeBold, t.Variable) };
                if (doc.Length > 0) { pr.Add(new Run(" — ", f.Ui, t.DocMuted)); pr.Add(new Run(doc, f.Ui, t.DocText)); }
                y += RichText.Layout(g, pr, new Rectangle(Pad + 8, y, inner - 8, 999)) + 3;
            }
            y += 5;
        }

        if (!string.IsNullOrEmpty(_doc.Code))
        {
            int codeH = RichText.Paragraph(null, _doc.Code, f.Code, t.CodeText, new Rectangle(0, 0, inner - 18, 999));
            var box = new Rectangle(Pad, y, inner, codeH + 12);
            if (g != null)
            {
                using (var path = PopupForm.RoundRect(box, 4))
                using (var b = new SolidBrush(t.CodeBack)) g.FillPath(b, path);
                using (var accent = new SolidBrush(t.Match)) g.FillRectangle(accent, box.X, box.Y + 3, 3, box.Height - 6);
                RichText.Paragraph(g, _doc.Code, f.Code, t.CodeText, new Rectangle(box.X + 12, box.Y + 6, inner - 18, codeH));
            }
            y += box.Height + 6;
        }
        return y;
    }

    private int DrawWrapped(Graphics? g, string s, Font font, Color c, int y, int inner)
    {
        return RichText.Paragraph(g, s, font, c, new Rectangle(Pad, y, inner, 999));
    }
}
