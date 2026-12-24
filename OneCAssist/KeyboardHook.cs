using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OneCAssist;

/// <summary>
/// Global low-level keyboard hook (WH_KEYBOARD_LL). No DLL injection: Windows calls us
/// in our own process, on the thread that installed the hook (it must pump messages).
/// The callback must be fast: Windows silently drops the hook after LowLevelHooksTimeout.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    private readonly Native.LowLevelKeyboardProc _proc; // keep a reference so the GC does not collect it
    private IntPtr _hook;

    /// <summary>Called for each physical key-down. Return true to swallow the key.</summary>
    public Func<Keys, bool>? KeyDown;
    public Action<Keys>? ShiftReleased;

    /// <summary>Is the key passed to <see cref="KeyDown"/> now one of the held keys we give back?</summary>
    public bool Replayed { get; private set; }

    public KeyboardHook()
    {
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            bool injected = k.dwExtraInfo == Native.InjectMarker; // only ours: Punto Switcher / AHK input must still update the list
            if (!injected && msg is 0x0101 or 0x0105 && (Keys)k.vkCode is Keys.LShiftKey or Keys.RShiftKey or Keys.ShiftKey)
            {
                try { ShiftReleased?.Invoke((Keys)k.vkCode); }
                catch (Exception ex) { Log.Debug("Отпускание Shift: " + ex.Message); }
            }
            if (!injected && (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN))
            {
                Replayed = k.dwExtraInfo == Native.ReplayMarker;
                try
                {
                    if (KeyDown?.Invoke((Keys)k.vkCode) == true) return (IntPtr)1;
                }
                catch (Exception ex) { Log.Write("hook error: " + ex.Message); }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }
}
