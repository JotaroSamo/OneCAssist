using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

/// <summary>Fonts for one size setting. Owned by Assistant, shared by all popups.</summary>
internal sealed class UiFonts : IDisposable
{
    public readonly float Size;
    public readonly Font Code, CodeBold, Ui, UiSmall, UiBold;
    public UiFonts(float size)
    {
        Size = size;
        Code = new Font("Consolas", size);
        CodeBold = new Font("Consolas", size, FontStyle.Bold);
        Ui = new Font("Segoe UI", size * 0.92f);
        UiBold = new Font("Segoe UI Semibold", size * 0.92f);
        UiSmall = new Font("Segoe UI", size * 0.78f);
    }
    public void Dispose() { Code.Dispose(); CodeBold.Dispose(); Ui.Dispose(); UiBold.Dispose(); UiSmall.Dispose(); }
}

internal readonly record struct Run(string Text, Font Font, Color Color);

/// <summary>Minimal rich-text layout: runs of differently styled text, wrapped at spaces and commas.</summary>
internal static class RichText
{
    private const TextFormatFlags F = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private static readonly Regex Tokens = new(@"[^ ,]+[ ,]*|[ ,]+");

    /// <summary>Lays out (and draws if g != null) the runs inside bounds; returns the used height.</summary>
    public static int Layout(Graphics? g, IEnumerable<Run> runs, Rectangle bounds)
    {
        int x = bounds.X, y = bounds.Y, lineH = 0;
        foreach (var run in runs)
        {
            foreach (System.Text.RegularExpressions.Match m in Tokens.Matches(run.Text))
            {
                string tok = m.Value;
                var sz = TextRenderer.MeasureText(tok, run.Font, new Size(int.MaxValue, int.MaxValue), F);
                if (x + sz.Width > bounds.Right && x > bounds.X)
                {
                    x = bounds.X; y += lineH; lineH = 0;
                    tok = tok.TrimStart();
                    if (tok.Length == 0) continue;
                    sz = TextRenderer.MeasureText(tok, run.Font, new Size(int.MaxValue, int.MaxValue), F);
                }
                if (g != null) TextRenderer.DrawText(g, tok, run.Font, new Point(x, y), run.Color, F);
                x += sz.Width;
                lineH = Math.Max(lineH, sz.Height);
            }
        }
        return y + lineH - bounds.Y;
    }

    /// <summary>Plain multi-line text wrapped at word boundaries (GDI WordBreak splits Cyrillic words); returns height.</summary>
    public static int Paragraph(Graphics? g, string text, Font font, Color color, Rectangle bounds)
    {
        int y = bounds.Y;
        int empty = TextRenderer.MeasureText("Ay", font, Size.Empty, F).Height;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) { y += empty; continue; }
            y += Layout(g, new[] { new Run(line.Replace("\t", "    "), font, color) }, new Rectangle(bounds.X, y, bounds.Width, bounds.Height));
        }
        return y - bounds.Y;
    }

    /// <summary>Coloured signature: prefix, name, (params with the active one highlighted), → return type.</summary>
    public static List<Run> Signature(SigParts s, Theme t, UiFonts f, int active = -1)
    {
        var runs = new List<Run>();
        if (s.Prefix.Length > 0) runs.Add(new Run(s.Prefix, f.Code, t.DocMuted));
        runs.Add(new Run(s.Name, f.CodeBold, t.Function));
        if (s.Params != null)
        {
            runs.Add(new Run("(", f.Code, t.DocText));
            for (int i = 0; i < s.Params.Count; i++)
            {
                var p = s.Params[i];
                bool isActive = i == active || (active >= s.Params.Count && i == s.Params.Count - 1 && p.Text == "…");
                var color = isActive ? t.Match : p.Optional ? t.DocMuted : t.DocText;
                runs.Add(new Run(p.Optional && !isActive ? $"[{p.Text}]" : p.Text, isActive ? f.CodeBold : f.Code, color));
                if (i < s.Params.Count - 1) runs.Add(new Run(", ", f.Code, t.DocMuted));
            }
            runs.Add(new Run(")", f.Code, t.DocText));
        }
        if (s.Returns.Length > 0)
        {
            runs.Add(new Run(s.Params == null ? " : " : " → ", f.Code, t.DocMuted));
            runs.Add(new Run(s.Returns, f.Code, t.Type));
        }
        return runs;
    }
}
