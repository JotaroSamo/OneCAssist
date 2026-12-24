using System;
using System.Runtime.InteropServices;

namespace OneCAssist;

/// <summary>
/// Reports foreground window changes to the thread that created it. No DLL injection (WINEVENT_OUTOFCONTEXT).
/// The 1C list takes the foreground, sometimes only after our own list is already on the screen.
/// </summary>
internal sealed class ForegroundWatch : IDisposable
{
    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);

    private readonly WinEventProc _proc; // keep a reference so the GC does not collect it
    private IntPtr _hook;

    public ForegroundWatch(Action changed)
    {
        _proc = (_, _, _, _, _, _, _) =>
        {
            try { changed(); }
            catch (Exception ex) { Log.Write("смена окна: " + ex.Message); }
        };
        _hook = SetWinEventHook(3, 3, IntPtr.Zero, _proc, 0, 0, 2); // EVENT_SYSTEM_FOREGROUND, skip own process
        if (_hook == IntPtr.Zero) Log.Write("смена окна: событие недоступно");
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
    }
}
