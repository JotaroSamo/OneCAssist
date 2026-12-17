using System;
using System.Drawing;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

// Draw only in unused space after the argument. Never move or cover source text.
internal sealed class ParameterForm : NoActivateForm
{
    private string _label = "";
    private const TextFormatFlags Flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
        TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
    internal ParameterForm() => Opacity = 0.94;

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

    internal static string? Label(SignatureInfo? info, string after)
    {
        if (info?.Sig.Params is not { } args || (uint)info.Active >= args.Count) return null;
        int end = after.AsSpan().IndexOfAny('\r', '\n');
        if (end < 0 && after.Length >= EditorReader.AfterLength) return null;
        var tail = (end < 0 ? after.AsSpan() : after.AsSpan(0, end)).TrimEnd();
        if (!tail.IsEmpty && !tail.SequenceEqual(")") && !tail.SequenceEqual(");")) return null;
        string name = args[info.Active].Text.Split('=', 2)[0].Trim();
        if (name.StartsWith("Знач ", StringComparison.OrdinalIgnoreCase)) name = name[5..].TrimStart();
        if (name.StartsWith("Val ", StringComparison.OrdinalIgnoreCase)) name = name[4..].TrimStart();
        return Metadata.LiveCatalog.Identifier(name) ? name : null;
    }

    internal void ShowAt(Rectangle caret, string name)
    {
        if (Fonts == null) return;
        var size = TextRenderer.MeasureText(name, Fonts.UiSmall, Size.Empty, Flags);
        var bounds = new Rectangle(caret.Right + S(9), caret.Top, size.Width + S(12), caret.Height);
        if (size.Height > caret.Height + 2 || !Screen.FromRectangle(caret).WorkingArea.Contains(bounds))
        {
            Hide();
            return;
        }
        _label = name;
        Bounds = bounds;
        if (!Visible) Show();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, ClientSize);
    public override void Render(Graphics g, Size size)
    {
        g.Clear(Theme.DocBack);
        if (Fonts != null) TextRenderer.DrawText(g, _label, Fonts.UiSmall, new Rectangle(Point.Empty, size), Theme.DocMuted, Flags);
    }
}
