using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OneCAssist;

/// <summary>
/// Types into the focused window as if from the keyboard: N backspaces, then Unicode characters
/// (KEYEVENTF_UNICODE -> VK_PACKET -> WM_CHAR, independent of the current keyboard layout).
/// Events carry <see cref="Native.InjectMarker"/> so our own hook ignores them.
/// </summary>
internal static class TextInserter
{
    private const ushort VK_BACK = 0x08, VK_RETURN = 0x0D, VK_DELETE = 0x2E;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    /// <summary>Deletes <paramref name="before"/> chars before and <paramref name="after"/> chars after the caret, then types text.</summary>
    public static void Replace(int before, int after, string text)
    {
        var inputs = new List<Native.INPUT>();
        for (int i = 0; i < after; i++) AddVk(inputs, VK_DELETE, KEYEVENTF_EXTENDEDKEY);
        for (int i = 0; i < before; i++) AddVk(inputs, VK_BACK);
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n') { AddVk(inputs, VK_RETURN); continue; }
            inputs.Add(Key(0, ch, Native.KEYEVENTF_UNICODE));
            inputs.Add(Key(0, ch, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
        }
        if (inputs.Count == 0) return;
        uint sent = Native.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Native.INPUT>());
        if (sent != inputs.Count) Log.Write($"SendInput: sent {sent}/{inputs.Count} (UIPI? run with the same rights as 1C)");
    }

    public const ushort VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_END = 0x23, VK_HOME = 0x24, VK_V = 0x56;
    public const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11;

    /// <summary>Modifier + key (marked), e.g. Ctrl+Home, Ctrl+V.</summary>
    public static void Chord(ushort modifier, ushort vk, bool extended = false)
    {
        var inputs = new List<Native.INPUT>
        {
            Key(modifier, 0, 0),
            Key(vk, 0, extended ? KEYEVENTF_EXTENDEDKEY : 0),
            Key(vk, 0, (extended ? KEYEVENTF_EXTENDEDKEY : 0) | Native.KEYEVENTF_KEYUP),
            Key(modifier, 0, Native.KEYEVENTF_KEYUP),
        };
        Send(inputs);
    }

    /// <summary>
    /// Taps the unassigned key 0xE8 while Alt is held: after a swallowed Alt+key, releasing Alt alone would otherwise
    /// activate the window's menu bar (and steal the keyboard focus from the editor).
    /// </summary>
    public static void MaskAlt() => Send(new List<Native.INPUT> { Key(0xE8, 0, 0), Key(0xE8, 0, Native.KEYEVENTF_KEYUP) });

    /// <summary>Navigation keys with Shift held: extends the selection.</summary>
    public static void Select(params (ushort vk, int count)[] keys)
    {
        var inputs = new List<Native.INPUT> { Key(VK_SHIFT, 0, 0) };
        foreach (var (vk, n) in keys)
            for (int i = 0; i < n; i++) AddVk(inputs, vk, KEYEVENTF_EXTENDEDKEY);
        inputs.Add(Key(VK_SHIFT, 0, Native.KEYEVENTF_KEYUP));
        Send(inputs);
    }

    /// <summary>One key press (marked: our hook ignores it).</summary>
    public static void Press(ushort vk)
    {
        var inputs = new List<Native.INPUT>();
        AddVk(inputs, vk);
        Send(inputs);
    }

    /// <summary>
    /// Replays keys held during template expansion as ordinary (unmarked) key presses, so they go through the
    /// current layout and our hook sees them like normal typing.
    /// </summary>
    public static void ReplayKeys(IEnumerable<(System.Windows.Forms.Keys vk, bool shift, bool ctrl)> keys)
    {
        var inputs = new List<Native.INPUT>();
        foreach (var (vk, shift, ctrl) in keys)
        {
            if (ctrl) inputs.Add(Raw(VK_CONTROL, 0));
            if (shift) inputs.Add(Raw(VK_SHIFT, 0));
            // arrows, Home, Delete... without this flag are keys of the numeric pad
            uint extended = vk is >= System.Windows.Forms.Keys.PageUp and <= System.Windows.Forms.Keys.Down or System.Windows.Forms.Keys.Delete ? KEYEVENTF_EXTENDEDKEY : 0;
            inputs.Add(Raw((ushort)vk, extended));
            inputs.Add(Raw((ushort)vk, extended | Native.KEYEVENTF_KEYUP));
            if (shift) inputs.Add(Raw(VK_SHIFT, Native.KEYEVENTF_KEYUP));
            if (ctrl) inputs.Add(Raw(VK_CONTROL, Native.KEYEVENTF_KEYUP));
        }
        if (inputs.Count > 0) Native.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Native.INPUT>());
    }

    private static Native.INPUT Raw(ushort vk, uint flags) => new()
    {
        type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = flags, dwExtraInfo = Native.ReplayMarker } },
    };

    private static void Send(List<Native.INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        uint sent = Native.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Native.INPUT>());
        if (sent != inputs.Count) Log.Write($"SendInput: sent {sent}/{inputs.Count} (UIPI? run with the same rights as 1C)");
    }

    /// <summary>Presses navigation keys (extended): e.g. (VK_UP, 2), (VK_END, 1), (VK_LEFT, 5).</summary>
    public static void Navigate(params (ushort vk, int count)[] keys)
    {
        var inputs = new List<Native.INPUT>();
        foreach (var (vk, n) in keys)
            for (int i = 0; i < n; i++) AddVk(inputs, vk, KEYEVENTF_EXTENDEDKEY);
        Send(inputs);
    }

    private static void AddVk(List<Native.INPUT> list, ushort vk, uint extra = 0)
    {
        list.Add(Key(vk, 0, extra));
        list.Add(Key(vk, 0, extra | Native.KEYEVENTF_KEYUP));
    }

    private static Native.INPUT Key(ushort vk, ushort scan, uint flags) => new()
    {
        type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion
        {
            ki = new Native.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Native.InjectMarker },
        },
    };
}
