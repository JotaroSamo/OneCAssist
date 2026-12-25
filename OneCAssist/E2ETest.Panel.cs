using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using OneCAssist.UI;

namespace OneCAssist;

/// <summary>The side panel beside the real Configurator window of the test base.</summary>
internal static partial class E2ETest
{
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool paint);

    private const string PanelText = "Процедура Первая()\n\tА = 1;\n\tСообщить(А);;\nКонецПроцедуры\n\nПроцедура Вторая()\n\tБ = 2;\n\tСообщить(Б);\nКонецПроцедуры\n\nПроцедура Третья()\n\tВ = 3;|\n\tСообщить(В);\nКонецПроцедуры\n";

    private static Rectangle WindowRect(IntPtr h) { GetWindowRect(h, out var r); return Rectangle.FromLTRB(r.L, r.T, r.R, r.B); }
    private static Rectangle MainFrame() { DwmGetWindowAttribute(_main, 9, out var r, 16); return Rectangle.FromLTRB(r.L, r.T, r.R, r.B); }

    private static Rectangle Panel(out IntPtr window)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || PidOf(h) != _assistant!.Id) return true;
            var sb = new StringBuilder(64);
            Native.GetWindowText(h, sb, sb.Capacity);
            if (sb.ToString() != "OneCAssist.PanelForm") return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        window = found;
        return found == IntPtr.Zero ? default : WindowRect(found);
    }

    private static bool Beside(int width)
    {
        bool Now() => BesideNow(width);
        // Both windows move for a moment: the place counts when it lasts.
        return Until(3000, () => { if (!Now()) return false; Thread.Sleep(250); return Now(); });
    }

    private static bool BesideNow(int width)
    {
        var p = Panel(out _);
        var m = MainFrame();
        var screen = Screen.FromHandle(_main).WorkingArea;
        return Math.Abs(p.Width - width) <= 1 && Math.Abs(p.Left - m.Right) <= 1 && p.Right <= screen.Right + 1 &&
            (!IsZoomed(_main) || p.Right >= screen.Right - 1);
    }

    /// <summary>A click at a point of the panel; the test Configurator must stay in front.</summary>
    private static void ClickPanel(int x, int y)
    {
        Guard();
        var r = Panel(out var window);
        var p = new Point(x >= 0 ? r.Left + x : r.Right + x, r.Top + y);
        if (window == IntPtr.Zero || WindowFromPoint(p) != window) throw new Stop("панель закрыта другим окном");
        SetCursorPos(p.X, p.Y);
        _cursor = p;
        Thread.Sleep(60);
        Guard();
        if (WindowFromPoint(p) != window) throw new Stop("панель сдвинулась");
        var down = new Native.INPUT { type = 0, U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = 2 } } };
        var up = new Native.INPUT { type = 0, U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = 4 } } };
        Native.SendInput(2, new[] { down, up }, Marshal.SizeOf<Native.INPUT>());
    }

    private static bool CaretIn(string method) => Until(2500, () =>
        EditorReader.Read() is { } s && (s.Before + s.After).Contains(method) && s.After.StartsWith(method, StringComparison.Ordinal));

    private static bool Logged(string text, long since) => Until(4000, () => { lock (Lines) return Lines.Exists(l => l.At >= since && l.Text.Contains(text)); });

    private static int PanelRun(string shots)
    {
        int failed = 0, shot = 0;
        void Expect(bool ok, string name)
        {
            Console.WriteLine((ok ? "ok   " : "FAIL ") + name);
            if (ok) return;
            failed++;
            Console.WriteLine($"     окно 1С {MainFrame()}, панель {Panel(out _)}");
            Capture(Path.Combine(shots, $"panel-{++shot}.png"), Screen.FromHandle(_main).Bounds);
            lock (Lines) foreach (var l in Lines.GetRange(Math.Max(0, Lines.Count - 12), Math.Min(12, Lines.Count))) Console.WriteLine("     " + l.Text);
        }

        StopAssistant();
        ShowWindowAsync(_main, 9);
        Thread.Sleep(600);
        // The dock itself on the real window: the width comes back exactly.
        foreach (int state in new[] { 9, 3 })
        {
            ShowWindowAsync(_main, state);
            Thread.Sleep(600);
            Activate();
            var before = WindowRect(_main);
            var dock = new PanelDock();
            var screen = Screen.FromHandle(_main).WorkingArea;
            Rectangle place = default;
            for (int i = 0; i < 20; i++) { place = dock.Tick(352, false).Bounds; Thread.Sleep(50); }
            Expect(Math.Abs(place.Left - MainFrame().Right) <= 1 && place.Right <= screen.Right + 1, $"панель: место рядом с окном, {(state == 3 ? "развёрнуто" : "обычное")}");
            dock.Release();
            Thread.Sleep(600);
            Expect(WindowRect(_main) == before && IsZoomed(_main) == (state == 3), $"панель: ширина окна 1С возвращается, {(state == 3 ? "развёрнуто" : "обычное")}");
        }

        // The user closes the panel at a bad moment: the normal size must still come back. The window is put at the edge
        // of the screen, so it has to be narrowed.
        ShowWindowAsync(_main, 9);
        Thread.Sleep(500);
        var usual = WindowRect(_main);
        var area = Screen.FromHandle(_main).WorkingArea;
        var wide = new Rectangle(area.Right - 1300, usual.Top, 1300, usual.Height);
        foreach (string moment in new[] { "сразу", "окно свёрнуто", "окно развёрнуто", "после переноса" })
        {
            MoveWindow(_main, wide.X, wide.Y, wide.Width, wide.Height, true);
            Thread.Sleep(300);
            Activate();
            var dock = new PanelDock();
            for (int i = 0; i < (moment == "сразу" ? 1 : 14); i++) { dock.Tick(352, false); Thread.Sleep(moment == "сразу" ? 0 : 50); }
            if (moment != "сразу") Expect(WindowRect(_main).Width < wide.Width - 300, $"панель: окно у края экрана сузилось ({moment})");
            if (moment == "окно свёрнуто") { ShowWindowAsync(_main, 6); Thread.Sleep(500); }
            if (moment == "окно развёрнуто") { ShowWindowAsync(_main, 3); for (int i = 0; i < 20; i++) { dock.Tick(352, false); Thread.Sleep(50); } }
            if (moment == "после переноса")
            {
                MoveWindow(_main, area.Left + 40, wide.Y, WindowRect(_main).Width, wide.Height, true);
                for (int i = 0; i < 14; i++) { dock.Tick(352, false); Thread.Sleep(50); }
            }
            dock.Release();
            Thread.Sleep(600);
            if (moment == "окно развёрнуто") Expect(IsZoomed(_main) && MainFrame().Right >= area.Right, "панель: развёрнутое окно снова во весь экран");
            ShowWindowAsync(_main, 9);
            Thread.Sleep(600);
            Expect(WindowRect(_main).Size == wide.Size, $"панель: ширина возвращается, панель закрыта ({moment})");
        }
        MoveWindow(_main, usual.X, usual.Y, usual.Width, usual.Height, true);
        ShowWindowAsync(_main, 3);
        Thread.Sleep(500);
        Activate();

        long start = Clock.ElapsedMilliseconds;
        StartAssistant(false, panel: true);
        Activate();
        Expect(Beside(352), "панель: рядом с развёрнутым окном, код не закрыт");
        SetText(PanelText);
        Press(Keys.Right); // a key tells the assistant that the text is new
        Expect(Logged("панель: методов 3, проблем 1", start), "панель: методы и проблемы модуля");
        Capture(Path.Combine(shots, "panel.png"), Screen.FromHandle(_main).Bounds);

        string text = Text();
        ClickPanel(60, 105);
        Expect(CaretIn("Первая") && Text() == text, "панель: щелчок по методу ставит курсор");
        Press(Keys.P, ctrl: true, alt: true);
        Thread.Sleep(300);
        Type("Втор{200}{ENTER}", 60);
        Expect(CaretIn("Вторая") && Text() == text, "панель: поиск с клавиатуры не меняет модуль");
        Press(Keys.P, ctrl: true, alt: true);
        Thread.Sleep(300);
        Type("Пер{200}{ESC}", 60);
        Thread.Sleep(300);
        Expect(CaretIn("Вторая") && Text() == text, "панель: Esc возвращает в редактор без перехода");

        if (Find("Общие", ControlType.ListItem) is { } tree)
        {
            Click(tree, false);
            Thread.Sleep(500);
            ClickPanel(60, 105);
            Expect(CaretIn("Первая"), "панель: переход, когда курсор был в дереве конфигурации");
        }

        if (Find("ТестСервер", ControlType.ListItem) is { } other)
        {
            // This module is only read. The robot types again after its own module is back.
            var own = EditorReader.Read()!.Document;
            long opened = Clock.ElapsedMilliseconds;
            Click(other, true);
            Expect(Until(6000, () => EditorReader.Read() is { } s && !s.Document.Matches(own)) && Logged("панель: методов", opened), "панель: показывает второй открытый модуль");
            opened = Clock.ElapsedMilliseconds;
            Click(Find(ModuleName, ControlType.ListItem)!, true);
            if (!Until(6000, () => EditorReader.Read() is { } s && s.Document.Matches(own))) throw new Stop("тестовый модуль не вернулся");
            Expect(Logged("панель: методов 3", opened), "панель: возвращается к первому модулю");
            ClickPanel(60, 139);
            Expect(CaretIn("Вторая") && Text() == text, "панель: переход после смены модулей");
        }

        ClickPanel(190, 21);
        Thread.Sleep(400);
        Capture(Path.Combine(shots, "panel-problems.png"), Screen.FromHandle(_main).Bounds);
        ClickPanel(70, 147);
        Expect(Until(3000, () => Text().Contains("Сообщить(А);\n") && !Text().Contains(";;")), "панель: исправление кнопкой");
        Expect(Logged("панель: методов 3, проблем 0", start), "панель: исправленная проблема уходит из списка");

        // a target far outside the screen: 1C has to scroll to it
        long far = Clock.ElapsedMilliseconds;
        SetText("|" + string.Concat(System.Linq.Enumerable.Range(1, 300).Select(i => $"Процедура Метод{i}()\n\tСообщить({i});\nКонецПроцедуры\n\n")));
        Press(Keys.Right);
        Expect(Logged("панель: методов 300", far), "панель: 300 методов");
        string longText = Text();
        Press(Keys.P, ctrl: true, alt: true);
        Thread.Sleep(300);
        Type("Метод287{200}{ENTER}", 40);
        Expect(CaretIn("Метод287") && Until(1500, () => EditorReader.Read() is { CaretRect.IsEmpty: false }) && Text() == longText, "панель: переход далеко вниз прокручивает модуль");

        ClickPanel(-24, 21);
        Expect(Beside(45), "панель: сворачивается в полоску, окно 1С шире");
        Press(Keys.P, ctrl: true, alt: true);
        Expect(Beside(352), "панель: Ctrl+Alt+P разворачивает");
        Press(Keys.P, ctrl: true, alt: true);
        Expect(Beside(45), "панель: повторное Ctrl+Alt+P сворачивает");
        ClickPanel(22, 66);
        Expect(Beside(352), "панель: значок на полоске открывает вкладку");

        ShowWindowAsync(_main, 6);
        Expect(Until(2000, () => Panel(out _).IsEmpty), "панель: прячется вместе с окном 1С");
        ShowWindowAsync(_main, 9);
        Thread.Sleep(500);
        Activate();
        Expect(Beside(352), "панель: возвращается после сворачивания окна 1С");
        ShowWindowAsync(_main, 9);
        Thread.Sleep(500);
        Expect(Beside(352), "панель: рядом с обычным окном");

        StopAssistant();
        ShowWindowAsync(_main, 3);
        Thread.Sleep(300);
        ShowWindowAsync(_main, 9);
        Thread.Sleep(300);
        return failed;
    }
}
