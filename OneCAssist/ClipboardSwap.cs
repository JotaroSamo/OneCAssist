using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OneCAssist;

/// <summary>
/// Puts text on the clipboard for one paste and gives the user's clipboard back afterwards.
/// Runs on its own short-lived STA thread (<see cref="OnSta"/>): a slow clipboard owner (delayed rendering in Excel)
/// must not stall the UI thread, which also runs the keyboard hook.
/// </summary>
internal static class ClipboardSwap
{
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("ole32.dll")] private static extern int OleFlushClipboard();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    internal static uint Stamp => GetClipboardSequenceNumber();
    internal static bool Owns(uint stamp, uint current) => stamp != 0 && stamp == current;
    internal static bool Unchanged(uint stamp) => Owns(stamp, GetClipboardSequenceNumber());

    /// <summary>Runs <paramref name="f"/> on a new STA thread and waits for it.</summary>
    public static T OnSta<T>(Func<T> f, bool readOnly = false)
    {
        T result = default!;
        var t = new Thread(() =>
        {
            try { result = f(); }
            catch (Exception ex) { Log.Write("буфер обмена: " + ex.Message); }
        }) { IsBackground = true, Name = "clipboard" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        // A timed-out writer must never resume after the restoration.
        if (readOnly && !t.Join(5000))
        {
            Log.Write("буфер обмена: чтение не завершилось за 5 с");
            return default!;
        }
        if (!readOnly) t.Join();
        return result;
    }

    /// <summary>Saved clipboard: Ok = false when it could not be read (then nothing may overwrite it); Data null = it was empty.</summary>
    public sealed record Saved(bool Ok, IDataObject? Data, uint Stamp = 0);

    /// <summary>A copy of every format currently on the clipboard.</summary>
    public static Saved Save()
    {
        try
        {
            lock (OwedGate)
            {
                if (_owed is { } owed && Unchanged(owed.stamp)) return new Saved(true, owed.saved.Data, owed.stamp); // still our text there, not the user's
                _owed = null;
            }
            uint stamp = GetClipboardSequenceNumber();
            var d = Clipboard.GetDataObject();
            if (d == null) return new Saved(Unchanged(stamp), null, stamp);
            var formats = d.GetFormats(false);
            if (formats.Length == 0) return new Saved(Unchanged(stamp), null, stamp);
            var copy = new DataObject();
            int n = 0;
            foreach (var f in formats)
            {
                try
                {
                    var v = d.GetData(f, false);
                    if (v == null && f == DataFormats.Bitmap) v = Clipboard.GetImage(); // .NET gives a screenshot only this way
                    if (v != null) { copy.SetData(f, false, v); n++; }
                    else Log.Write($"буфер обмена: формат {f} не прочитан");
                }
                catch (Exception ex) { Log.Write($"буфер обмена: формат {f} не сохранён: {ex.Message}"); }
            }
            if (n != formats.Length) { Log.Write("буфер обмена: не все форматы прочитаны"); return new Saved(false, null); }
            return new Saved(Unchanged(stamp), copy, stamp);
        }
        catch (Exception ex) { Log.Write("буфер обмена: " + ex.Message); return new Saved(false, null); }
    }

    /// <summary>Text for one paste, marked so it stays out of the clipboard history (Win+V) and the cloud clipboard.</summary>
    public static uint SetText(string text, Saved saved)
    {
        var d = new DataObject();
        d.SetData(DataFormats.UnicodeText, text);
        d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        d.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));   // DWORD 0
        d.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));      // DWORD 0
        bool? kept = false;
        if (!Retry(saved.Stamp, () => kept = Put(d, 1000)) || kept == false) return 0;
        uint stamp = GetClipboardSequenceNumber();
        if (kept == true) return stamp;
        Restore(saved, stamp); // our text would vanish with this thread, and the user's data with it
        return 0;
    }

    // The user's data that could not be put back yet (another program holds the clipboard).
    private static (Saved saved, uint stamp)? _owed;
    private static readonly object OwedGate = new();
    private static volatile Thread? _restoring;

    public static void Restore(Saved saved, uint stamp)
    {
        if (!saved.Ok || !Unchanged(stamp)) return; // never clear what we could not save
        lock (OwedGate) _owed = (saved, stamp);
        // Its own thread: the data belongs to it until it is stored for good, and that must not hold the user's keys.
        var t = new Thread(() =>
        {
            try
            {
                bool done = false;
                for (int i = 0; i < 75 && !done && Unchanged(stamp); i++)
                    Retry(stamp, () => { if (saved.Data == null) Clipboard.Clear(); else Put(saved.Data, 15000); done = true; });
                if (!done && Unchanged(stamp)) Log.Write("буфер обмена: не удалось вернуть прежнее содержимое");
            }
            catch (Exception ex) { Log.Write("буфер обмена: " + ex.Message); }
            lock (OwedGate) if (_owed?.stamp == stamp) _owed = null;
        }) { IsBackground = true, Name = "clipboard restore" };
        t.SetApartmentState(ApartmentState.STA);
        _restoring = t;
        t.Start();
        if (!t.Join(700)) Log.Write("буфер обмена занят: вернём прежнее содержимое, как только он освободится");
    }

    /// <summary>Before the program ends: the user's data may still be on its way back.</summary>
    public static void WaitRestored() => _restoring?.Join(16000);

    /// <summary>
    /// Sets the clipboard and leaves the data there after this thread ends. The two steps are retried apart: when only
    /// the second one fails, the clipboard is already ours, and giving up would lose its contents.
    /// False: somebody has copied something newer meanwhile, it stays. Null: the data is there only while this thread lives.
    /// </summary>
    private static bool? Put(IDataObject data, int timeout)
    {
        Clipboard.SetDataObject(data, false, 0, 0);
        long end = Environment.TickCount64 + timeout;
        while (OwnedByThisThread())
        {
            if (OleFlushClipboard() == 0) return GetClipboardOwner() == IntPtr.Zero || OwnedByThisThread();
            if (Environment.TickCount64 > end) { Log.Write("буфер обмена: содержимое не закреплено"); return null; }
            Application.DoEvents(); // other programs may be asking this thread for the data
            Thread.Sleep(20);
        }
        return false;
    }

    private static bool OwnedByThisThread() =>
        GetClipboardOwner() is var owner && owner != IntPtr.Zero && Native.GetWindowThreadProcessId(owner, out _) == GetCurrentThreadId();

    /// <summary>
    /// Waits until programs that watch the clipboard have read the new contents: 1C ignores Ctrl+V while one of them holds it.
    /// </summary>
    public static void Settle()
    {
        for (int i = 0, free = 0; i < 40 && free < 3; i++)
        {
            if (OpenClipboard(IntPtr.Zero)) { CloseClipboard(); free++; } else free = 0;
            Thread.Sleep(4);
        }
    }

    /// <summary>Another program may hold the clipboard open for a moment.</summary>
    private static bool Retry(uint stamp, Action a)
    {
        for (int i = 0; i < 8; i++)
        {
            if (!Unchanged(stamp)) return false;
            try { a(); return true; }
            catch (ExternalException) { Thread.Sleep(25); }
        }
        return false;
    }
}
