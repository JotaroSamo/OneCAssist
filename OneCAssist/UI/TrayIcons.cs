using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace OneCAssist.UI;

internal enum TrayState { Active, Idle, Disabled }

/// <summary>Draws the tray / app icon at runtime: no binary assets in the repo.</summary>
internal static class TrayIcons
{
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    public static Icon Create(TrayState state, int size = 32)
    {
        Color back = state switch
        {
            TrayState.Active => Color.FromArgb(0, 122, 204),   // blue: Configurator in focus, hints on
            TrayState.Idle => Color.FromArgb(96, 125, 139),     // slate: running, waiting for Configurator
            _ => Color.FromArgb(150, 150, 150),                 // gray: paused
        };
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using var path = RoundRect(new RectangleF(1, 1, size - 2, size - 2), size / 5f);
            using (var b = new SolidBrush(back)) g.FillPath(b, path);
            using var f = new Font("Segoe UI", size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("1С", f, Brushes.White, new RectangleF(0, -size * 0.06f, size, size), sf);
            // little "suggestion" bar at the bottom
            using var bar = new SolidBrush(state == TrayState.Active ? Color.FromArgb(255, 214, 10) : Color.FromArgb(200, 255, 255, 255));
            g.FillRectangle(bar, size * 0.22f, size * 0.76f, size * 0.56f, size * 0.09f);
            if (state == TrayState.Disabled)
                using (var pen = new Pen(Color.FromArgb(220, 200, 40, 40), size / 10f)) g.DrawLine(pen, size * 0.15f, size * 0.85f, size * 0.85f, size * 0.15f);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }

    private static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
