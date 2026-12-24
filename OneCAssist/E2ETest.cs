using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace OneCAssist;

/// <summary>
/// Types into a disposable infobase (scripts/e2e-setup.ps1) like a user and checks which windows appear.
/// Every key and click is sent only while the test Configurator owns the foreground; a mouse move by the user stops the run.
/// </summary>
internal static partial class E2ETest
{
    private const string BaseTitle = "OneCAssistE2E", ModuleName = "ТестВвод";
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneCAssist", "e2e");

    private sealed class Stop : Exception { public Stop(string reason) : base(reason) { } }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    private delegate bool EnumProc(IntPtr hwnd, IntPtr arg);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr arg);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadKeyboardLayoutW(string id, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanExW(char ch, IntPtr layout);

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    private static uint IdleMs()
    {
        var info = new LASTINPUTINFO { Size = 8 };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) : 0;
    }

    /// <summary>Do not take the keyboard away from a person who is typing right now.</summary>
    private static void WaitForIdle()
    {
        if (!Until(240000, () => IdleMs() > 8000)) throw new Stop("компьютером пользуются: нет паузы в 8 секунд");
    }

    private static bool _withPanel; // --panel: the usual scenarios with the side panel open
    private static int _pid;
    private static IntPtr _main;
    private static Process? _assistant;
    private static Point _cursor;
    private static readonly List<(long At, string Text)> Lines = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    // ------------------------------------------------------------------ run

    public static int Run(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        int result = 2;
        var thread = new Thread(() =>
        {
            _withPanel = args.Contains("--panel");
            try { result = RunAll(args.FirstOrDefault(a => !a.StartsWith('-')) ?? "",
                args.FirstOrDefault(a => a.StartsWith("--repeat=")) is { } r && int.TryParse(r[9..], out int n) ? Math.Clamp(n, 1, 100) : 1); }
            catch (Stop s) { Console.WriteLine("СТОП: " + s.Message); }
            catch (Exception ex) { Console.WriteLine("СТОП: " + ex); }
            finally { StopAssistant(); ClipboardSwap.WaitRestored(); }
        }) { Name = "e2e" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static int RunAll(string filter, int repeat)
    {
        if (Mutex.TryOpenExisting("OneCAssist.SingleInstance", out var other))
        {
            other.Dispose();
            throw new Stop("уже запущен другой OneCAssist: две программы одновременно показывали бы два списка");
        }
        var scenarios = Scenarios().Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => Enumerable.Repeat(s, repeat)).OrderBy(s => s.Metadata).ToList();
        bool panel = !_withPanel && "панель".Contains(filter, StringComparison.OrdinalIgnoreCase);
        if (scenarios.Count == 0 && !panel) throw new Stop("нет сценариев по фильтру " + filter);
        bool metadata = scenarios.Count > 0 && scenarios[0].Metadata;
        WaitForIdle();
        _cursor = Cursor.Position;
        FindOrStartConfigurator();
        StartAssistant(metadata);
        WaitForIdle(); // starting 1C takes a while: the user may be back
        _cursor = Cursor.Position;
        Activate();
        OpenModule();
        PostMessageW(_main, 0x0050, IntPtr.Zero, LoadKeyboardLayoutW("00000419", 0)); // WM_INPUTLANGCHANGEREQUEST
        Thread.Sleep(300);

        string shots = Path.Combine(Root, "shots");
        Directory.CreateDirectory(shots);
        foreach (var old in Directory.GetFiles(shots, "*.png")) File.Delete(old);
        File.Delete(Path.Combine(Root, "assistant.log"));
        int failed = 0, total = 0;
        foreach (var s in scenarios)
        {
            if (s.Metadata != metadata)
            {
                StopAssistant();
                StartAssistant(metadata = s.Metadata);
                Activate();
            }
            total++;
            var errors = Play(s);
            if (errors.Count == 0) { Console.WriteLine($"ok   {s.Name}"); continue; }
            failed++;
            Console.WriteLine($"FAIL {s.Name}: {string.Join("; ", errors)}");
            try { Capture(Path.Combine(shots, $"{total:00}.png")); } catch (Exception ex) { Console.WriteLine("  скриншот: " + ex.Message); }
            lock (Lines) foreach (var l in Lines.Where(l => l.At >= _started).TakeLast(14)) Console.WriteLine("     " + l.Text);
        }
        int panelFailed = panel ? PanelRun(shots) : 0;
        Activate();
        Press(Keys.Escape);
        SetText("\n");
        if (panelFailed > 0) { Console.WriteLine($"E2E: провалов панели {panelFailed}; скриншоты: {shots}"); return 1; }
        if (total == 0) { Console.WriteLine("E2E: панель пройдена"); return 0; }
        Console.WriteLine(failed == 0 ? $"E2E: пройдено {total}" : $"E2E: провалов {failed} из {total}; скриншоты: {shots}");
        return failed == 0 && total > 0 ? 0 : 1;
    }

    private static void StartAssistant(bool metadata, bool panel = false)
    {
        string data = Path.Combine(Root, "data");
        if (Directory.Exists(data)) Directory.Delete(data, true);
        Directory.CreateDirectory(data);
        if (metadata) File.WriteAllText(Path.Combine(data, "settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new { MetadataPath = Path.Combine(Root, "src"), SidePanel = _withPanel }));
        else if (panel || _withPanel) File.WriteAllText(Path.Combine(data, "settings.json"), "{\"SidePanel\":true}");
        var info = new ProcessStartInfo(Environment.ProcessPath!, "-v")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
        };
        info.Environment[AppPaths.OverrideVariable] = data;
        var started = new ManualResetEventSlim();
        _assistant = Process.Start(info)!;
        _assistant.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (Lines) Lines.Add((Clock.ElapsedMilliseconds, e.Data));
            if (e.Data.Contains(" запущен.")) started.Set();
        };
        _assistant.BeginOutputReadLine();
        if (!started.Wait(15000)) throw new Stop("OneCAssist не запустился");
        if (metadata && !Until(10000, () => { lock (Lines) return Lines.Any(l => l.Text.Contains("метаданные загружены")); }))
            throw new Stop("выгрузка конфигурации не загрузилась");
    }

    private static void StopAssistant()
    {
        try { if (_assistant is { HasExited: false }) { _assistant.Kill(); _assistant.WaitForExit(3000); } } catch { }
        try { if (_assistant != null) File.AppendAllLines(Path.Combine(Root, "assistant.log"), Lines.ToArray().Select(l => l.Text)); } catch { }
        lock (Lines) Lines.Clear();
    }

    // ------------------------------------------------------------------ test Configurator

    private static IntPtr FindMain()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || ClassOf(h) != "V8TopLevelFrame") return true;
            var sb = new StringBuilder(256);
            Native.GetWindowText(h, sb, sb.Capacity);
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (!sb.ToString().EndsWith("- " + BaseTitle, StringComparison.Ordinal) || !EditorReader.IsOneCProcess(pid)) return true;
            found = h;
            _pid = (int)pid;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static void FindOrStartConfigurator()
    {
        if ((_main = FindMain()) != IntPtr.Zero) return;
        string db = Path.Combine(Root, "base");
        if (!File.Exists(Path.Combine(db, "1Cv8.1CD"))) throw new Stop("нет тестовой базы: запустите scripts/e2e-setup.ps1");
        var exe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .SelectMany(f => new[] { ("1cv8t", "1cv8t.exe"), ("1cv8", "1cv8.exe") }.Select(n => (Dir: Path.Combine(Environment.GetFolderPath(f), n.Item1), Exe: n.Item2)))
            .Where(p => Directory.Exists(p.Dir))
            .SelectMany(p => Directory.GetDirectories(p.Dir).Select(v => Path.Combine(v, "bin", p.Exe))).FirstOrDefault(File.Exists)
            ?? throw new Stop("платформа 1С не найдена");
        Process.Start(new ProcessStartInfo(exe, $"DESIGNER /F\"{db}\" /DisableStartupDialogs /DisableStartupMessages") { UseShellExecute = false });
        if (!Until(40000, () => (_main = FindMain()) != IntPtr.Zero)) throw new Stop("тестовый Конфигуратор не открылся");
        Thread.Sleep(1500);
    }

    private static AutomationElement? Find(string name, ControlType type) =>
        AutomationElement.FromHandle(_main).FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, type)));

    private static void OpenModule()
    {
        if (EditorReader.Read() != null) return;
        if (Find("Общие", ControlType.ListItem) == null)
        {
            Click(Find("Открыть конфигурацию", ControlType.Button) ?? throw new Stop("нет кнопки «Открыть конфигурацию»"), false);
            if (!Until(8000, () => Find("Общие", ControlType.ListItem) != null)) throw new Stop("дерево конфигурации не открылось");
        }
        foreach (string branch in new[] { "Общие", "Общие модули" })
        {
            AutomationElement? row = null;
            if (!Until(4000, () => (row = Find(branch, ControlType.ListItem)) != null)) throw new Stop("нет ветви " + branch);
            // 1C reports the state of a branch but does not implement Expand().
            var state = ((ExpandCollapsePattern)row!.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState;
            if (state == ExpandCollapseState.Expanded) continue;
            Click(row, false);
            Thread.Sleep(250);
            Press(Keys.Right);
            Thread.Sleep(500);
        }
        AutomationElement? module = null;
        if (!Until(4000, () => (module = Find(ModuleName, ControlType.ListItem)) != null)) throw new Stop("нет модуля " + ModuleName);
        Click(module!, true);
        if (!Until(8000, () => EditorReader.Read() != null)) throw new Stop("редактор модуля не открылся");
    }

    // ------------------------------------------------------------------ guarded input

    private static uint PidOf(IntPtr h) { Native.GetWindowThreadProcessId(h, out uint pid); return pid; }

    private static void Guard()
    {
        var now = Cursor.Position;
        if (Math.Abs(now.X - _cursor.X) + Math.Abs(now.Y - _cursor.Y) > 25) throw new Stop("пользователь двигает мышь");
        if (PidOf(Native.GetForegroundWindow()) != _pid || FindMain() != _main) throw new Stop("активно не окно тестовой базы");
    }

    private static void GuardEditor(DocumentId document)
    {
        Guard();
        if (!EditorReader.IsFocused(document)) throw new Stop("фокус ушёл из тестового модуля");
        Guard();
    }

    /// <summary>Takes the foreground only when nobody is using the computer.</summary>
    private static void Activate()
    {
        if (PidOf(Native.GetForegroundWindow()) != _pid)
        {
            WaitForIdle();
            _cursor = Cursor.Position;
        }
        for (int i = 0; i < 5 && PidOf(Native.GetForegroundWindow()) != _pid; i++)
        {
            // An unassigned key gives this process the right to change the foreground window.
            TextInserter.Press(0xE8);
            SetForegroundWindow(_main);
            Thread.Sleep(250);
        }
        Guard();
    }

    private static void Click(AutomationElement element, bool twice)
    {
        Guard();
        var r = element.Current.BoundingRectangle;
        var p = new Point((int)(r.X + Math.Min(40, r.Width / 2)), (int)(r.Y + r.Height / 2));
        if (r.IsEmpty || PidOf(WindowFromPoint(p)) != _pid) throw new Stop("точка щелчка закрыта другим окном");
        SetCursorPos(p.X, p.Y);
        _cursor = p;
        var down = new Native.INPUT { type = 0, U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = 2 } } };
        var up = new Native.INPUT { type = 0, U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = 4 } } };
        var all = twice ? new[] { down, up, down, up } : new[] { down, up };
        Native.SendInput((uint)all.Length, all, Marshal.SizeOf<Native.INPUT>());
    }

    // No marker: OneCAssist must treat these keys as typed by a person.
    private static void Press(Keys key, bool shift = false, bool ctrl = false, bool alt = false)
    {
        Guard();
        var list = new List<Native.INPUT>();
        void Add(Keys k, bool up)
        {
            bool extended = k is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Delete or Keys.PageUp or Keys.PageDown;
            list.Add(new Native.INPUT { type = Native.INPUT_KEYBOARD, U = new Native.InputUnion { ki = new Native.KEYBDINPUT
                { wVk = (ushort)k, dwFlags = (up ? Native.KEYEVENTF_KEYUP : 0) | (extended ? 1u : 0) } } });
        }
        if (ctrl) Add(Keys.ControlKey, false);
        if (alt) Add(Keys.LMenu, false);
        if (shift) Add(Keys.ShiftKey, false);
        Add(key, false);
        Add(key, true);
        if (shift) Add(Keys.ShiftKey, true);
        if (alt) Add(Keys.LMenu, true);
        if (ctrl) Add(Keys.ControlKey, true);
        Native.SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<Native.INPUT>());
    }

    /// <summary>Types with the layout of the 1C window. {TAB}, {ESC}, {BACK}, {ENTER}, {DOWN}, {LEFT} press keys, {300} waits.</summary>
    private static void Type(string text, int delay)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '{' && text.IndexOf('}', i) is var end and > 0)
            {
                string name = text[(i + 1)..end];
                i = end;
                if (int.TryParse(name, out int wait)) { Thread.Sleep(wait); continue; }
                if (name == "CTRL+Z") { Press(Keys.Z, ctrl: true); Thread.Sleep(delay); continue; }
                if (name == "CTRL+SPACE") { Press(Keys.Space, ctrl: true); Thread.Sleep(delay); continue; }
                Press(name switch
                {
                    "TAB" => Keys.Tab, "ESC" => Keys.Escape, "BACK" => Keys.Back, "ENTER" => Keys.Enter,
                    "DOWN" => Keys.Down, "UP" => Keys.Up, "LEFT" => Keys.Left, "RIGHT" => Keys.Right, "END" => Keys.End,
                    _ => throw new InvalidOperationException(name),
                });
            }
            else
            {
                var layout = Native.GetKeyboardLayout(Native.GetWindowThreadProcessId(_main, out _));
                short code = VkKeyScanExW(text[i], layout);
                if (code == -1) throw new Stop($"символа '{text[i]}' нет в текущей раскладке");
                Press((Keys)(code & 0xFF), (code & 0x100) != 0);
            }
            Thread.Sleep(delay);
        }
    }

    private static TextPattern? _editor; // stays readable while the 1C list has the focus
    private static string Text() => _editor?.DocumentRange.GetText(-1).Replace("\r\n", "\n").Replace('\r', '\n') ?? "";

    /// <summary>Replaces the module text; '|' marks the caret.</summary>
    private static void SetText(string text)
    {
        for (int i = 0; i < 4 && EditorReader.Read() == null; i++) { Press(Keys.Escape); Thread.Sleep(200); }
        if (EditorReader.Read() is not { } editor) throw new Stop("фокус не в редакторе модуля");
        _editor = editor.Pattern;
        int caret = text.IndexOf('|');
        if (caret >= 0) text = text.Remove(caret, 1); else caret = text.Length;
        string? problem = "не удалось подготовить текст модуля";
        (ClipboardSwap.Saved saved, uint stamp)? after = null;
        ClipboardSwap.OnSta(() =>
        {
            var saved = ClipboardSwap.Save(); // may take long: the owner of the clipboard renders its formats
            if (!saved.Ok) return false;
            uint stamp = ClipboardSwap.SetText(text.Replace("\n", "\r\n"), saved);
            if (stamp == 0) return false;
            try
            {
                // Checked before each chord: these two would replace the whole text of another program.
                GuardEditor(editor.Document);
                TextInserter.Chord(TextInserter.VK_CONTROL, 0x41);
                GuardEditor(editor.Document);
                if (!ClipboardSwap.Unchanged(stamp)) return false;
                TextInserter.Chord(TextInserter.VK_CONTROL, TextInserter.VK_V);
                if (Until(2000, () => Text().TrimEnd('\n') == text.TrimEnd('\n'))) problem = null;
            }
            catch (Stop s) { problem = s.Message; }
            finally { after = (saved, stamp); }
            return true;
        });
        // Not inside OnSta: the thread that owns the clipboard has to end first, or it blocks the new owner.
        if (after is { } back) ClipboardSwap.Restore(back.saved, back.stamp);
        if (problem != null) throw new Stop(problem);
        int line = text[..caret].Count(c => c == '\n'), col = caret - (text[..caret].LastIndexOf('\n') + 1);
        if (!EditorReader.Select(editor.Pattern, line, col, line, col, null)) throw new Stop("не удалось поставить каретку");
    }

    // ------------------------------------------------------------------ observation

    private static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }

    private readonly record struct Seen(Rectangle Own, Rectangle Native, bool Hint);

    private static Seen Look()
    {
        Rectangle own = default, native = default;
        bool hint = false;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            uint pid = PidOf(h);
            if (pid != _pid && pid != _assistant!.Id) return true;
            GetWindowRect(h, out var r);
            var rect = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            if (pid == _pid)
            {
                // The one-line tooltip of 1C has the same class; a list is taller.
                if (ClassOf(h) == "V8NewLocalFrameBaseWnd" && NativeCompletion.IsListStyle(GetWindowLongW(h, -16)) && rect.Height > 40) native = rect;
                return true;
            }
            var sb = new StringBuilder(64);
            Native.GetWindowText(h, sb, sb.Capacity);
            if (sb.ToString() == "OneCAssist.PopupForm") own = rect;
            else if (sb.ToString() == "OneCAssist.HintForm") hint = true;
            return true;
        }, IntPtr.Zero);
        return new(own, native, hint);
    }

    private static long _started;

    private static List<string> Play(Scenario s)
    {
        var errors = new List<string>();
        SetText(s.Module);
        Thread.Sleep(s.Settle);
        _started = Clock.ElapsedMilliseconds;

        long both = 0, bothMax = 0, firstOwn = -1;
        int blinks = 0;
        bool stop = false, wasOwn = false;
        Seen last = default;
        long typed = long.MaxValue;
        var watcher = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                last = Look();
                long now = Clock.ElapsedMilliseconds;
                bool own = !last.Own.IsEmpty, native = !last.Native.IsEmpty;
                if (own && native) { if (both == 0) both = now; bothMax = Math.Max(bothMax, now - both); } else both = 0;
                if (now >= Volatile.Read(ref typed))
                {
                    if (own && firstOwn < 0) firstOwn = now - typed;
                    if (wasOwn && !own) blinks++;
                    wasOwn = own;
                }
                Thread.Sleep(8);
            }
        }) { IsBackground = true };
        watcher.Start();
        try
        {
            Type(s.Keys, s.Delay);
            Volatile.Write(ref typed, Clock.ElapsedMilliseconds);
            Thread.Sleep(s.After);
        }
        finally { Volatile.Write(ref stop, true); watcher.Join(); }

        string shown;
        lock (Lines) shown = Lines.LastOrDefault(l => l.At >= _started && l.Text.Contains("показан список [")).Text ?? "";
        bool ownNow = !last.Own.IsEmpty, nativeNow = !last.Native.IsEmpty;
        if (bothMax > 60) errors.Add($"два списка рядом {bothMax} мс");
        if (s.List == true && !ownNow) errors.Add(nativeNow ? "остался список 1С вместо нашего" : "нет списка");
        if (s.Hint != null)
            lock (Lines)
                if (!last.Hint || !Lines.Any(l => l.At >= _started && l.Text.Contains("показана проблема") && l.Text.Contains(s.Hint))) errors.Add($"не показана ошибка {s.Hint}");
        if (s.Native == true && !nativeNow) errors.Add("нет списка 1С");
        if (s.List == false && ownNow) errors.Add("лишний список");
        if (s.List == true && blinks > 0) errors.Add($"список мигнул {blinks} раз");
        if (s.List == true && firstOwn > 700) errors.Add($"список появился через {firstOwn} мс");
        foreach (string item in s.Items)
            if (!shown.Contains(item, StringComparison.OrdinalIgnoreCase)) errors.Add($"нет варианта {item}");
        if (s.Text != null && Text() is var text && !text.Contains(s.Text, StringComparison.Ordinal))
            errors.Add($"ожидался текст «{s.Text}», в модуле «{text.Trim()}»");
        return errors;
    }

    private static void Capture(string file)
    {
        GetWindowRect(_main, out var r);
        Capture(file, Rectangle.FromLTRB(r.L, r.T, r.R, r.B));
    }

    private static void Capture(string file, Rectangle r)
    {
        using var bmp = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.X, r.Y, 0, 0, bmp.Size);
        bmp.Save(file, ImageFormat.Png);
    }

    private static bool Until(int ms, Func<bool> done)
    {
        for (long end = Environment.TickCount64 + ms; ;)
        {
            if (done()) return true;
            if (Environment.TickCount64 > end) return false;
            Thread.Sleep(40);
        }
    }
}
