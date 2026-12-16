using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace OneCAssist;

/// <summary>What we know about the editor at the caret.</summary>
internal sealed record EditorSnapshot(
    string Before,         // up to TailLength chars before the caret
    string After,          // up to AfterLength chars after the caret (to replace the rest of a word on Tab)
    Rectangle CaretRect,   // screen pixels (physical), Empty if unknown
    int CharWidth,         // width of the letter before the caret (monospace editor font), 0 if unknown
    TextPattern Pattern,
    int ProcessId);

/// <summary>
/// Reads the 1C Configurator module editor through UI Automation.
/// Verified on 8.3 (training edition): the main window is a single V8Window HWND (no child HWNDs),
/// but it exposes a UIA tree where each module editor is a ControlType.Document with TextPattern.
/// </summary>
internal static class EditorReader
{
    public const int TailLength = 400, AfterLength = 80;

    // pid -> (process name, when cached). Used from the hook, the timer and the worker: must be thread-safe.
    // Entries expire so a reused PID is re-checked.
    private static readonly ConcurrentDictionary<uint, (string name, DateTime at)> ProcNames = new();

    /// <summary>Cheap check (no UIA): is the foreground window a 1C Configurator?</summary>
    public static bool IsConfiguratorForeground(out uint pid)
    {
        pid = 0;
        IntPtr hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out pid);
        if (!IsOneCProcess(pid)) return false;
        var sb = new StringBuilder(256);
        Native.GetWindowText(hwnd, sb, sb.Capacity);
        string title = sb.ToString();
        return title.Contains("Конфигуратор", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Designer", StringComparison.OrdinalIgnoreCase); // English interface
    }

