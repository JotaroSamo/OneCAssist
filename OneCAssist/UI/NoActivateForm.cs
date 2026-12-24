using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OneCAssist.UI;

/// <summary>
/// Topmost tool window that never takes focus (WS_EX_NOACTIVATE + MA_NOACTIVATE), so the 1C editor keeps
/// the caret and keyboard. On Windows 11 it gets DWM rounded corners, a shadow and a themed border.
/// Painting goes through <see cref="Render"/> so the same code can draw into a bitmap (--preview).
/// </summary>
internal abstract class NoActivateForm : Form
{
    private const int CS_DROPSHADOW = 0x00020000;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34, DWMWCP_ROUNDSMALL = 3;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static readonly bool IsWin11 = Environment.OSVersion.Version.Build >= 22000;
    protected Theme Theme = Theme.All[0];
    protected UiFonts? Fonts;

    /// <summary>Paddings and limits scale with the font size (10 pt = 1.0) so a small font gives a small window.</summary>
    protected float UiScale => (Fonts?.Size ?? 10f) / 10f;
    protected int S(int px) => Math.Max(1, (int)Math.Round(px * UiScale));

    protected NoActivateForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Text = "OneCAssist." + GetType().Name; // never drawn; lets --e2e tell the windows apart
    }

    public virtual void ApplyStyle(Theme theme, UiFonts fonts)
    {
        Theme = theme;
        Fonts = fonts;
        BackColor = BackgroundColor;
        if (IsHandleCreated) ApplyDwm();
        Invalidate();
    }

    protected virtual Color BackgroundColor => Theme.Back;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW;
            if (!IsWin11) cp.ClassStyle |= CS_DROPSHADOW; // Win11: DWM draws the shadow with rounded corners
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwm();
    }

    private void ApplyDwm()
    {
        if (!IsWin11) return;
        int pref = DWMWCP_ROUNDSMALL;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int border = Theme.Border.R | Theme.Border.G << 8 | Theme.Border.B << 16; // COLORREF
        DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, 4);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Render(e.Graphics, ClientSize);
        if (!IsWin11) using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    /// <summary>Draws the whole content (background included).</summary>
    public abstract void Render(Graphics g, Size size);

    /// <summary>Renders into a bitmap with a border, for --preview.</summary>
    public Bitmap Snapshot()
    {
        var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), System.Drawing.Imaging.PixelFormat.Format24bppRgb); // GDI text needs opaque
        using var g = Graphics.FromImage(bmp);
        g.Clear(BackgroundColor);
        Render(g, Size);
        using var pen = new Pen(Theme.Border);
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        return bmp;
    }
}
