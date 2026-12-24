using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace OneCAssist;

internal readonly record struct DocumentId(int ProcessId, string RuntimeId, bool Query = false)
{
    internal bool Valid => ProcessId > 0 && !string.IsNullOrEmpty(RuntimeId);
    internal bool Matches(DocumentId other) => Valid && this == other;
}

/// <summary>What we know about the editor at the caret.</summary>
internal sealed record EditorSnapshot(
    string Before,         // up to TailLength chars before the caret
    string After,          // up to AfterLength chars after the caret (to replace the rest of a word on Tab)
    Rectangle CaretRect,   // screen pixels (physical), Empty if unknown
    int CharWidth,         // width of the letter before the caret (monospace editor font), 0 if unknown
    TextPattern Pattern,
    int ProcessId, DocumentId Document, bool Collapsed);

/// <summary>
/// Reads the 1C Configurator module editor through UI Automation.
/// Verified on 8.3 (training edition): the main window is a single V8Window HWND (no child HWNDs),
/// but it exposes a UIA tree where each module editor is a ControlType.Document with TextPattern.
/// </summary>
internal static class EditorReader
{
    public const int TailLength = 400, AfterLength = 80;

    internal sealed record OpenModule(DocumentId Id, string Text, AutomationElement Editor);

    internal static System.Collections.Generic.List<OpenModule> OpenModules(DocumentId source, Func<bool> fresh)
    {
        var result = new System.Collections.Generic.List<OpenModule>();
        var hwnd = Native.GetForegroundWindow();
        if (!fresh() || !IsFocused(source) || Native.GetForegroundWindow() != hwnd) return result;
        try
        {
            var docs = AutomationElement.FromHandle(hwnd).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            foreach (AutomationElement editor in docs)
            {
                if (!fresh() || Native.GetForegroundWindow() != hwnd) break;
                try
                {
                    if (editor.Current.ProcessId != source.ProcessId ||
                        !editor.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
                    var id = new DocumentId(source.ProcessId, string.Join(".", editor.GetRuntimeId()));
                    if (id.Valid) result.Add(new(id, ((TextPattern)pattern).DocumentRange.GetText(-1), editor));
                }
                catch (Exception ex) { Log.Debug($"Пропуск редактора: {ex.Message}"); }
            }
        }
        catch (Exception ex) { Log.Debug($"Список редакторов: {ex.Message}"); }
        return result;
    }

    internal static bool TryJump(DocumentId source, OpenModule target, int line, Func<bool> fresh)
    {
        try
        {
            if (!fresh() || !IsFocused(source) || target.Id.ProcessId != source.ProcessId ||
                !target.Editor.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) ||
                ((TextPattern)pattern).DocumentRange.GetText(-1) != target.Text) return false;
            if (!source.Matches(target.Id))
            {
                if (!fresh() || !IsFocused(source)) return false;
                target.Editor.SetFocus();
            }
            for (int i = 0; i < 6 && fresh(); i++)
            {
                if (Read() is { } current && target.Id.Matches(current.Document))
                    return current.Pattern.DocumentRange.GetText(-1) == target.Text && fresh() &&
                        IsFocused(target.Id) && Select(current.Pattern, line, 0, line, 0, null,
                            () => fresh() && IsFocused(target.Id), target.Text);
                System.Threading.Thread.Sleep(15);
            }
        }
        catch (Exception ex) { Log.Debug($"Переход между редакторами: {ex.Message}"); }
        return false;
    }

    /// <summary>Gives the focus to an open module of the Configurator in front. False if it is closed.</summary>
    internal static bool FocusEditor(DocumentId document, Func<bool> fresh, out EditorSnapshot? before)
    {
        before = null;
        try
        {
            uint pid = 0;
            for (int i = 0; i < 25 && fresh() && !IsConfiguratorForeground(out pid); i++) System.Threading.Thread.Sleep(20); // just activated
            if (!fresh() || pid != document.ProcessId) return false;
            if (IsFocused(document)) return true;
            var docs = AutomationElement.FromHandle(Native.GetForegroundWindow()).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            foreach (AutomationElement editor in docs)
            {
                if (string.Join(".", editor.GetRuntimeId()) != document.RuntimeId) continue;
                if (!fresh()) return false;
                if (editor.Current.IsKeyboardFocusable) editor.SetFocus(); // enough between two modules
                for (int i = 0; i < 40 && fresh(); i++)
                {
                    if (IsFocused(document)) return true;
                    // The configuration tree gives the focus away only to a click.
                    if (i == 6)
                    {
                        // The click moves the caret: remember where it was.
                        if (editor.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) before = Read((TextPattern)pattern, document.ProcessId, document);
                        if (!ClickEditor(editor, document)) break;
                    }
                    System.Threading.Thread.Sleep(20);
                }
                if (!fresh()) return false;
                var at = AutomationElement.FocusedElement;
                Log.Debug($"фокус в модуль: не перешёл, сейчас {at?.Current.ControlType.ProgrammaticName} {(at == null ? "" : string.Join(".", at.GetRuntimeId()))}, нужен {document.RuntimeId}");
                return false;
            }
            Log.Debug($"фокус в модуль: редактор не найден, открыто {docs.Count}");
        }
        catch (Exception ex) { Log.Debug($"фокус в модуль: {ex.Message}"); }
        return false;
    }

