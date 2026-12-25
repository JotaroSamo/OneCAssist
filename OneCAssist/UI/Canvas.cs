using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace OneCAssist.UI;

/// <summary>
/// An off-screen picture for windows that contain text. Graphics.FromImage is not suitable: its GetHdc hands out a nearly
/// black surface instead of the picture, so smoothed letters get dark edges on a light background.
/// </summary>
internal sealed class Canvas : IDisposable
{
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important, Colors; }

    private readonly IntPtr _dc, _bitmap, _previous;
    internal Graphics Graphics { get; }

    internal Canvas(Size size)
    {
        var info = new BitmapInfo { Size = 40, Width = Math.Max(1, size.Width), Height = -Math.Max(1, size.Height), Planes = 1, Bits = 32 };
        _dc = CreateCompatibleDC(IntPtr.Zero);
        _bitmap = CreateDIBSection(_dc, ref info, 0, out _, IntPtr.Zero, 0);
        _previous = SelectObject(_dc, _bitmap);
        Graphics = Graphics.FromHdc(_dc);
    }

    /// <summary>A copy of the picture.</summary>
    internal Bitmap ToBitmap()
    {
        Graphics.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);
        using var copy = Image.FromHbitmap(_bitmap);
        return copy.Clone(new Rectangle(Point.Empty, copy.Size), System.Drawing.Imaging.PixelFormat.Format24bppRgb);
    }

    public void Dispose()
    {
        Graphics.Dispose();
        SelectObject(_dc, _previous);
        DeleteObject(_bitmap);
        DeleteDC(_dc);
    }
}
