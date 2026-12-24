using System;
using System.Threading;
using System.Windows.Forms;

namespace OneCAssist;

// The 1C list owns the foreground while it is open, but typed letters still reach the module.
internal sealed partial class Assistant
{
    private ForegroundWatch? _foreground;
    private bool _nativeWanted;   // UI: the user opened the 1C list with Ctrl+Space, leave it alone
    private bool _typedLast;      // UI: the last key typed text (or Backspace)

    private long _nativeClosedAt; // worker: when we last closed the 1C list

    /// <summary>The 1C list is open, or has just been closed and the focus is still on its way back to the editor.</summary>
    private bool NativeListBusy => NativeCompletion.IsPopup(out _, out _, out _) || Environment.TickCount64 - Volatile.Read(ref _nativeClosedAt) < 700;

    private bool ReplacesNative => _settings.Enabled && _settings.PreferOwnListAfterDot && !_nativeWanted;

    /// <summary>UI thread: the 1C list has just taken the foreground, possibly over our own list.</summary>
    private void OnForegroundChanged()
    {
        if (!_settings.Enabled || !NativeCompletion.IsPopup(out _, out _, out _)) return;
        bool typed = _typedLast && Environment.TickCount64 - Volatile.Read(ref _lastKeyTicks) < 1500;
        bool pending;
        lock (_lock) pending = _pendingRefresh;
        HideAll(cancelRefresh: false);
        // A request already in progress finds the list itself; a finished one needs another pass.
        if (typed && ReplacesNative && !pending && !_expanding) Request(open: true);
    }

    /// <summary>Hook callback: a key pressed while the 1C list is open. Never swallows it.</summary>
    private void OnNativeListKey(Keys vk)
    {
        if (IsModifier(vk)) return;
        bool ctrl = Native.IsDown(Native.VK_CONTROL);
        bool modified = ctrl || Native.IsDown(Native.VK_MENU) || Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN);
        if (ctrl && vk == Keys.Space) _nativeWanted = true;
        HideAll();
        // The list itself may insert a word: check the module again.
        _caretCheck = true;
        Volatile.Write(ref _lastKeyTicks, Environment.TickCount64);
        _typedLast = !modified && (IsCharKey(vk) || vk == Keys.Back);
        if (_typedLast && ReplacesNative) Request(open: true);
    }

    /// <summary>Worker: waits until the module editor has the focus again after its list was closed.</summary>
    private EditorSnapshot? EditorAfterClose(int seq, EditorSnapshot? before)
    {
        for (int i = 0; i < 25 && Fresh(seq); i++)
        {
            if (NativeCompletion.IsPopup(out _, out _, out _)) return null;
            if (EditorReader.Read() is { Collapsed: true } snap && (before == null || before.Document.Matches(snap.Document)) && !snap.CaretRect.IsEmpty) return snap;
            Thread.Sleep(20);
        }
        return null;
    }

    /// <summary>Worker: repeats a request whose text has changed meanwhile, unless a newer key already did.</summary>
    private void RequestAgain(int seq) => PostUi(() => { if (Fresh(seq)) Request(open: true); });

    /// <summary>Worker: the 1C list stays, so an older list of ours must not stay next to it.</summary>
    private void YieldToNative(int seq) => PostUi(() => { if (Fresh(seq)) HidePopup(cancelRefresh: false); });
}
