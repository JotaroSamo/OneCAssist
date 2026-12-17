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
        var screen = Screen.FromPoint(anchor.Location).WorkingArea;
        int gap = S(6);
        int right = screen.Right - anchor.Right - gap, left = anchor.Left - screen.Left - gap;
        int w = Math.Min(PanelWidth, Math.Max(left, right));
        int x, top, h;
        if (w >= S(240))
        {
            x = right >= w ? anchor.Right + gap : anchor.Left - gap - w;
            h = Math.Min(Measure(w), Math.Min(MaxHeight, screen.Height));
            top = Math.Clamp(anchor.Top, screen.Top, screen.Bottom - h);
        }
        else
        {
            // A wide search result can leave no space on either side.
            int below = screen.Bottom - anchor.Bottom - gap, above = anchor.Top - screen.Top - gap;
            if (Math.Max(above, below) < S(96)) { Hide(); return; }
            w = Math.Min(PanelWidth, screen.Width);
            h = Math.Min(Measure(w), Math.Min(MaxHeight, Math.Max(above, below)));
            x = Math.Clamp(anchor.Left, screen.Left, screen.Right - w);
            top = below >= h ? anchor.Bottom + gap : anchor.Top - h - gap;
        }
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
        y += RichText.Layout(g, runs, new Rectangle(Pad, y, inner, 999)) + S(5);

        if (_doc.Subtitle.Length > 0)
            y += DrawWrapped(g, _doc.Subtitle, f.UiSmall, PopupForm.Blend(t.DocMuted, t.DocText, 0.7), y, inner) + S(5);

        if (_doc.Body.Length > 0 || _doc.Params.Count > 0 || !string.IsNullOrEmpty(_doc.Code))
        {
            y += S(5);
            if (g != null)
            {
                using var body = new SolidBrush(PopupForm.Blend(t.CodeBack, t.DocBack, 0.4));
                g.FillRectangle(body, 0, y, size.Width, size.Height - y);
                using var pen = new Pen(PopupForm.Blend(t.Border, t.DocBack, 0.65));
                g.DrawLine(pen, 0, y, size.Width, y);
            }
            y += S(10);
        }

        if (_doc.Body.Length > 0)
            y += DrawWrapped(g, _doc.Body, f.Ui, t.DocText, y, inner) + 8;

        if (_doc.Params.Count > 0)
        {
            y += DrawWrapped(g, "Параметры", f.UiBold, t.DocTitle, y, inner) + S(5);
            foreach (var (name, doc) in _doc.Params)
            {
                var pr = new List<Run> { new(name, f.CodeBold, t.Variable) };
                if (doc.Length > 0) { pr.Add(new Run(" — ", f.Ui, t.DocMuted)); pr.Add(new Run(doc, f.Ui, t.DocText)); }
                y += RichText.Layout(g, pr, new Rectangle(Pad, y, inner, 999)) + S(5);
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
