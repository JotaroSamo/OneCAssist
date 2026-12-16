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
    /// <summary>Runs <paramref name="f"/> on a new STA thread and waits for it (at most 5 s).</summary>
    public static T OnSta<T>(Func<T> f)
    {
        T result = default!;
        var t = new Thread(() =>
        {
            try { result = f(); }
            catch (Exception ex) { Log.Write("буфер обмена: " + ex.Message); }
        }) { IsBackground = true, Name = "clipboard" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(5000)) Log.Write("буфер обмена: операция не завершилась за 5 с");
        return result;
    }

    /// <summary>Saved clipboard: Ok = false when it could not be read (then nothing may overwrite it); Data null = it was empty.</summary>
    public sealed record Saved(bool Ok, IDataObject? Data);

    /// <summary>A copy of every format currently on the clipboard.</summary>
    public static Saved Save()
    {
        try
        {
            var d = Clipboard.GetDataObject();
            if (d == null) return new Saved(true, null);
            var formats = d.GetFormats(false);
            if (formats.Length == 0) return new Saved(true, null);
            var copy = new DataObject();
            int n = 0;
            foreach (var f in formats)
            {
                try
                {
                    var v = d.GetData(f, false);
                    if (v != null) { copy.SetData(f, false, v); n++; }
                }
                catch (Exception ex) { Log.Write($"буфер обмена: формат {f} не сохранён: {ex.Message}"); }
            }
            if (n == 0) { Log.Write("буфер обмена: ни один формат не прочитан"); return new Saved(false, null); }
            return new Saved(true, copy);
        }
        catch (Exception ex) { Log.Write("буфер обмена: " + ex.Message); return new Saved(false, null); }
    }

    /// <summary>Text for one paste, marked so it stays out of the clipboard history (Win+V) and the cloud clipboard.</summary>
    public static bool SetText(string text)
    {
        var d = new DataObject();
        d.SetData(DataFormats.UnicodeText, text);
        d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        d.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));   // DWORD 0
        d.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));      // DWORD 0
        return Retry(() => Clipboard.SetDataObject(d, true));
    }

    public static void Restore(Saved saved)
    {
        if (!saved.Ok) return; // never clear what we could not save
        if (!Retry(() => { if (saved.Data == null) Clipboard.Clear(); else Clipboard.SetDataObject(saved.Data, true); }))
            Log.Write("буфер обмена: не удалось вернуть прежнее содержимое");
    }

    /// <summary>Another program may hold the clipboard open for a moment.</summary>
    private static bool Retry(Action a)
    {
        for (int i = 0; i < 8; i++)
        {
            try { a(); return true; }
            catch (ExternalException) { Thread.Sleep(25); }
        }
        return false;
    }
}
