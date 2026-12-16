using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace OneCAssist;

/// <summary>
/// Global low-level mouse hook (WH_MOUSE_LL), observe-only: reports clicks and wheel so the list can close
/// when the user clicks elsewhere in the module or scrolls. Never swallows mouse input.
/// </summary>
internal sealed class MouseHook : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207, WM_MOUSEWHEEL = 0x020A;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int X, Y; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

    private readonly Native.LowLevelKeyboardProc _proc; // same signature as the keyboard proc
    private IntPtr _hook;

    /// <summary>(screen point, isWheel). Called on the UI thread; must be fast.</summary>
    public Action<Point, bool>? Event;

    public MouseHook()
    {
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_MOUSEWHEEL)
            {
                try
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    Event?.Invoke(new Point(m.X, m.Y), msg == WM_MOUSEWHEEL);
                }
                catch (Exception ex) { Log.Write("mouse hook error: " + ex.Message); }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }
}
