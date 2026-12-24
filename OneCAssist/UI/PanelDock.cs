using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace OneCAssist.UI;

/// <summary>
/// Keeps the side panel at the right edge of the Configurator window and makes that window narrower when there is no
/// room beside it. Only documented window calls from outside: nothing is injected into 1C. UI thread only.
/// </summary>
internal sealed class PanelDock
{
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);

    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10, NoOwnerZ = 0x200, Async = 0x4000;
    private const int MinWidth = 640; // a narrower Configurator is unusable: the panel lies over it instead

    private IntPtr _host;
    private Rectangle _seen;        // window rectangle at the last tick
    private bool _seenZoomed;
    private bool _fit;              // the size has to be checked against the screen
    private Size _requested;        // size asked for, until the window takes it
    private long _requestedAt;
    private int _removed;           // width taken from the normal (not maximized) window
    private Size _narrowed;         // size of the normal window after that; another size = the user has resized it
    private bool _shrunkZoomed;
    private bool _overlay;          // the window does not let us resize it, or is too small
    private int _width;

    public IntPtr Host => _host;

    /// <summary>The main window of the Configurator in front (also when its dialog or list is in front), or Zero.</summary>
    public static IntPtr ForegroundHost()
    {
        IntPtr h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero) return h;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (!EditorReader.IsOneCProcess(pid)) return IntPtr.Zero;
        h = GetAncestor(h, 3); // GA_ROOTOWNER
        if (h == IntPtr.Zero || !IsWindowVisible(h)) return IntPtr.Zero;
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        if (sb.ToString() is not { } cls || !cls.StartsWith("V8", StringComparison.Ordinal) || cls == "V8NewLocalFrameBaseWnd") return IntPtr.Zero;
        Native.GetWindowText(h, sb, sb.Capacity);
        string title = sb.ToString();
        return title.Contains("Конфигуратор", StringComparison.OrdinalIgnoreCase) || title.Contains("Designer", StringComparison.OrdinalIgnoreCase)
            ? h : IntPtr.Zero;
    }

    /// <summary>Follows the window. Returns the place for the panel, or Empty when it must be hidden.</summary>
    public (Rectangle Bounds, bool Topmost) Tick(int width, bool dragging)
    {
        var front = ForegroundHost();
        if (_host != IntPtr.Zero && !IsWindow(_host)) Forget();
        if (front != IntPtr.Zero && front != _host) { Release(); _host = front; _fit = true; }
        if (_host == IntPtr.Zero || !IsWindowVisible(_host) || IsIconic(_host) || !GetWindowRect(_host, out var r)) return default;
        if (width != _width) { _width = width; _fit = true; _overlay = false; }

        var rect = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        bool zoomed = IsZoomed(_host);
        if (_requested != Size.Empty)
        {
            if (rect.Size == _requested) _requested = Size.Empty;
            else if (Environment.TickCount64 - _requestedAt > 1500)
            {
                Log.Write("панель: окно Конфигуратора не меняет ширину, панель будет поверх него");
                _requested = Size.Empty;
                _overlay = true; // a late answer changes the size and is noticed below
            }
        }
        else if (rect != _seen || zoomed != _seenZoomed) { _fit = true; _overlay = false; } // moved, resized, maximized or restored
        _seen = rect;
        _seenZoomed = zoomed;

        var frame = Frame(rect);
        var screen = System.Windows.Forms.Screen.FromHandle(_host).WorkingArea;
        if (_fit && !_overlay && _requested == Size.Empty && !dragging)
        {
            _fit = false;
            Fit(rect, frame, screen, zoomed);
        }
        int top = Math.Max(frame.Top, screen.Top), bottom = Math.Min(frame.Bottom, screen.Bottom);
        if (_overlay)
            return front == IntPtr.Zero ? default : (Rectangle.FromLTRB(Math.Min(frame.Right, screen.Right) - width, top, Math.Min(frame.Right, screen.Right), bottom), true);
        return (new Rectangle(frame.Right, top, width, Math.Max(1, bottom - top)), false);
    }

    /// <summary>Change of the window width so that the panel ends at the edge of the screen; only takes back what was taken.</summary>
    internal static int Delta(int frameRight, int screenRight, int width, bool zoomed, int removed)
    {
        int free = screenRight - frameRight - width; // negative: the panel does not fit
        return free < 0 ? free : zoomed ? free : Math.Min(free, removed);
    }

    private void Fit(Rectangle rect, Rectangle frame, Rectangle screen, bool zoomed)
    {
        if (!zoomed && rect.Size != _narrowed) _removed = 0; // the user has chosen another size
        int delta = Delta(frame.Right, screen.Right, _width, zoomed, _removed);
        if (delta == 0) return;
        if (rect.Width + delta < MinWidth)
        {
            _overlay = true;
            Log.Write("панель: окно Конфигуратора узкое, панель будет поверх него");
            return;
        }
        Resize(rect, delta, zoomed);
    }

    private void Resize(Rectangle rect, int delta, bool zoomed)
    {
        var size = new Size(rect.Width + delta, rect.Height);
        if (zoomed) _shrunkZoomed = true;
        else { _removed = Math.Max(0, _removed - delta); _narrowed = size; }
        _requested = size;
        _requestedAt = Environment.TickCount64;
        if (!Post(size)) _requestedAt = 0; // for example, 1C runs as administrator
        Log.Debug($"панель: ширина окна 1С {rect.Width} → {size.Width}{(zoomed ? ", развёрнуто" : "")}");
    }

    /// <summary>
    /// Gives the width back. The user's own size of the window is never changed. A narrowing that a busy window has not
    /// applied yet is cancelled as well: the messages keep their order.
    /// </summary>
    public void Release()
    {
        if (_host != IntPtr.Zero && IsWindow(_host) && GetWindowRect(_host, out var r))
        {
            var rect = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            int original = _narrowed.Width + _removed;
            if (IsIconic(_host)) RestoreNormal(original, 7); // SW_SHOWMINNOACTIVE
            else if (IsZoomed(_host))
            {
                if (_shrunkZoomed) Post(new Size(System.Windows.Forms.Screen.FromHandle(_host).WorkingArea.Right + Border(rect) - rect.Left, rect.Height));
                RestoreNormal(original, 3); // SW_SHOWMAXIMIZED
            }
            else if (_removed > 0 && rect.Height == _narrowed.Height && (rect.Width == _narrowed.Width || rect.Width == original))
                Post(new Size(original, rect.Height));
        }
        Forget();
    }

    /// <summary>The normal size of a minimized or maximized window.</summary>
    private void RestoreNormal(int original, int show)
    {
        if (_removed <= 0) return;
        var p = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(_host, ref p) || p.Normal.R - p.Normal.L != _narrowed.Width) return;
        p.Normal.R = p.Normal.L + original;
        p.Show = show;
        p.Flags |= 4; // WPF_ASYNCWINDOWPLACEMENT
        SetWindowPlacement(_host, ref p);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int Length, Flags, Show; public Point Min, Max; public RECT Normal; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);

    // Asynchronous: a busy Configurator must not stop our thread with the keyboard hook.
    private bool Post(Size size) =>
        SetWindowPos(_host, IntPtr.Zero, 0, 0, size.Width, size.Height, NoMove | NoZOrder | NoActivate | NoOwnerZ | Async);

    // A maximized window sticks out of the screen by its frame on every side.
    private int Border(Rectangle rect) =>
        Math.Clamp(System.Windows.Forms.Screen.FromHandle(_host).WorkingArea.Left - rect.Left, 0, 32);

    private void Forget()
    {
        _host = IntPtr.Zero;
        _seen = default;
        _requested = _narrowed = Size.Empty;
        _removed = _width = 0;
        _shrunkZoomed = _overlay = _fit = false;
    }

    // Without the invisible resize border of Windows 10 and 11.
    private Rectangle Frame(Rectangle rect)
    {
        if (DwmGetWindowAttribute(_host, 9, out var f, 16) != 0 || f.R <= f.L) return rect;
        return Rectangle.FromLTRB(f.L, f.T, f.R, f.B);
    }

    /// <summary>Beside the window: next to it in the Z order, so other programs cover both.</summary>
    public void Place(IntPtr panel, bool topmost)
    {
        const uint keep = NoMove | NoSize | NoActivate | NoOwnerZ;
        if (topmost) { SetWindowPos(panel, new IntPtr(-1), 0, 0, 0, 0, keep); return; }
        SetWindowPos(panel, _host, 0, 0, 0, 0, keep); // below: also leaves the topmost windows
        // Then right above: the frame of a maximized window covers a few pixels of the panel.
        var above = GetWindow(_host, 3); // GW_HWNDPREV
        if (above != IntPtr.Zero && above != panel) SetWindowPos(panel, above, 0, 0, 0, 0, keep);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint command);
}
