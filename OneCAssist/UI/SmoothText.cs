using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OneCAssist.UI;

/// <summary>
/// Draws and measures text with DirectWrite. GDI (TextRenderer) smooths letters only horizontally, which leaves visible
/// steps on Cyrillic at 100 % scale. Same calls as TextRenderer; falls back to it if Direct2D is not available. UI thread only.
/// </summary>
internal static unsafe class SmoothText
{
    [DllImport("d2d1.dll")] private static extern int D2D1CreateFactory(int type, in Guid iid, IntPtr options, out IntPtr factory);
    [DllImport("dwrite.dll")] private static extern int DWriteCreateFactory(int type, in Guid iid, out IntPtr factory);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    [StructLayout(LayoutKind.Sequential)] private struct TargetProperties { public int Type, Format, Alpha; public float DpiX, DpiY; public int Usage, MinLevel; }
    [StructLayout(LayoutKind.Sequential)] private struct ColorF { public float R, G, B, A; }
    [StructLayout(LayoutKind.Sequential)] private struct RectF { public float L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct RectI { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] internal struct PointF2 { public float X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Trimming { public int Granularity; public uint Delimiter, Count; }
    [StructLayout(LayoutKind.Sequential)] private struct TextMetrics
    { public float Left, Top, Width, FullWidth, Height, LayoutWidth, LayoutHeight; public uint Bidi, Lines; }

    private static readonly IntPtr Direct, Write;
    private static IntPtr Target, Brush;
    private static readonly Dictionary<(string, float, bool, bool), (IntPtr Format, IntPtr Ellipsis)> Formats = new();
    private static readonly float PixelsPerPoint;
    private static readonly bool Ready;

    static SmoothText()
    {
        try
        {
            Check(D2D1CreateFactory(0, new Guid("06152247-6f50-465a-9245-118bfd3b6007"), IntPtr.Zero, out var direct));
            Check(DWriteCreateFactory(0, new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out Write));
            Direct = direct;
            PixelsPerPoint = GetDpiForSystem() / 72f;
            CreateTarget();
            Ready = true;
        }
        catch (Exception ex)
        {
            Log.Write("сглаживание текста недоступно, используется GDI: " + ex.Message);
        }
    }

    private static void CreateTarget()
    {
        if (Brush != IntPtr.Zero) Marshal.Release(Brush);
        if (Target != IntPtr.Zero) Marshal.Release(Target);
        Brush = Target = IntPtr.Zero;
        // software: small areas on a GDI surface, and no graphics driver inside this process
        var props = new TargetProperties { Type = 1, Format = 87, Alpha = 3, DpiX = 96, DpiY = 96 };
        IntPtr p;
        Check(((delegate* unmanaged<IntPtr, TargetProperties*, IntPtr*, int>)Slot(Direct, 13))(Direct, &props, &p));
        Target = p;
        var black = new ColorF { A = 1 };
        Check(((delegate* unmanaged<IntPtr, ColorF*, IntPtr, IntPtr*, int>)Slot(Target, 5))(Target, &black, IntPtr.Zero, &p));
        Brush = p;
        // natural symmetric: the only mode with vertical smoothing at small sizes
        Check(((delegate* unmanaged<IntPtr, float, float, float, int, int, IntPtr*, int>)Slot(Write, 9))(Write, 1.8f, 0.6f, 0f, 0, 5, &p));
        ((delegate* unmanaged<IntPtr, IntPtr, void>)Slot(Target, 33))(Target, p);
        ((delegate* unmanaged<IntPtr, int, void>)Slot(Target, 31))(Target, 2); // grayscale: no color fringes on colored text and in screenshots
        Marshal.Release(p); // the target keeps the rendering parameters
    }

    /// <summary>Method number n of a COM interface, not counting IUnknown.</summary>
    private static void* Slot(IntPtr com, int n) => (*(void***)com)[n + 3];
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    public static Size MeasureText(string text, Font font, Size proposed = default, TextFormatFlags flags = TextFormatFlags.Default)
    {
        if (!Ready) return TextRenderer.MeasureText(text, font, proposed, flags);
        if (string.IsNullOrEmpty(text)) return Size.Empty;
        float width = proposed.Width <= 0 ? 1e6f : proposed.Width;
        var m = Measure(text, font, flags, width);
        return new Size((int)Math.Ceiling(m.FullWidth), (int)Math.Ceiling(m.Height - 0.05f));
    }

    /// <summary>Exact width of one line, to put differently styled parts of a word next to each other.</summary>
    public static float WidthOf(string text, Font font) => Ready
        ? Measure(text, font, TextFormatFlags.SingleLine, 1e6f).FullWidth
        : TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;

    private static TextMetrics Measure(string text, Font font, TextFormatFlags flags, float width)
    {
        IntPtr layout = Layout(text, font, flags & ~(TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.Right), width, 1e6f);
        TextMetrics m;
        int hr = ((delegate* unmanaged<IntPtr, TextMetrics*, int>)Slot(layout, 57))(layout, &m);
        Marshal.Release(layout);
        Check(hr);
        return m;
    }

    public static void DrawText(Graphics g, string? text, Font? font, Point at, Color color, TextFormatFlags flags = TextFormatFlags.Default) =>
        DrawText(g, text, font, new RectangleF(at, new SizeF(1e5f, 1e5f)), color, flags & ~(TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.Right));

    public static void DrawText(Graphics g, string? text, Font? font, RectangleF box, Color color, TextFormatFlags flags = TextFormatFlags.Default)
    {
        if (string.IsNullOrEmpty(text) || font == null || box.Width <= 0 || box.Height <= 0) return;
        if (!Ready) { TextRenderer.DrawText(g, text, font, Rectangle.Round(box), color, flags); return; }

        // GetHdc ignores what Graphics knows about scrolling, menu item offsets and clipping
        PointF offset;
        using (var matrix = g.Transform) offset = new PointF(matrix.OffsetX, matrix.OffsetY);
        var visible = RectangleF.Intersect(g.VisibleClipBounds, RectangleF.Inflate(box, 4, 4));
        if (visible.Width <= 0 || visible.Height <= 0) return;
        visible.Offset(offset);
        var area = Rectangle.Ceiling(visible);
        area = Rectangle.FromLTRB((int)Math.Floor(visible.Left), (int)Math.Floor(visible.Top), area.Right, area.Bottom);

        var item = new Item(Layout(text, font, flags, box.Width, box.Height), new PointF2 { X = box.X + offset.X, Y = box.Y + offset.Y }, area, color);
        if (_batch != null && _batch.Graphics == g) _batch.Add(item);
        else Flush(g, new List<Item> { item });
    }

    internal readonly record struct Item(IntPtr Layout, PointF2 At, Rectangle Area, Color Color);
    [ThreadStatic] private static TextBatch? _batch;

    /// <summary>
    /// Text drawn until Dispose goes to the window in one pass: attaching Direct2D to a GDI surface costs far more than
    /// drawing a line. Nothing may be painted over text inside a batch.
    /// </summary>
    internal static TextBatch Batch(Graphics g) => _batch = new TextBatch(g, _batch);

    internal sealed class TextBatch(Graphics g, TextBatch? outer) : IDisposable
    {
        internal readonly Graphics Graphics = g;
        private readonly TextBatch? _outer = outer;
        private readonly List<Item> _items = new();
        internal void Add(in Item item) => _items.Add(item);
        public void Dispose()
        {
            _batch = _outer;
            if (_items.Count > 0) Flush(Graphics, _items);
        }
    }

    private static void Flush(Graphics g, List<Item> items)
    {
        var area = items[0].Area;
        foreach (var item in items) area = Rectangle.Union(area, item.Area);
        try
        {
            try { Paint(g, items, area); }
            catch (Exception ex) // the surface may be lost when the session is locked or switched
            {
                Log.Debug("вывод текста повторён: " + ex.Message);
                CreateTarget();
                Paint(g, items, area);
            }
        }
        catch (Exception ex) // an exception out of OnPaint would turn the window into a red cross for good
        {
            Log.Write("текст не нарисован: " + ex.Message);
        }
        finally
        {
            foreach (var item in items) Marshal.Release(item.Layout);
        }
    }

    private static void Paint(Graphics g, List<Item> items, Rectangle area)
    {
        if (Brush == IntPtr.Zero) CreateTarget();
        IntPtr dc = g.GetHdc();
        try
        {
            var bind = new RectI { L = area.Left, T = area.Top, R = area.Right, B = area.Bottom };
            Check(((delegate* unmanaged<IntPtr, IntPtr, RectI*, int>)Slot(Target, 54))(Target, dc, &bind));
            ((delegate* unmanaged<IntPtr, void>)Slot(Target, 45))(Target); // BeginDraw
            foreach (var item in items)
            {
                var ink = new ColorF { R = item.Color.R / 255f, G = item.Color.G / 255f, B = item.Color.B / 255f, A = item.Color.A / 255f };
                ((delegate* unmanaged<IntPtr, ColorF*, void>)Slot(Brush, 5))(Brush, &ink);
                var clip = new RectF { L = item.Area.Left - area.Left, T = item.Area.Top - area.Top, R = item.Area.Right - area.Left, B = item.Area.Bottom - area.Top };
                ((delegate* unmanaged<IntPtr, RectF*, int, void>)Slot(Target, 42))(Target, &clip, 1);
                var origin = new PointF2 { X = item.At.X - area.Left, Y = item.At.Y - area.Top };
                ((delegate* unmanaged<IntPtr, PointF2, IntPtr, IntPtr, int, void>)Slot(Target, 25))(Target, origin, item.Layout, Brush, 0);
                ((delegate* unmanaged<IntPtr, void>)Slot(Target, 43))(Target);
            }
            Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr, int>)Slot(Target, 46))(Target, IntPtr.Zero, IntPtr.Zero)); // EndDraw
        }
        finally { g.ReleaseHdc(dc); }
    }

    private static IntPtr Layout(string text, Font font, TextFormatFlags flags, float width, float height)
    {
        var (format, ellipsis) = Format(font);
        IntPtr layout;
        fixed (char* s = text)
            Check(((delegate* unmanaged<IntPtr, char*, uint, IntPtr, float, float, IntPtr*, int>)Slot(Write, 15))(Write, s, (uint)text.Length, format, width, height, &layout));
        Set(layout, 0, (flags & TextFormatFlags.HorizontalCenter) != 0 ? 2 : (flags & TextFormatFlags.Right) != 0 ? 1 : 0);
        Set(layout, 1, (flags & TextFormatFlags.VerticalCenter) != 0 ? 2 : 0);
        Set(layout, 2, (flags & TextFormatFlags.WordBreak) != 0 ? 0 : 1);
        if ((flags & TextFormatFlags.EndEllipsis) != 0)
        {
            var trim = new Trimming { Granularity = 1 };
            ((delegate* unmanaged<IntPtr, Trimming*, IntPtr, int>)Slot(layout, 6))(layout, &trim, ellipsis);
        }
        return layout;
    }

    private static void Set(IntPtr layout, int slot, int value) => ((delegate* unmanaged<IntPtr, int, int>)Slot(layout, slot))(layout, value);

    // A handful of fonts per run: kept until exit.
    private static (IntPtr Format, IntPtr Ellipsis) Format(Font font)
    {
        var key = (font.Name, font.SizeInPoints, font.Bold, font.Italic);
        if (Formats.TryGetValue(key, out var known)) return known;
        // DirectWrite has one family "Segoe UI" with weights, GDI has a separate family for each unusual weight
        const string semibold = " Semibold";
        bool semi = font.Name.EndsWith(semibold, StringComparison.OrdinalIgnoreCase);
        string family = semi ? font.Name[..^semibold.Length] : font.Name;
        IntPtr format, sign;
        fixed (char* name = family)
        fixed (char* locale = "ru-ru")
            Check(((delegate* unmanaged<IntPtr, char*, IntPtr, int, int, int, float, char*, IntPtr*, int>)Slot(Write, 12))(
                Write, name, IntPtr.Zero, font.Bold ? 700 : semi ? 600 : 400, font.Italic ? 2 : 0, 5, font.SizeInPoints * PixelsPerPoint, locale, &format));
        Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(Write, 17))(Write, format, &sign));
        return Formats[key] = (format, sign);
    }
}