    public static bool IsOneCProcess(uint pid)
    {
        if (!ProcNames.TryGetValue(pid, out var e) || (DateTime.UtcNow - e.at).TotalSeconds > 30)
        {
            string name;
            name = ProcessName(pid);
            e = (name, DateTime.UtcNow);
            ProcNames[pid] = e;
        }
        return e.name is "1cv8" or "1cv8t"; // 1cv8t = training edition
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder name, ref uint size);
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    /// <summary>Lower-case exe name without extension. Cheap (no process snapshot): safe in the hook callback.</summary>
    private static string ProcessName(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size)
                ? System.IO.Path.GetFileNameWithoutExtension(sb.ToString()).ToLowerInvariant() : "";
        }
        finally { CloseHandle(h); }
    }

    /// <summary>The module editor that has keyboard focus, or null.</summary>
    public static TextPattern? FocusedEditor(uint pid)
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return null;
            var cur = el.Current;
            if (cur.ProcessId != pid || cur.ControlType != ControlType.Document) return null;
            return el.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? (TextPattern)p : null;
        }
        catch { return null; } // element gone (module closed), COM errors from UIA
    }

    public static EditorSnapshot? Read()
    {
        if (!IsConfiguratorForeground(out uint pid)) return null;
        var tp = FocusedEditor(pid);
        return tp == null ? null : Read(tp, (int)pid);
    }

    public static EditorSnapshot? Read(TextPattern tp, int pid)
    {
        try
        {
            var sels = tp.GetSelection();
            if (sels.Length == 0) return null;
            var caret = sels[0].Clone();
            caret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start); // collapse

            var before = caret.Clone();
            before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -TailLength);
            string text = before.GetText(-1);

            var after = caret.Clone();
            after.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, AfterLength);
            string afterText = after.GetText(AfterLength);

            return new EditorSnapshot(text, afterText, CaretRect(caret), CharWidth(caret), tp, pid);
        }
        catch { return null; } // ElementNotAvailable, COMException, InvalidOperation: UIA across processes
    }

    /// <summary>
    /// Selects text from (line1, col1) to (line2, col2) — or puts the caret there when both are equal — through UIA,
    /// so folded regions do not matter (arrow keys skip them). Positions are in lines of the normalized text.
    /// UIA may count a CR LF pair as one or two characters: both are tried and the result is checked by reading back.
    /// Returns false if the editor does not support it or the check fails.
    /// </summary>
    public static bool Select(TextPattern tp, int line1, int col1, int line2, int col2, string? expected)
    {
        try
        {
            string raw = tp.DocumentRange.GetText(-1);
            string norm = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            int ns = NormOffset(norm, line1, col1), ne = NormOffset(norm, line2, col2);
            if (ns < 0 || ne < ns) return false;
            string anchor = norm[Math.Max(0, ns - 60)..ns];
            string after = norm[ns..Math.Min(norm.Length, ns + 40)];
            foreach (bool crlfAsTwo in new[] { true, false })
            {
                if (!crlfAsTwo && raw.IndexOf('\r') < 0) break; // no CR at all: one try is enough
                int s = crlfAsTwo ? RawOffset(raw, ns) : ns, e = crlfAsTwo ? RawOffset(raw, ne) : ne;
                var r = tp.DocumentRange.Clone();
                r.MoveEndpointByRange(TextPatternRangeEndpoint.End, r, TextPatternRangeEndpoint.Start);
                if (e > 0) r.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, e);
                if (s > 0) r.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, s);
                r.Select();
                try { r.ScrollIntoView(false); } catch { } // the editor may not scroll by itself on a programmatic selection
                for (int i = 0; i < 6; i++)
                {
                    System.Threading.Thread.Sleep(25);
                    var sel = tp.GetSelection();
                    if (sel.Length == 0) continue;
                    if (expected != null)
                    {
                        if (sel[0].GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n') == expected) return true;
                    }
                    else if (CaretMatches(sel[0], anchor, after)) return true;
                }
            }
        }
        catch (Exception ex) { Log.Debug("UIA Select: " + ex.Message); }
        return false;
    }

    /// <summary>Is the caret (an empty selection) right at (line, col)? Checked by the text on both sides of it.</summary>
    public static bool CaretIs(TextPattern tp, int line, int col)
    {
        try
        {
            string norm = tp.DocumentRange.GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n');
            int ns = NormOffset(norm, line, col);
            var sel = tp.GetSelection();
            return ns >= 0 && sel.Length > 0 && sel[0].GetText(1).Length == 0
                   && CaretMatches(sel[0], norm[Math.Max(0, ns - 60)..ns], norm[ns..Math.Min(norm.Length, ns + 40)]);
        }
        catch (Exception ex) { Log.Debug("UIA CaretIs: " + ex.Message); return false; }
    }

    private static bool CaretMatches(TextPatternRange sel, string anchor, string after)
    {
        var c = sel.Clone();
        c.MoveEndpointByRange(TextPatternRangeEndpoint.End, c, TextPatternRangeEndpoint.Start);
        var d = c.Clone();
        c.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -anchor.Length - 2);
        d.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, after.Length + 2);
        string before = c.GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n');
        string next = d.GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n');
        return before.EndsWith(anchor, StringComparison.Ordinal) && next.StartsWith(after, StringComparison.Ordinal);
    }

    /// <summary>Offset of (line, col) in normalized text (\n only), or -1.</summary>
    private static int NormOffset(string norm, int line, int col)
    {
        int pos = 0;
        for (int l = 0; l < line; l++)
        {
            int nl = norm.IndexOf('\n', pos);
            if (nl < 0) return -1;
            pos = nl + 1;
        }
        int end = norm.IndexOf('\n', pos);
        int len = (end < 0 ? norm.Length : end) - pos;
        return pos + Math.Min(col, len);
    }

    /// <summary>Raw offset for a normalized one: each CR LF before it counts as two characters.</summary>
    private static int RawOffset(string raw, int normOffset)
    {
        int n = 0, i = 0;
        while (i < raw.Length && n < normOffset)
        {
            if (raw[i] == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n') i += 2; else i++;
            n++;
        }
        return i;
    }

    public static string FullText(TextPattern tp)
    {
        try { return tp.DocumentRange.GetText(-1); }
        catch { return ""; }
    }

    private static int CharWidth(TextPatternRange caret)
    {
        try
        {
            var prev = caret.Clone();
            prev.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
            string s = prev.GetText(1);
            if (s.Length == 0 || !char.IsLetterOrDigit(s[0])) return 0;
            var r = prev.GetBoundingRectangles();
            return r.Length > 0 ? (int)Math.Round(r[^1].Width) : 0;
        }
        catch { return 0; }
    }

    private static Rectangle CaretRect(TextPatternRange caret)
    {
        // A collapsed range has no rectangle; use the character after the caret (left edge)...
        var ch = caret.Clone();
        ch.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1);
        var r = ch.GetBoundingRectangles();
        if (r.Length > 0 && r[0].Height > 0 && ch.GetText(1) is var s && s != "\r" && s != "\n" && s.Length > 0)
            return new Rectangle((int)r[0].Left, (int)r[0].Top, 1, (int)r[0].Height);

        // ...or, at end of line, the character before it (right edge).
        var prev = caret.Clone();
        prev.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
        r = prev.GetBoundingRectangles();
        if (r.Length > 0 && r[^1].Height > 0)
        {
            var last = r[^1];
            string p = prev.GetText(1);
            int x = p is "\r" or "\n" ? (int)last.Left : (int)last.Right;
            return new Rectangle(x, (int)last.Top, 1, (int)last.Height);
        }
        return Rectangle.Empty;
    }
}