    /// <summary>
    /// A click in the middle of a visible module, posted to the Configurator in front: the pointer does not move.
    /// Not on the left margin, where a click would set a breakpoint or fold a method.
    /// </summary>
    private static bool ClickEditor(AutomationElement editor, DocumentId document)
    {
        var r = editor.Current.BoundingRectangle;
        if (editor.Current.IsOffscreen || r.IsEmpty || r.Width < 100 || r.Height < 40) return false;
        var p = new Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
        // All panes of the Configurator share one window: the module itself must be on top at this point.
        if (string.Join(".", AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y)).GetRuntimeId()) != document.RuntimeId) return false;
        IntPtr window = WindowFromPoint(p);
        Native.GetWindowThreadProcessId(window, out uint pid);
        if (pid != editor.Current.ProcessId || GetAncestor(window, 2) != Native.GetForegroundWindow() || !ScreenToClient(window, ref p)) return false;
        var at = (IntPtr)((p.Y & 0xFFFF) << 16 | p.X & 0xFFFF);
        return PostMessageW(window, 0x0201, 1, at) && PostMessageW(window, 0x0202, 0, at); // WM_LBUTTONDOWN, WM_LBUTTONUP
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint kind);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint message, IntPtr w, IntPtr l);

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

    public static bool IsOneCProcess(uint pid) => ProcessKind(pid) is "1cv8" or "1cv8t";

    private static string ProcessKind(uint pid)
    {
        if (!ProcNames.TryGetValue(pid, out var e) || (DateTime.UtcNow - e.at).TotalSeconds > 30)
        {
            string name;
            name = ProcessName(pid);
            e = (name, DateTime.UtcNow);
            ProcNames[pid] = e;
        }
        return e.name;
    }

    // The thin client uses one HWND for many controls. Only the worker may confirm
    // a focused query document. A short lease lets the hook reject other controls.
    private sealed record Focus(IntPtr Window, DocumentId Document, long At, int Generation);
    private static volatile Focus? _query;
    private static int _focusGeneration;
    internal static void ForgetQuery()
    {
        Interlocked.Increment(ref _focusGeneration);
        _query = null;
    }
    internal static bool IsClientForeground() => !IsConfiguratorForeground(out uint pid) &&
        ProcessKind(pid) is "1cv8c" or "1cv8ct" or "1cv8" or "1cv8t";
    internal static bool IsEditorForeground(out uint pid)
    {
        if (IsConfiguratorForeground(out pid)) return true;
        return _query is { } q && q.Generation == Volatile.Read(ref _focusGeneration) && q.Window == Native.GetForegroundWindow() &&
            q.Document.ProcessId == pid && Environment.TickCount64 - q.At < 1200;
    }

    internal static bool InQueryForm(AutomationElement editor, uint pid)
    {
        var title = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Pane),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Консоль запросов"),
                new PropertyCondition(AutomationElement.NameProperty, "Консоль запросов *")));
        var parent = editor;
        for (int i = 0; i < 10; i++)
        {
            parent = TreeWalker.RawViewWalker.GetParent(parent);
            if (parent == null || parent.Current.ProcessId != pid || parent.Current.ControlType == ControlType.Window) break;
            if (parent.FindFirst(TreeScope.Children, title) is { } label && !label.Current.IsOffscreen) return true;
        }
        return false;
    }

    internal static EditorSnapshot? ReadQuery()
    {
        // A click can invalidate focus while the worker is reading the previous editor.
        int generation = Volatile.Read(ref _focusGeneration);
        var window = Native.GetForegroundWindow();
        if (IsConfiguratorForeground(out uint pid) || ProcessKind(pid) is not ("1cv8c" or "1cv8ct" or "1cv8" or "1cv8t"))
            return null;
        var pattern = FocusedEditor(pid, out var document, query: true);
        if (pattern == null || Native.GetForegroundWindow() != window) { ForgetQuery(); return null; }
        var snap = Read(pattern, (int)pid, document);
        if (snap == null || generation != Volatile.Read(ref _focusGeneration) || window != Native.GetForegroundWindow())
        {
            ForgetQuery();
            return null;
        }
        _query = new(window, document, Environment.TickCount64, generation);
        return snap;
    }

    internal static EditorSnapshot? ReadActive() => IsConfiguratorForeground(out _) ? Read() : ReadQuery();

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
    private static TextPattern? FocusedEditor(uint pid, out DocumentId id, bool query = false)
    {
        id = default;
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return null;
            var cur = el.Current;
            if (cur.ProcessId != pid || cur.ControlType != ControlType.Document) return null;
            if (query && !InQueryForm(el, pid)) return null;
            id = new DocumentId((int)pid, string.Join(".", el.GetRuntimeId()), query);
            if (!id.Valid) return null;
            return el.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? (TextPattern)p : null;
        }
        catch { return null; } // element gone (module closed), COM errors from UIA
    }

    internal static bool IsFocused(DocumentId document) =>
        document.Query ? ReadQuery()?.Document == document :
            IsConfiguratorForeground(out uint pid) && pid == document.ProcessId &&
            FocusedEditor(pid, out var current) != null && document.Matches(current);

    public static EditorSnapshot? Read()
    {
        if (!IsConfiguratorForeground(out uint pid)) return null;
        var tp = FocusedEditor(pid, out var document);
        return tp == null ? null : Read(tp, (int)pid, document);
    }

    public static EditorSnapshot? Read(TextPattern tp, int pid, DocumentId document = default)
    {
        try
        {
            var sels = tp.GetSelection();
            if (sels.Length == 0) return null;
            bool collapsed = sels.Length == 1 && sels[0].CompareEndpoints(TextPatternRangeEndpoint.Start,
                sels[0], TextPatternRangeEndpoint.End) == 0;
            var caret = sels[0].Clone();
            caret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start); // collapse

            var before = caret.Clone();
            before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -TailLength);
            string text = before.GetText(-1);

            var after = caret.Clone();
            after.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, AfterLength);
            string afterText = after.GetText(AfterLength);

            return new EditorSnapshot(text, afterText, CaretRect(caret), CharWidth(caret), tp, pid, document, collapsed);
        }
        catch { return null; } // ElementNotAvailable, COMException, InvalidOperation: UIA across processes
    }

    /// <summary>
    /// Selects text from (line1, col1) to (line2, col2) — or puts the caret there when both are equal — through UIA,
    /// so folded regions do not matter (arrow keys skip them). Positions are in lines of the normalized text.
    /// UIA may count a CR LF pair as one or two characters: both are tried and the result is checked by reading back.
    /// Returns false if the editor does not support it or the check fails.
    /// </summary>
    public static bool Select(TextPattern tp, int line1, int col1, int line2, int col2, string? expected,
        Func<bool>? stillCurrent = null, string? expectedDocument = null)
    {
        try
        {
            string raw = tp.DocumentRange.GetText(-1);
            if (expectedDocument != null && raw != expectedDocument) return false;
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
                if (stillCurrent?.Invoke() == false) return false;
                r.Select();
                try { r.ScrollIntoView(false); } catch { } // the editor may not scroll by itself on a programmatic selection
                for (int i = 0; i <= 6; i++)
                {
                    if (i != 0) System.Threading.Thread.Sleep(25);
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

    // Two distant blocks may contain identical text. Check the actual start offset too.
    internal static bool SelectionIs(TextPattern tp, int offset, string expected)
    {
        try
        {
            var sel = tp.GetSelection();
            if (sel.Length != 1 || Completion.ModuleModel.Normalize(sel[0].GetText(-1)) != expected) return false;
            var prefix = tp.DocumentRange.Clone();
            prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, sel[0], TextPatternRangeEndpoint.Start);
            return Completion.ModuleModel.Normalize(prefix.GetText(-1)).Length == offset;
        }
        catch (Exception ex) { Log.Debug("UIA SelectionIs: " + ex.Message); return false; }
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
    internal static int NormOffset(string norm, int line, int col)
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

    internal static string? ReadPrefix(EditorSnapshot snap)
    {
        var selection = snap.Pattern.GetSelection();
        if (selection.Length != 1) return null;
        var prefix = snap.Pattern.DocumentRange.Clone();
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
        return prefix.GetText(-1);
    }

    public static string FullText(TextPattern tp)
    {
        try { return tp.DocumentRange.GetText(-1); }
        catch { return ""; }
    }

    internal static Rectangle ArgumentLabelAnchor(EditorSnapshot snap)
    {
        if (!snap.After.StartsWith(')')) return snap.CaretRect;
        try
        {
            int count = snap.After.StartsWith(");", StringComparison.Ordinal) ? 2 : 1;
            var ranges = snap.Pattern.GetSelection();
            if (ranges.Length != 1) return Rectangle.Empty;
            var range = ranges[0].Clone();
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, count);
            if (range.GetText(-1) != snap.After[..count]) return Rectangle.Empty;
            var rects = range.GetBoundingRectangles();
            if (rects.Length != 1 || Math.Abs(rects[0].Top - snap.CaretRect.Top) > 2 ||
                Math.Abs(rects[0].Left - snap.CaretRect.Left) > 2) return Rectangle.Empty;
            return new Rectangle((int)Math.Ceiling(rects[0].Right), snap.CaretRect.Y, 1, snap.CaretRect.Height);
        }
        catch { return Rectangle.Empty; }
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
