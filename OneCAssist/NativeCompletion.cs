using System;
using System.Drawing;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

// A 1C completion list takes focus away from the editor. Only inspect UIA on the worker.
internal sealed record NativeCompletion(IntPtr Window, IntPtr Owner, EditorSnapshot Snapshot, AutomationElement List)
{
    [DllImport("user32.dll")] private static extern uint GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    // WS_POPUP without WS_CHILD or WS_CAPTION.
    internal static bool IsListStyle(uint style) => (style & 0xC0C00000u) == 0x80000000u;
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int length);

    internal static bool IsPopup(out IntPtr window, out IntPtr owner, out uint pid)
    {
        window = Native.GetForegroundWindow();
        owner = IntPtr.Zero;
        Native.GetWindowThreadProcessId(window, out pid);
        if (window == IntPtr.Zero || !EditorReader.IsOneCProcess(pid)) return false;
        var buffer = new StringBuilder(256);
        GetClassName(window, buffer, buffer.Capacity);
        if (!buffer.ToString().Equals("V8NewLocalFrameBaseWnd", StringComparison.OrdinalIgnoreCase)) return false;
        owner = GetWindow(window, 4); // GW_OWNER
        if (owner == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(owner, out uint ownerPid);
        if (ownerPid != pid) return false;
        Native.GetWindowText(owner, buffer, buffer.Capacity);
        string title = buffer.ToString();
        return title.Contains("Конфигуратор", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("Designer", StringComparison.OrdinalIgnoreCase);
    }

    // The list stays where the dot was while the user types on.
    internal static bool Matches(Rectangle list, Rectangle caret, string before, bool collapsed, int charWidth = 0)
    {
        if (!collapsed || caret.Height <= 0 || list.Width < 30 || list.Height < 10) return false;
        var ctx = CodeContext.Parse(before);
        int tolerance = Math.Max(6, caret.Height / 2);
        if (!ctx.AfterDot || ctx.InStringOrComment || ctx.Prefix.Length > 0 && charWidth <= 0) return false;
        int dot = caret.Left - ctx.Prefix.Length * charWidth;
        return Math.Abs(list.Left - dot) <= tolerance &&
            (Math.Abs(list.Top - caret.Bottom) <= tolerance || Math.Abs(list.Bottom - caret.Top) <= tolerance);
    }

    internal static NativeCompletion? Read()
    {
        if (!IsPopup(out var hwnd, out var owner, out uint pid)) return null;
        var popup = AutomationElement.FromHandle(hwnd);
        Log.Debug("список 1С: обнаружено дочернее окно Конфигуратора");
        var list = popup.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
        if (list == null || list.Current.ProcessId != pid) return null;
        if (!list.Current.HasKeyboardFocus && list.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true)) == null) return null;
        var bounds = list.Current.BoundingRectangle;
        if (bounds.IsEmpty) return null;
        var rect = new Rectangle((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height);
        var docs = AutomationElement.FromHandle(owner).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        NativeCompletion? match = null;
        foreach (AutomationElement editor in docs)
        {
            if (editor.Current.ProcessId != pid || editor.Current.IsOffscreen ||
                !editor.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
            var id = new DocumentId((int)pid, string.Join(".", editor.GetRuntimeId()));
            var snap = EditorReader.Read((TextPattern)pattern, (int)pid, id);
            if (snap == null || !id.Valid || !Matches(rect, snap.CaretRect, snap.Before, snap.Collapsed, snap.CharWidth)) continue;
            if (match != null) return null;
            match = new(hwnd, owner, snap, list);
        }
        return match;
    }

    internal string[] VisibleNames()
    {
        try
        {
            if (Native.GetForegroundWindow() != Window) return Array.Empty<string>();
            var cache = new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            using var request = cache.Activate();
            var rows = List.FindAll(TreeScope.Children, new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.ListItem));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AutomationElement item in rows)
            {
                string text = item.Cached.Name?.Trim() ?? "";
                if (LiveCatalog.Identifier(text)) names.Add(text);
                if (names.Count >= 128) break;
            }
            Log.Debug($"Список 1С: доступно имён {names.Count}");
            return new List<string>(names).ToArray();
        }
        catch (Exception ex) { Log.Debug("Чтение списка 1С: " + ex.Message); return Array.Empty<string>(); }
    }

    internal bool Dismiss(Func<bool> fresh)
    {
        if (!fresh() || Native.GetForegroundWindow() != Window) return false;
        var verified = Read();
        if (verified == null || verified.Window != Window || verified.Owner != Owner) return false;
        var current = verified.Snapshot;
        if (!Snapshot.Document.Matches(current.Document) || current.Before != Snapshot.Before ||
            current.After != Snapshot.After || current.CaretRect != Snapshot.CaretRect ||
            !IsPopup(out var hwnd, out var owner, out uint pid) || hwnd != Window || owner != Owner ||
            pid != Snapshot.ProcessId || !IsWindowVisible(Window) || !IsListStyle(GetWindowLongW(Window, -16)) ||
            !fresh() || Native.GetForegroundWindow() != Window) return false;
        // WM_CLOSE goes only to the verified transient list, never to its owner.
        if (!PostMessageW(Window, 0x0010, IntPtr.Zero, IntPtr.Zero)) return false;
        for (int i = 0; i < 10 && fresh(); i++)
        {
            Thread.Sleep(12);
            var foreground = Native.GetForegroundWindow();
            if (foreground == Window || foreground == IntPtr.Zero) continue;
            if (foreground != Owner) { Log.Debug("список 1С: после закрытия активно другое окно"); return false; }
            if (IsWindowVisible(Window) || EditorReader.Read() is not { } snap) continue;
            return Snapshot.Document.Matches(snap.Document) && snap.Collapsed && snap.Before == Snapshot.Before &&
                snap.After == Snapshot.After && snap.CaretRect == Snapshot.CaretRect &&
                fresh() && Native.GetForegroundWindow() == Owner && !IsWindowVisible(Window);
        }
        Log.Debug($"список 1С после запроса закрытия: виден={IsWindowVisible(Window)}");
        return false;
    }
}
