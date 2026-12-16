using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using OneCAssist.Completion;
using OneCAssist.Metadata;
using OneCAssist.UI;

namespace OneCAssist;

/// <summary>
/// Glue: keyboard hook (UI thread) -> worker thread (UIA reads, module model, ranking, signature help)
/// -> popup, doc panel and parameter info (UI thread).
/// UIA calls are cross-process and take tens of ms, so they never run inside the hook callback.
/// </summary>
internal sealed class Assistant : ApplicationContext
{
    private sealed record RefreshResult(int Seq, bool Open, Rectangle Caret, List<Suggestion> Items,
        string Prefix, int CharWidth, SignatureInfo? Signature);

    private enum Command { Format, Definition, Usages, Structure, Problems, Rename, DocComment, Back }

    private sealed record AcceptJob(string Insert, string Text, bool ReplaceWord, string ShownPrefix, Snippets.Snippet? Snippet, ushort ReplayVk);

    private readonly KeyboardHook _hook;
    private readonly MouseHook? _mouse;
    private string _shownPrefix = "";      // prefix the visible list was computed for (UI thread)
    private readonly PopupForm _popup = new();
    private readonly DocForm _doc = new();
    private readonly SignatureForm _sig = new();
    private readonly PopupForm _nav = new();   // navigation list: structure, usages, problems (UI thread)
    private List<NavItem> _navItems = new();
    private string _navTitle = "", _navFilter = "";
    private TrayMenu? _menu;
    private readonly HintForm _hint = new();  // problem of the caret line (UI thread)
    private QuickFix? _hintFix;
    private int _hintLine = -1;
    private string _hintMessage = "";
    private int _hintGen;                     // bumped by keys and clicks: drops hints computed before them
    private bool _peekOpen;                   // _doc shows another module's method (Ctrl+Alt+B): any key closes it
    // rename input in the navigation window (UI thread)
    private bool _renaming, _renameFresh;
    private string _renameWord = "", _renameScope = "";
    private int? _renameLine;
    private int _renameCol, _renameCount;
    private bool _renameExported;
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _stateTimer;
    private readonly Dictionary<TrayState, Icon> _icons = new();
    private TrayState _trayState = (TrayState)(-1);
    private readonly CompletionEngine _engine;
    private readonly Settings _settings = Settings.Load();
    private UiFonts? _fonts;

    // worker state (guarded by _lock)
    private readonly object _lock = new();
    private readonly AutoResetEvent _signal = new(false);
    private bool _pendingRefresh, _pendingOpen, _pendingForced;
    private int _pendingSeq;                // seq of the pending request (not the latest seq: see HidePopup)
    private AcceptJob? _pendingAccept;
    private Command? _pendingCommand;       // hotkey command for the worker (guarded by _lock)
    private NavItem? _pendingGoto;          // jump to a place in the module (guarded by _lock)
    private int _pendingCmdSeq;             // _seq when the command/jump was requested: stale if the user typed since
    private (string word, int? line, int col, string name)? _pendingRename;  // guarded by _lock
    private (int line, string message)? _pendingFix;                         // Alt+Enter, guarded by _lock
    private List<Problem>? _problems;        // problems of _checkedModel (worker)
    private volatile bool _caretCheck;       // the caret may have moved: look for a problem on its line (set by hooks)
    private long _keyTicksIndexed;           // _lastKeyTicks at the last idle reindex (worker)
    private readonly List<(int line, int col)> _back = new(); // positions before jumps, for Ctrl+Alt+← (worker)
    private int _problemCount = -1;          // problems in the current module (UI thread), -1 = unknown
    private ModuleModel? _checkedModel;      // model the problem count belongs to (worker)
    private DateTime _snippetsStamp = DateTime.MinValue; // last write time of the user's snippets file (worker)
    private int _seq;                       // bumped on every request/hide; stale results are dropped
    private volatile bool _stopping;
    private readonly Thread _worker;
    private DateTime _indexedAt = DateTime.MinValue;
    private long _lastKeyTicks;             // Environment.TickCount64 of the last keystroke in 1C
    private bool _dirty;                    // text may have changed since the last indexing (worker)
    private string? _pendingMetadata;       // folder to load metadata from ("" = unload), guarded by _lock
    private string _mdStatus = "не загружены";  // UI thread
    private MetadataIndex? _loadedMetadata;  // finished background load waiting for the worker (guarded by _lock)
    private bool _metadataReady;             // _loadedMetadata (possibly null = unload) must be applied
    private int _metadataGen;                // newer load request wins
    // template expansion: keys typed meanwhile are held and replayed afterwards (guarded by _typeAhead)
    private volatile bool _expanding;
    private readonly List<(Keys vk, bool shift)> _typeAhead = new();

    public Assistant()
    {
        _engine = new CompletionEngine(Path.Combine(AppContext.BaseDirectory, "extra-words.txt"), UsageStats.DefaultPath);
        _ = _popup.Handle; // create handles now so BeginInvoke works before the first Show
        _ = _doc.Handle;
        _ = _sig.Handle;
        _ = _nav.Handle;
        _ = _hint.Handle;
        _popup.ItemClicked += Accept;
        _nav.ItemClicked += s => NavAccept(s);
        _popup.SelectionChanged += () => _popup.BeginInvoke(UpdateDoc); // keep text measuring out of the hook callback
        ApplyStyle();

        _hook = new KeyboardHook { KeyDown = OnKeyDown };
        try { _mouse = new MouseHook { Event = OnMouse }; }
        catch (Exception ex) { Log.Write("mouse hook unavailable: " + ex.Message); }

        foreach (TrayState s in Enum.GetValues(typeof(TrayState))) _icons[s] = TrayIcons.Create(s);
        _menu = BuildMenu();
        _menu.ApplyTheme(Theme.ByName(_settings.Theme));
        _tray = new NotifyIcon { Visible = true, ContextMenuStrip = _menu.Strip };
        _tray.DoubleClick += (_, _) => ToggleEnabled();
        UpdateTrayState();
        _tray.ShowBalloonTip(2500, "OneCAssist запущен",
            "Подсказки работают в редакторе модулей Конфигуратора. Меню — правой кнопкой по иконке.", ToolTipIcon.Info);

        _stateTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _stateTimer.Tick += (_, _) => UpdateTrayState();
        _stateTimer.Start();

        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "uia-worker" }; // MTA by default
        _worker.Start();
        Autostart.RefreshPath();
        if (_settings.MetadataPath.Length > 0) LoadMetadata(_settings.MetadataPath);
        Log.Write($"OneCAssist {Program.Version} запущен. Ctrl+Alt+Space — вызвать вручную. Двойной клик по иконке — пауза.");
    }

    // ------------------------------------------------------------------ tray

    private TrayMenu BuildMenu()
    {
        var m = new TrayMenu();
        m.Header("OneCAssist " + Program.Version, StatusText);
        var root = m.Strip.Items;
        m.Toggle(root, "Подсказки включены", () => _settings.Enabled, _ => ToggleEnabled(), "двойной клик");
        m.Separator(root);

        var look = m.Sub(root, "Внешний вид").DropDownItems;
        var themes = m.Sub(look, "Тема").DropDownItems;
        foreach (var t in Theme.All)
        {
            var name = t.Name;
            m.Choice(themes, name, () => _settings.Theme == name, () => { _settings.Theme = name; Changed(); });
        }
        var sizes = m.Sub(look, "Размер шрифта и окон").DropDownItems;
        foreach (var sz in new[] { 6f, 7f, 8f, 9f, 10f, 11f, 12f, 14f, 16f })
        {
            var v = sz;
            string label = v + " pt" + (v == 10f ? " — по умолчанию" : v <= 7f ? " — компактно" : "");
            m.Choice(sizes, label, () => Math.Abs(_settings.FontSize - v) < 0.1, () => { _settings.FontSize = v; Changed(); });
        }
        var rows = m.Sub(look, "Строк в списке").DropDownItems;
        foreach (var n in new[] { 5, 7, 10, 12, 15, 20 })
        {
            int r = n;
            m.Choice(rows, r.ToString(), () => _settings.ListRows == r, () => { _settings.ListRows = r; Changed(); });
        }
        m.Separator(look);
        m.Toggle(look, "Подсказка клавиш под списком", () => _settings.ShowFooter, v => { _settings.ShowFooter = v; Changed(); });

        var compl = m.Sub(root, "Автодополнение").DropDownItems;
        m.Toggle(compl, "Панель описания", () => _settings.ShowDocs, v => { _settings.ShowDocs = v; Changed(); }, "Ctrl+Q");
        m.Toggle(compl, "Подсказка параметров при вводе «(»", () => _settings.ShowSignature, v => { _settings.ShowSignature = v; Changed(); });
        m.Toggle(compl, "Enter тоже вставляет", () => _settings.AcceptOnEnter, v => { _settings.AcceptOnEnter = v; Changed(); });
        m.Toggle(compl, "Скобки у методов", () => _settings.InsertParens, v => { _settings.InsertParens = v; Changed(); });
        m.Separator(compl);
        m.Toggle(compl, "Шаблоны и постфиксы (Если…, Массив.дк)", () => _settings.Snippets, v => { _settings.Snippets = v; Changed(); }, "Tab");
        m.Action(compl, "Свои шаблоны… (открыть файл)", OpenUserSnippets);

        m.Separator(compl);
        m.Toggle(compl, "Проблема строки над курсором", () => _settings.ShowProblemHint, v => { _settings.ShowProblemHint = v; if (!v) HideHint(); Changed(); }, "Alt+Enter");

        var fmt = m.Sub(root, "Форматирование кода").DropDownItems;
        m.Info(fmt, () => "Метод под курсором или выделение", "Ctrl+Alt+F");
        m.Separator(fmt);
        m.Toggle(fmt, "Регистр ключевых слов (если → Если)", () => _settings.KeywordCase, v => { _settings.KeywordCase = v; Changed(); });
        m.Toggle(fmt, "Выравнивать «=» в блоках присваиваний", () => _settings.AlignAssignments, v => { _settings.AlignAssignments = v; Changed(); });

        var md = m.Sub(root, "Метаданные конфигурации").DropDownItems;
        m.Info(md, () => "Состояние: " + _mdStatus);
        m.Separator(md);
        m.Action(md, "Указать папку выгрузки…", ChooseMetadataFolder);
        m.EnabledWhen(m.Action(md, "Перечитать", () => LoadMetadata(_settings.MetadataPath)), () => _settings.MetadataPath.Length > 0);
        m.EnabledWhen(m.Action(md, "Не использовать", () => { _settings.MetadataPath = ""; LoadMetadata(""); Changed(); }), () => _settings.MetadataPath.Length > 0);

        var keys = m.Sub(root, "Горячие клавиши").DropDownItems;
        m.Info(keys, () => "Вызвать список подсказок", "Ctrl+Alt+Space");
        m.Info(keys, () => "Форматировать метод / выделение", "Ctrl+Alt+F");
        m.Info(keys, () => "Перейти к определению", "Ctrl+Alt+B");
        m.Info(keys, () => "Найти использования", "Ctrl+Alt+U");
        m.Info(keys, () => "Структура модуля (методы)", "Ctrl+Alt+M");
        m.Info(keys, () => "Назад (после перехода)", "Ctrl+Alt+←");
        m.Info(keys, () => "Переименовать", "Ctrl+Alt+R");
        m.Info(keys, () => "Описание метода (комментарий)", "Ctrl+Alt+D");
        m.Info(keys, () => "Проблемы в модуле", "Ctrl+Alt+E");
        m.Info(keys, () => "Исправить проблему строки", "Alt+Enter");
        m.Info(keys, () => "Описание вкл/выкл (в списке)", "Ctrl+Q");

        m.Separator(root);
        m.Toggle(root, "Запускать вместе с Windows", () => Autostart.IsEnabled, v =>
        {
            if (!Autostart.Set(v))
                _tray.ShowBalloonTip(3000, "OneCAssist", "Не удалось изменить автозапуск (подробности в логе).", ToolTipIcon.Warning);
            Changed();
        });
        m.EnabledWhen(m.Action(root, "Открыть лог", () => { try { Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); } catch { } }),
            () => File.Exists(Log.FilePath));
        m.Action(root, "Выход", ExitThread);
        m.Strip.Opening += (_, _) => m.Refresh();
        return m;
    }

    private string StatusText()
    {
        if (!_settings.Enabled) return "● На паузе";
        if (_trayState != TrayState.Active) return "● Ждёт Конфигуратор";
        return _problemCount > 0 ? $"● Активен · проблем в модуле: {_problemCount}" : "● Активен";
    }

    private void OpenUserSnippets()
    {
        try
        {
            string path = Snippets.UserFile;
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Snippets.UserFileSample, new System.Text.UTF8Encoding(true));
            }
            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("шаблоны пользователя: " + ex.Message); }
    }

    private void ChooseMetadataFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Папка выгрузки конфигурации в файлы (Конфигурация → Выгрузить конфигурацию в файлы), где лежит Configuration.xml",
            UseDescriptionForTitle = true,
            SelectedPath = _settings.MetadataPath,
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (!File.Exists(Path.Combine(dlg.SelectedPath, "Configuration.xml")))
        {
            _tray.ShowBalloonTip(4000, "OneCAssist", "В папке нет Configuration.xml. Нужна выгрузка «Конфигурация → Выгрузить конфигурацию в файлы».", ToolTipIcon.Warning);
            return;
        }
        _settings.MetadataPath = dlg.SelectedPath;
        Changed();
        LoadMetadata(dlg.SelectedPath);
    }

    private void LoadMetadata(string path)
    {
        _mdStatus = path.Length == 0 ? "не загружены" : "загрузка…";
        lock (_lock) _pendingMetadata = path;
        _signal.Set();
    }

    private void MetadataLoaded(string status, bool ok)
    {
        _mdStatus = status;
        Changed();
        if (ok) _tray.ShowBalloonTip(2500, "OneCAssist", "Метаданные: " + status, ToolTipIcon.Info);
    }

    private void Changed()
    {
        _settings.Save();
        ApplyStyle();
        _menu?.Refresh();
        UpdateTrayState(force: true);
    }

    private void ToggleEnabled()
    {
        _settings.Enabled = !_settings.Enabled;
        if (!_settings.Enabled) HideAll();
        Changed();
    }

    private void ApplyStyle()
    {
        var theme = Theme.ByName(_settings.Theme);
        var old = _fonts;
        _fonts = new UiFonts(_settings.FontSize);
        _popup.Rows = _settings.ListRows;
        _popup.ShowFooter = _settings.ShowFooter;
        _popup.ApplyStyle(theme, _fonts);
        _popup.AcceptOnEnter = _settings.AcceptOnEnter;
        _engine.UseSnippets = _settings.Snippets;
        _doc.ApplyStyle(theme, _fonts);
        _sig.ApplyStyle(theme, _fonts);
        _nav.Rows = Math.Clamp(_settings.ListRows + 4, 8, 20);
        _nav.ShowFooter = true;
        _nav.ApplyStyle(theme, _fonts);
        _hint.ApplyStyle(theme, _fonts);
        _menu?.ApplyTheme(theme);
        old?.Dispose();
        HideAll();
    }

    private void UpdateTrayState(bool force = false)
    {
        var state = !_settings.Enabled ? TrayState.Disabled
            : EditorReader.IsConfiguratorForeground(out _) ? TrayState.Active : TrayState.Idle;
        if (!force && state == _trayState) return;
        _trayState = state;
        _tray.Icon = _icons[state];
        _tray.Text = state switch
        {
            TrayState.Active when _problemCount > 0 => $"OneCAssist {Program.Version} — активен · проблем: {_problemCount} (Ctrl+Alt+E)",
            TrayState.Active => $"OneCAssist {Program.Version} — активен в Конфигураторе",
            TrayState.Idle => $"OneCAssist {Program.Version} — ждёт Конфигуратор",
            _ => $"OneCAssist {Program.Version} — на паузе",
        };
        if (state != TrayState.Active) HideAll();
        _menu?.Refresh();
    }

    // ------------------------------------------------------------------ UI thread (hook callback)

    private bool OnKeyDown(Keys vk)
    {
        if (!_settings.Enabled) return false;
        if (!EditorReader.IsConfiguratorForeground(out _)) { HideAll(); return false; }

        bool ctrl = Native.IsDown(Native.VK_CONTROL), alt = Native.IsDown(Native.VK_MENU);
        bool win = Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN);
        bool shift = Native.IsDown(Native.VK_SHIFT);
        bool plain = !ctrl && !alt && !win && !shift;

        if (_expanding)
        {
            // a template is being typed line by line: hold the user's keys, replay them afterwards
            if (IsModifier(vk)) return false;
            lock (_typeAhead)
            {
                if (_expanding)
                {
                    if (!ctrl && !alt && !win) _typeAhead.Add((vk, shift));
                    return true;
                }
            }
        }

        if (_peekOpen && !IsModifier(vk))
        {
            _peekOpen = false;
            if (_doc.Visible) _doc.Hide();
            if (vk == Keys.Escape) return true;
        }
        if (_nav.Visible && HandleNavKey(vk, ctrl, alt, win, shift)) return true;
        if (!IsModifier(vk))
        {
            _caretCheck = true;
            Interlocked.Increment(ref _hintGen);
            Volatile.Write(ref _lastKeyTicks, Environment.TickCount64); // also Ctrl+V, Delete: the text may change without a list request
        }
        if (_hint.Visible && !IsModifier(vk))
        {
            if (alt && !ctrl && !win && vk == Keys.Return && _hintFix != null)
            {
                int line = _hintLine; string msg = _hintMessage;
                HideAll();
                TextInserter.MaskAlt(); // now, while Alt is still held: one cheap SendInput, ignored by our hook
                lock (_lock) { _pendingFix = (line, msg); _pendingCmdSeq = Volatile.Read(ref _seq); }
                _signal.Set();
                return true;
            }
            HideHint();
        }

        bool altGr = Native.IsDown(Native.VK_RMENU); // AltGr arrives as Ctrl+Alt: it types ґ, ę, € on some layouts
        if (ctrl && alt && !shift && !win && !altGr)
        {
            Command? cmd = vk switch
            {
                Keys.F or Keys.L => Command.Format,
                Keys.B => Command.Definition,
                Keys.U => Command.Usages,
                Keys.M => Command.Structure,
                Keys.E => Command.Problems,
                Keys.R => Command.Rename,
                Keys.D => Command.DocComment,
                Keys.Left => Command.Back,
                _ => null,
            };
            if (cmd != null) { HideAll(); QueueCommand(cmd.Value); return true; }
        }

        if (_popup.Visible && ctrl && !alt && !shift && vk == Keys.Q)
        {
            _settings.ShowDocs = !_settings.ShowDocs;
            _popup.BeginInvoke(() => { _settings.Save(); UpdateDoc(); }); // no I/O inside the hook callback
            return true;
        }
        // list navigation only for unmodified keys: Alt+Tab, Ctrl+Tab, Shift+Up etc. must reach Windows / 1C
        if (_popup.Visible && plain)
        {
            switch (vk)
            {
                case Keys.Up: _popup.MoveSelection(-1); return true;
                case Keys.Down: _popup.MoveSelection(1); return true;
                case Keys.PageUp: _popup.MoveSelection(-8); return true;
                case Keys.PageDown: _popup.MoveSelection(8); return true;
                case Keys.Escape: HidePopup(); return true;
                case Keys.Tab:                                  // Tab replaces the rest of the word (Rider)
                    if (_popup.Selected is { } t) { Accept(t, replaceWord: true, replayVk: 0x09); return true; }
                    break;
                case Keys.Return when _settings.AcceptOnEnter:  // Enter inserts; templates only by Tab
                    if (_popup.Selected is { Candidate.Snippet: not null }) { HidePopup(); return false; }
                    if (_popup.Selected is { } e) { Accept(e, replaceWord: false, replayVk: 0x0D); return true; }
                    break;
            }
        }
        else if (!_popup.Visible && _sig.Visible && plain && vk == Keys.Escape) { _sig.Hide(); return true; }

        if (ctrl && alt && !altGr && vk == Keys.Space) { Request(open: true, forced: true); return true; }
        if (IsModifier(vk)) return false;
        if (ctrl || alt || win) { HideAll(); return false; }       // 1C shortcuts: leave them alone
        if (vk == Keys.Back) { Request(open: false); return false; } // update list / parameter info, don't open
        if (IsCharKey(vk)) { Request(open: true); return false; }
        if (vk is Keys.Left or Keys.Right or Keys.Home or Keys.End)
        {
            HidePopup();
            if (_sig.Visible) Request(open: false); // the caret may still be inside the call
            return false;
        }

        HideAll(); // Up/Down without list, Enter, Delete, F-keys...
        return false;
    }

    private static bool IsModifier(Keys vk) => vk is Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
        or Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or Keys.Menu or Keys.LMenu or Keys.RMenu
        or Keys.CapsLock or Keys.LWin or Keys.RWin;

    // Oem keys matter: on the Russian layout [ ; ' , . ` produce х ж э б ю ё; '.' opens member completion.
    private static bool IsCharKey(Keys vk) =>
        vk is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9 or >= Keys.NumPad0 and <= Keys.Divide
        or Keys.Space or Keys.Oem1 or Keys.Oemplus or Keys.Oemcomma or Keys.OemMinus or Keys.OemPeriod
        or Keys.Oem2 or Keys.Oem3 or Keys.Oem4 or Keys.Oem5 or Keys.Oem6 or Keys.Oem7 or Keys.Oem102;

    private void OnMouse(Point p, bool wheel)
    {
        _caretCheck = true; // a click moves the caret
        if (!wheel) Interlocked.Increment(ref _hintGen); // a hint computed for the old caret position is stale
        if (_hint.Visible && !_popup.Visible && !_nav.Visible) _hint.BeginInvoke(HideHint);
        if (!_popup.Visible && !_doc.Visible && !_sig.Visible && !_nav.Visible) return;
        if (_popup.Visible && _popup.Bounds.Contains(p) || _doc.Visible && _doc.Bounds.Contains(p)
            || _nav.Visible && _nav.Bounds.Contains(p)) return; // our own windows
        HideAll(); // click elsewhere in the module / another pane, or scrolling the editor
    }

    /// <summary>Hides the list and its doc panel and cancels a pending refresh; parameter info stays.</summary>
    private void HidePopup()
    {
        lock (_lock) { _pendingRefresh = _pendingOpen = _pendingForced = false; }
        Interlocked.Increment(ref _seq);
        if (_popup.Visible) _popup.Hide();
        if (_doc.Visible) _doc.Hide();
    }

    private void HideAll()
    {
        HidePopup();
        HideNav();
        HideHint();
        _peekOpen = false;
        if (_sig.Visible) _sig.Hide();
    }

    // ------------------------------------------------------------------ navigation list (UI thread)

    /// <summary>Keys while the navigation list is open: arrows move, letters filter, Enter jumps, Esc closes.</summary>
    private bool HandleNavKey(Keys vk, bool ctrl, bool alt, bool win, bool shift)
    {
        if (IsModifier(vk)) return false;
        if (_renaming) return HandleRenameKey(vk, ctrl, alt, win, shift);
        if (alt && !ctrl && !win && vk == Keys.Return)
        {
            // Alt+Enter in the problems list: fix the selected problem
            int i = _nav.Selected?.Candidate.Index ?? -1;
            if (i >= 0 && i < _navItems.Count && _navItems[i] is { Fix: not null, Info: { } msg } it)
            {
                HideNav();
                TextInserter.MaskAlt();
                lock (_lock) { _pendingFix = (it.Line, msg); _pendingCmdSeq = Volatile.Read(ref _seq); }
                _signal.Set();
                return true;
            }
        }
        if (_navItems.All(i => i.Line < 0))
        {
            // a message ("уже отформатирован"): any key closes it and goes on to 1C, so typing is never lost
            HideNav();
            return vk == Keys.Escape;
        }
        if (ctrl || alt || win) { HideNav(); return false; }
        switch (vk)
        {
            case Keys.Up: _nav.MoveSelection(-1); return true;
            case Keys.Down: _nav.MoveSelection(1); return true;
            case Keys.PageUp: _nav.MoveSelection(-8); return true;
            case Keys.PageDown: _nav.MoveSelection(8); return true;
            case Keys.Escape: HideNav(); return true;
            case Keys.Return or Keys.Tab:
                if (_nav.Selected is { } s) _nav.BeginInvoke(() => NavAccept(s));
                return true;
            case Keys.Back:
                if (_navFilter.Length > 0) { _navFilter = _navFilter[..^1]; _nav.BeginInvoke(ApplyNavFilter); }
                return true;
        }
        char c = Native.KeyChar((uint)vk, shift);
        if (char.IsLetterOrDigit(c) || c == '_')
        {
            _navFilter += c;
            _nav.BeginInvoke(ApplyNavFilter); // filtering and measuring stay out of the hook callback
            return true;
        }
        HideNav();
        return false;
    }

    private void HideNav()
    {
        if (_nav.Visible) _nav.Hide();
        _navFilter = "";
        _renaming = false;
    }

    private void HideHint()
    {
        if (_hint.Visible) _hint.Hide();
        _hintFix = null;
    }

    private void ShowHint(Problem p, Rectangle caret)
    {
        if (!_settings.ShowProblemHint || _popup.Visible || _sig.Visible || _nav.Visible || _peekOpen || caret.IsEmpty) return;
        if (!EditorReader.IsConfiguratorForeground(out _)) return;
        _hintFix = p.Fix;
        _hintLine = p.Line;
        _hintMessage = p.Message;
        var kind = p.Severity switch { Severity.Error => CandidateKind.Error, Severity.Warning => CandidateKind.Warning, _ => CandidateKind.Hint };
        _hint.ShowAbove(caret, kind, p.Message, p.Fix != null ? "Alt+Enter — " + p.Fix.Title : "");
    }

    private void ShowPeek(int seq, DocInfo doc, Rectangle caret)
    {
        if (!Fresh(seq) || !EditorReader.IsConfiguratorForeground(out _)) return;
        HidePopup();
        _doc.ShowFor(doc, new Rectangle(caret.Left, caret.Bottom + 4, 0, 0));
        _peekOpen = true;
    }

    // rename: the navigation window becomes a one-line input for the new name
    private void ShowRename(int seq, string word, int? line, int col, int count, string scope, bool exported, Rectangle caret)
    {
        if (!Fresh(seq) || !_settings.Enabled || !EditorReader.IsConfiguratorForeground(out _) || caret.IsEmpty) return;
        HidePopup();
        HideHint();
        _navItems = new List<NavItem>();
        _renameWord = word; _renameLine = line; _renameCol = col; _renameCount = count; _renameScope = scope; _renameExported = exported;
        _navFilter = word;
        _renameFresh = true;
        _renaming = true;
        _nav.FooterText = RenameFooter();
        _nav.ShowAt(caret, RenameRows(), 0, 0);
    }

    private List<Suggestion> RenameRows() => new()
    {
        new Suggestion(new Candidate(_navFilter.Length > 0 ? _navFilter : "…", CandidateKind.Local)
            { Detail = $"{Places(_renameCount)} в {_renameScope}" }, 0, null),
    };

    private static string Places(int n) =>
        n + (n % 10 == 1 && n % 100 != 11 ? " место" : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? " места" : " мест");

    private string RenameFooter() =>
        $"Новое имя для «{_renameWord}»" + (_renameExported ? " (экспорт: другие модули не изменятся)" : "") + "  ·  Enter  ·  Esc";

    private void UpdateRename()
    {
        if (!_nav.Visible || !_renaming) return;
        _nav.FooterText = RenameFooter();
        _nav.Replace(RenameRows());
    }

    private bool HandleRenameKey(Keys vk, bool ctrl, bool alt, bool win, bool shift)
    {
        if (ctrl || alt || win) { HideNav(); return false; }
        switch (vk)
        {
            case Keys.Escape: HideNav(); return true;
            case Keys.Return or Keys.Tab:
                var job = (_renameWord, _renameLine, _renameCol, _navFilter);
                HideNav();
                lock (_lock) { _pendingRename = job; _pendingCmdSeq = Volatile.Read(ref _seq); }
                _signal.Set();
                return true;
            case Keys.Back:
                if (_renameFresh) _navFilter = "";
                else if (_navFilter.Length > 0) _navFilter = _navFilter[..^1];
                _renameFresh = false;
                _nav.BeginInvoke(UpdateRename);
                return true;
        }
        char c = Native.KeyChar((uint)vk, shift);
        if (char.IsLetterOrDigit(c) || c == '_')
        {
            if (_renameFresh) _navFilter = "";
            _renameFresh = false;
            _navFilter += c;
            _nav.BeginInvoke(UpdateRename);
        }
        return true; // arrows and other keys must not move the caret under the input
    }

    /// <summary>Shows the list unless the user typed or moved on since the command (seq changed).</summary>
    private void ShowNav(int seq, string title, List<NavItem> items, Rectangle caret, int select = 0)
    {
        if (seq != Volatile.Read(ref _seq)) return;
        if (!_settings.Enabled || !EditorReader.IsConfiguratorForeground(out _) || caret.IsEmpty) return;
        HidePopup();
        HideHint();
        _renaming = false;
        _navTitle = title;
        _navItems = items;
        _navFilter = "";
        var list = NavSuggestions();
        _nav.FooterText = NavFooter();
        _nav.ShowAt(caret, list, 0, 0);
        if (select > 0) _nav.MoveSelection(Math.Min(select, list.Count - 1));
    }

    private List<Suggestion> NavSuggestions()
    {
        var res = new List<Suggestion>();
        for (int i = 0; i < _navItems.Count; i++)
        {
            var it = _navItems[i];
            var c = new Candidate(it.Text, it.Kind) { Detail = it.Detail, Index = i };
            if (_navFilter.Length == 0) { res.Add(new Suggestion(c, 0, null)); continue; }
            var probe = it.Info != null ? new Candidate(it.Info, it.Kind) : c;
            var (score, hl) = CompletionEngine.Match(probe, _navFilter);
            if (score > 0) res.Add(new Suggestion(c, score, probe == c ? hl : null));
        }
        if (_navFilter.Length > 0)
            res.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Candidate.Index.CompareTo(b.Candidate.Index));
        return res;
    }

    private string NavFooter() =>
        _navItems.All(i => i.Line < 0) ? _navTitle + "  ·  любая клавиша закрывает"
        : $"{_navTitle}{(_navFilter.Length > 0 ? $"  ·  фильтр: {_navFilter}" : "")}  ·  Enter — перейти"
          + (_navItems.Any(i => i.Fix != null) ? "  ·  Alt+Enter — исправить" : "") + "  ·  Esc";

    private void ApplyNavFilter()
    {
        if (!_nav.Visible) return;
        var list = NavSuggestions();
        _nav.FooterText = NavFooter();
        if (list.Count == 0) { _nav.Invalidate(); return; } // keep the old rows; the footer shows the filter
        _nav.Replace(list);
    }

    private void NavAccept(Suggestion s)
    {
        int i = s.Candidate.Index;
        var it = i >= 0 && i < _navItems.Count ? _navItems[i] : null;
        HideNav();
        if (it == null || it.Line < 0) return;
        lock (_lock) { _pendingGoto = it; _pendingCmdSeq = Volatile.Read(ref _seq); }
        _signal.Set();
    }

    private void QueueCommand(Command c)
    {
        lock (_lock) { _pendingCommand = c; _pendingCmdSeq = Volatile.Read(ref _seq); } // after HideAll: typing from now on bumps _seq
        _signal.Set();
    }

    private void UpdateDoc()
    {
        if (!_settings.ShowDocs || !_popup.Visible) { if (_doc.Visible) _doc.Hide(); return; }
        _doc.ShowFor(_popup.Selected?.Doc, _popup.Bounds);
    }

    private void Accept(Suggestion m) => Accept(m, replaceWord: true, replayVk: 0);

    private void Accept(Suggestion m, bool replaceWord, ushort replayVk)
    {
        string shown = _shownPrefix;
        HidePopup(); // also cancels pending refresh flags
        // Insert may differ from Text: "Метод(" / "Справочник." / the missing tail of a multi-word keyword
        string insert = m.Candidate.Insert ?? m.Candidate.Text;
        if (!_settings.InsertParens && insert.Length > m.Candidate.Text.Length && insert.StartsWith(m.Candidate.Text) && insert[m.Candidate.Text.Length] == '(')
            insert = m.Candidate.Text;
        lock (_lock) { _pendingAccept = new AcceptJob(insert, m.Candidate.Text, replaceWord, shown, m.Candidate.Snippet, replayVk); }
        _signal.Set();
    }

    private void Request(bool open, bool forced = false)
    {
        lock (_lock)
        {
            _pendingSeq = Interlocked.Increment(ref _seq);
            _lastKeyTicks = Environment.TickCount64;
            _pendingRefresh = true; _pendingOpen |= open; _pendingForced |= forced;
        }
        _signal.Set();
    }

    private void ShowResult(RefreshResult r)
    {
        if (r.Seq != Volatile.Read(ref _seq)) return;                // a newer keystroke is being processed
        if (!_settings.Enabled || !EditorReader.IsConfiguratorForeground(out _)) { HideAll(); return; }

        // parameter info
        if (_settings.ShowSignature && r.Signature != null && !r.Caret.IsEmpty) _sig.ShowAbove(r.Caret, r.Signature);
        else if (_sig.Visible) _sig.Hide();

        // completion list
        if (r.Items.Count == 0 || r.Caret.IsEmpty) { HidePopup(); return; }
        if (!r.Open && !_popup.Visible) return;
        _shownPrefix = r.Prefix;
        _popup.ShowAt(r.Caret, r.Items, r.Prefix.Length, r.CharWidth);
    }

    // ------------------------------------------------------------------ worker thread

    private void WorkerLoop()
    {
        while (!_stopping)
        {
            bool signaled = _signal.WaitOne(300);
            if (_stopping) break;

            string? mdPath;
            bool mdReady; MetadataIndex? md;
            lock (_lock)
            {
                mdPath = _pendingMetadata; _pendingMetadata = null;
                mdReady = _metadataReady; md = _loadedMetadata; _metadataReady = false; _loadedMetadata = null;
            }
            if (mdPath != null) StartMetadataLoad(mdPath);
            if (mdReady) _engine.SetMetadata(md); // cheap: the heavy part ran on a background thread
            ReloadUserSnippets();

            if (!signaled) { IdleReindex(); continue; }

            Command? cmd; NavItem? go; int cmdSeq;
            (string word, int? line, int col, string name)? ren; (int line, string message)? fix;
            lock (_lock)
            {
                cmd = _pendingCommand; _pendingCommand = null; go = _pendingGoto; _pendingGoto = null; cmdSeq = _pendingCmdSeq;
                ren = _pendingRename; _pendingRename = null; fix = _pendingFix; _pendingFix = null;
            }
            if (ren != null)
            {
                try { DoRename(ren.Value, cmdSeq); }
                catch (Exception ex) { Log.Write("переименование: " + ex); }
            }
            if (fix != null)
            {
                try { DoFix(fix.Value, cmdSeq); }
                catch (Exception ex) { Log.Write("исправление: " + ex); }
            }
            if (cmd != null)
            {
                try { DoCommand(cmd.Value, cmdSeq); }
                catch (Exception ex) { Log.Write($"команда {cmd}: {ex}"); }
            }
            if (go != null)
            {
                try { GoTo(go, cmdSeq); }
                catch (Exception ex) { Log.Write("переход: " + ex); }
            }

            AcceptJob? accept;
            lock (_lock) { accept = _pendingAccept; _pendingAccept = null; }
            if (accept != null)
            {
                try { DoAccept(accept); }
                catch (Exception ex) { Log.Write("accept error: " + ex); }
                // no 'continue': a key typed during the insertion may have queued a refresh (AutoResetEvent merges signals)
            }

            Thread.Sleep(30); // let 1C process the key first; also coalesces fast typing
            bool open, forced; int seq;
            lock (_lock)
            {
                if (!_pendingRefresh) continue;
                open = _pendingOpen; forced = _pendingForced;
                _pendingRefresh = _pendingOpen = _pendingForced = false;
                seq = _pendingSeq; // if the list was hidden after this request, seq is already stale
            }
            try { DoRefresh(seq, open, forced); }
            catch (Exception ex) { Log.Write("refresh error: " + ex); }
        }
    }

    private void DoRefresh(int seq, bool open, bool forced)
    {
        var sw = Stopwatch.StartNew();
        var snap = EditorReader.Read();
        if (snap == null) { Post(new RefreshResult(seq, open, Rectangle.Empty, new List<Suggestion>(), "", 0, null)); return; }
        long tRead = sw.ElapsedMilliseconds;

        _dirty = true;
        // Re-read the whole module at most every 1.5 s; big modules only in typing pauses (IdleReindex),
        // so long modules do not add latency to every keystroke.
        var model = _engine.Model;
        bool stale = (DateTime.UtcNow - _indexedAt).TotalMilliseconds > 1500;
        bool idle = Environment.TickCount64 - Volatile.Read(ref _lastKeyTicks) > 700;
        if (model == null || stale && (model.LineCount < 3000 || idle) || (DateTime.UtcNow - _indexedAt).TotalSeconds > 15)
            Reindex(snap.Pattern);
        else if (model.LocateCaretLine(ModuleModel.Normalize(snap.Before), snap.Before.Length < EditorReader.TailLength) == null)
            Reindex(snap.Pattern); // text before the caret is not in the model: another module or new lines -> stale
        long tIndex = sw.ElapsedMilliseconds;

        var ctx = CodeContext.Parse(snap.Before);
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        var items = _engine.Query(snap.Before, ctx, atStart, forced);
        var sig = _settings.ShowSignature ? _engine.Signature(snap.Before, atStart) : null;
        Log.Debug($"prefix='{ctx.Prefix}' dot={ctx.AfterDot} new={ctx.AfterNew} str={ctx.InStringOrComment} -> {items.Count}" +
                  $"{(sig != null ? $" sig={sig.Sig.Name}#{sig.Active}" : "")} [read {tRead} ms, model {tIndex - tRead} ms, total {sw.ElapsedMilliseconds} ms]");
        Post(new RefreshResult(seq, open, snap.CaretRect, items, ctx.Prefix, snap.CharWidth, sig));
    }

    private void Reindex(System.Windows.Automation.TextPattern pattern)
    {
        string text = EditorReader.FullText(pattern);
        var cur = _engine.Model;
        if (text.Length == 0 && cur != null && cur.Text.Length > 0) return; // UIA hiccup: keep the old model
        if (cur == null || !string.Equals(cur.Text, ModuleModel.Normalize(text), StringComparison.Ordinal))
            _engine.SetModel(new ModuleModel(text, cur?.LastCaret ?? 0));
        _indexedAt = DateTime.UtcNow;
        _dirty = false;
    }

    /// <summary>No keystrokes for a while: bring the model up to date so the next keystroke is fast.</summary>
    private void IdleReindex()
    {
        long last = Volatile.Read(ref _lastKeyTicks);
        if (Environment.TickCount64 - last < 700) return; // a typing pause first
        try
        {
            if (!EditorReader.IsConfiguratorForeground(out uint pid)) return;
            if (_dirty || last != _keyTicksIndexed) // also Ctrl+V, Ctrl+Z, Delete: edits that requested no list
            {
                if (EditorReader.FocusedEditor(pid) is not { } tp) return;
                var sw = Stopwatch.StartNew();
                Reindex(tp);
                _keyTicksIndexed = last;
                Log.Debug($"фоновая переиндексация: {sw.ElapsedMilliseconds} мс");
            }
            CountProblems(); // no-op when the model has not changed
            if (_caretCheck)
            {
                _caretCheck = false;
                CaretHint();
            }
        }
        catch (Exception ex) { Log.Debug("idle reindex: " + ex.Message); }
    }

    /// <summary>Shows the problem of the caret line above it (problems come from the last idle check).</summary>
    private void CaretHint()
    {
        if (!_settings.ShowProblemHint) return;
        var model = _engine.Model;
        var probs = _problems;
        if (model == null || probs == null || !ReferenceEquals(model, _checkedModel)) return;
        if (!EditorReader.IsConfiguratorForeground(out _)) return;
        int seq = Volatile.Read(ref _seq), gen = Volatile.Read(ref _hintGen);
        var snap = EditorReader.Read();
        if (snap == null || snap.Before.Length == 0 && snap.After.Length == 0) return;
        int? line = model.LocateCaretLine(ModuleModel.Normalize(snap.Before), snap.Before.Length < EditorReader.TailLength);
        var p = line == null ? null : probs.Where(x => x.Line == line).OrderBy(x => x.Severity).ThenBy(x => x.Fix == null).FirstOrDefault();
        var caret = snap.CaretRect;
        PostUi(() =>
        {
            if (p == null || !Fresh(seq) || gen != Volatile.Read(ref _hintGen)) { if (p == null) HideHint(); return; }
            ShowHint(p, caret);
        });
    }

    /// <summary>Problem count for the tray (only when the module changed).</summary>
    private void CountProblems()
    {
        var model = _engine.Model;
        if (model == null || ReferenceEquals(model, _checkedModel) || model.LineCount > 8000) return; // huge modules: only on Ctrl+Alt+E
        _checkedModel = model;
        var probs = Diagnostics.Check(model, _engine.Metadata);
        _problems = probs;
        int n = probs.Count;
        PostUi(() => { if (n != _problemCount) { _problemCount = n; UpdateTrayState(force: true); } });
    }

    /// <summary>The user's snippets file was saved: load it again (checked once per worker cycle, cheap).</summary>
    private void ReloadUserSnippets()
    {
        try
        {
            string path = Snippets.UserFile;
            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (stamp == _snippetsStamp) return;
            var user = Snippets.LoadUser(path);
            if (user == null) return; // busy (being saved): try again on the next cycle
            _snippetsStamp = stamp;
            _engine.SetUserSnippets(user);
            if (user.Count > 0) Log.Write($"свои шаблоны: {user.Count}");
        }
        catch (Exception ex) { Log.Debug("snippets: " + ex.Message); }
    }

    // ------------------------------------------------------------------ commands (worker thread)

    private bool Fresh(int seq) => seq == Volatile.Read(ref _seq);

    private void Message(int seq, string title, string text, Rectangle caret) =>
        PostUi(() => ShowNav(seq, title, new List<NavItem> { new(-1, 0, text, "", CandidateKind.Hint) }, caret));

    private void DoCommand(Command cmd, int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null) return;
        Reindex(snap.Pattern);
        var model = _engine.Model;
        if (model == null || !Fresh(seq)) return;
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        int? line = model.LocateCaretLine(ModuleModel.Normalize(snap.Before), atStart);
        var (word, afterDot) = Navigation.WordAt(snap.Before, snap.After);
        var caret = snap.CaretRect;

        switch (cmd)
        {
            case Command.Definition:
                if (word.Length == 0) { Message(seq, "Перейти к определению", "Поставьте курсор на имя переменной или метода", caret); return; }
                if (afterDot)
                {
                    var md = _engine.Metadata;
                    if (md != null && PeekChain(snap.Before) is { } chain && md.MethodSource(chain, word) is { } src)
                    {
                        var doc = new DocInfo { Title = src.title, Subtitle = src.location + " · любая клавиша закрывает", Code = src.code };
                        PostUi(() => ShowPeek(seq, doc, caret));
                        return;
                    }
                    Message(seq, "Перейти к определению", md == null
                        ? $"«{word}» — член другого модуля. Подключите выгрузку конфигурации (меню → Метаданные), чтобы смотреть код общих модулей"
                        : $"«{word}»: код не найден в выгрузке (смотрю общие модули и модули менеджеров)", caret);
                    return;
                }
                var def = Navigation.Definition(model, line, word, afterDot);
                if (def == null) { Message(seq, "Перейти к определению", $"«{word}» не объявлено в этом модуле", caret); return; }
                GoTo(def, seq);
                return;

            case Command.Back:
                if (_back.Count == 0) { Message(seq, "Назад", "Переходов ещё не было", caret); return; }
                var (bl, bc) = _back[^1];
                _back.RemoveAt(_back.Count - 1);
                GoTo(new NavItem(bl, bc, "", "", CandidateKind.Hint), seq, push: false);
                return;

            case Command.Rename:
                if (word.Length == 0 || afterDot)
                {
                    Message(seq, "Переименовать", afterDot ? $"«{word}» — член другого объекта: переименовать можно только имена этого модуля" : "Поставьте курсор на имя", caret);
                    return;
                }
                var rdef = Navigation.Definition(model, line, word, false);
                if (rdef == null) { Message(seq, "Переименовать", $"«{word}» не объявлено в этом модуле: переименовать можно переменную, параметр или метод модуля", caret); return; }
                var rv = model.FindVar(word, model.MethodAt(line));
                var rm = rv == null ? model.Methods.FirstOrDefault(x => x.Name.Equals(word, StringComparison.OrdinalIgnoreCase)) : null;
                int rcount = Navigation.RenameCount(model, line, word);
                string rscope = rv is { Method: { } rmm } ? $"методе {rmm.Name}" : "модуле";
                int rcol = CaretCol(snap.Before);
                PostUi(() => ShowRename(seq, word, line, rcol, rcount, rscope, rm?.Export == true, caret));
                return;

            case Command.DocComment:
                if (MethodForFormat(model, line) is not { } dmi) { Message(seq, "Описание метода", "Поставьте курсор в метод или на его заголовок", caret); return; }
                if (Navigation.DocComment(model, dmi) is not { } dc) { Message(seq, "Описание метода", $"У метода «{dmi.Name}» уже есть комментарий-описание", caret); return; }
                _expanding = true;
                try
                {
                    if (ApplyEdit(snap, model, dc.line, 0, dc.line, 0, "", dc.text, seq, "Описание метода"))
                    {
                        EditorReader.Select(snap.Pattern, dc.caretLine, dc.caretCol, dc.caretLine, dc.caretCol, null);
                        Log.Write($"описание метода {dmi.Name}");
                    }
                }
                finally { FinishExpansion(); }
                return;

            case Command.Usages:
                if (word.Length == 0) { Message(seq, "Использования", "Поставьте курсор на имя", caret); return; }
                var uses = Navigation.Usages(model, line, word, afterDot);
                if (uses.Count == 0) { Message(seq, "Использования", $"«{word}» в коде модуля не используется", caret); return; }
                int cur = Math.Max(0, uses.FindIndex(u => u.Line == line));
                PostUi(() => ShowNav(seq, $"Использования «{word}»: {uses.Count}", uses, caret, cur));
                return;

            case Command.Structure:
                var st = Navigation.Structure(model);
                if (st.Count == 0) { Message(seq, "Структура модуля", "В модуле нет процедур и функций", caret); return; }
                var here = model.MethodAt(line);
                int sel = here == null ? 0 : Math.Max(0, st.FindIndex(x => x.Line == here.StartLine));
                PostUi(() => ShowNav(seq, $"Структура модуля: {model.Methods.Count} методов", st, caret, sel));
                return;

            case Command.Problems:
                var probs = Diagnostics.Check(model, _engine.Metadata);
                _checkedModel = model;
                _problems = probs;
                PostUi(() => { _problemCount = probs.Count; UpdateTrayState(force: true); });
                if (probs.Count == 0) { Message(seq, "Проблемы", "Проблем не найдено ✓", caret); return; }
                var items = probs.Select(p => new NavItem(p.Line, p.Col, $"{p.Line + 1}: {p.Message}",
                    model.MethodAt(p.Line)?.Name ?? "",
                    p.Severity switch { Severity.Error => CandidateKind.Error, Severity.Warning => CandidateKind.Warning, _ => CandidateKind.Hint },
                    p.Message, p.Fix)).ToList();
                int near = Math.Max(0, items.FindIndex(i => i.Line >= (line ?? 0)));
                PostUi(() => ShowNav(seq, $"Проблемы: {probs.Count}", items, caret, near));
                return;

            case Command.Format:
                DoFormat(snap, model, line, seq);
                return;
        }
    }

    /// <summary>Reads the caret line until two reads agree (1C may still be processing queued arrow keys).</summary>
    private int? SettledCaretLine(ModuleModel model, int maxMs)
    {
        int? prev = null;
        for (int t = 0; t < maxMs; t += 50)
        {
            Thread.Sleep(50);
            var s = EditorReader.Read();
            if (s == null) return null;
            int? cur = model.LocateCaretLine(ModuleModel.Normalize(s.Before), s.Before.Length < EditorReader.TailLength);
            if (cur != null && cur == prev) return cur;
            prev = cur;
        }
        return prev;
    }

    /// <summary>Moves the caret to a line and column with arrow keys, checking where it landed.</summary>
    private static int CaretCol(string before)
    {
        string n = ModuleModel.Normalize(before);
        return n.Length - (n.LastIndexOf('\n') + 1);
    }

    /// <summary>Names of the chain before the word under the caret: "ОбщийМодуль." → [ОбщийМодуль]; null if it has calls or indexes.</summary>
    private static List<string>? PeekChain(string before)
    {
        string n = ModuleModel.Normalize(before);
        int s = n.Length;
        while (s > 0 && CodeContext.IsIdentChar(n[s - 1])) s--;
        int p = s - 1;
        while (p >= 0 && n[p] is ' ' or '\t') p--;
        if (p < 0 || n[p] != '.') return null;
        var segs = Chain.Backward(n, p);
        if (segs == null || segs.Count == 0 || segs.Any(x => x.Call || x.Index)) return null;
        return segs.Select(x => x.Name).ToList();
    }

    private void GoTo(NavItem target, int seq, bool push = true)
    {
        var snap = EditorReader.Read();
        if (snap == null) return;
        var model = _engine.Model;
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        int? cur = model?.LocateCaretLine(ModuleModel.Normalize(snap.Before), atStart);
        if (model == null || cur == null)
        {
            Reindex(snap.Pattern);
            model = _engine.Model;
            cur = model?.LocateCaretLine(ModuleModel.Normalize(snap.Before), atStart);
        }
        if (model == null || cur == null || target.Line >= model.LineCount) return;
        if (!Fresh(seq)) return;
        if (push)
        {
            _back.Add((cur.Value, CaretCol(snap.Before)));
            if (_back.Count > 50) _back.RemoveAt(0);
        }
        if (EditorReader.Select(snap.Pattern, target.Line, target.Col, target.Line, target.Col, null))
        {
            Log.Debug($"переход: строка {target.Line + 1} (UIA)");
            return;
        }
        Log.Debug("переход: UIA-выделение не сработало, стрелками");
        int left = Math.Max(0, model.Lines[target.Line].Length - target.Col);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!ReadyToType(snap.ProcessId, 150) || !Fresh(seq)) return; // the user typed meanwhile: do not move the caret under them
            int delta = target.Line - cur.Value;
            if (attempt > 0 && delta == 0) return;
            TextInserter.Navigate((delta < 0 ? TextInserter.VK_UP : TextInserter.VK_DOWN, Math.Abs(delta)),
                (TextInserter.VK_END, 1), (TextInserter.VK_LEFT, left));
            cur = SettledCaretLine(model, 600 + Math.Abs(delta) * 2);
            if (cur == null || cur == target.Line) return;
            Log.Debug($"переход: каретка на строке {cur + 1} вместо {target.Line + 1}, поправка");
        }
    }

    /// <summary>
    /// Ctrl+Alt+F: formats the selected lines, or the method under the caret (a directive line above a header counts
    /// as that method). The lines are selected with the keyboard (checked through UIA) and replaced by one paste, so a
    /// single Ctrl+Z undoes it; the user's clipboard is restored right after. Keys typed meanwhile are held and replayed.
    /// </summary>
    private void DoFormat(EditorSnapshot snap, ModuleModel model, int? caretLine, int seq)
    {
        int pid = snap.ProcessId;
        var caret = snap.CaretRect;
        string sel = "";
        string beforeSel = "";
        try
        {
            var r = snap.Pattern.GetSelection();
            if (r.Length > 0)
            {
                sel = ModuleModel.Normalize(r[0].GetText(-1));
                var start = r[0].Clone();
                start.MoveEndpointByRange(System.Windows.Automation.Text.TextPatternRangeEndpoint.End, start, System.Windows.Automation.Text.TextPatternRangeEndpoint.Start);
                start.MoveEndpointByUnit(System.Windows.Automation.Text.TextPatternRangeEndpoint.Start, System.Windows.Automation.Text.TextUnit.Character, -EditorReader.TailLength);
                beforeSel = start.GetText(-1);
            }
        }
        catch (Exception ex) { Log.Debug("format selection: " + ex.Message); }

        int a, b;
        if (sel.Length > 0)
        {
            if (model.LocateCaretLine(ModuleModel.Normalize(beforeSel), beforeSel.Length < EditorReader.TailLength) is not int s)
            { Message(seq, "Форматирование", "Не удалось определить выделенные строки", caret); return; }
            a = s;
            b = a + sel.Count(c => c == '\n') - (sel.EndsWith('\n') ? 1 : 0);
        }
        else if (MethodForFormat(model, caretLine) is { } mi) { a = mi.StartLine; b = mi.EndLine; }
        else { Message(seq, "Форматирование", "Курсор вне метода: выделите строки (Ctrl+A — весь модуль) и нажмите Ctrl+Alt+F", caret); return; }
        b = Math.Min(b, model.LineCount - 1);
        if (b < a) return;

        var opts = new FormatOptions { AlignAssignments = _settings.AlignAssignments, KeywordCase = _settings.KeywordCase };
        var res = Formatter.FormatLines(model.Lines, opts);
        string oldText = string.Join("\n", model.Lines[a..(b + 1)]);
        string newText = string.Join("\n", res[a..(b + 1)].Where(l => l != null));
        if (oldText == newText) { Message(seq, "Форматирование", "Код уже отформатирован ✓", caret); return; }

        _expanding = true; // hold the user's keys: a click or arrow now would move the selection under the paste
        try
        {
            if (!ApplyEdit(snap, model, a, 0, b, model.Lines[b].Length, oldText, newText, seq, "Форматирование", arrowFallback: true)) return;
            Log.Write($"отформатированы строки {a + 1}–{b + 1}");

            // back to the caret's line (now at the end of the pasted block)
            int newCount = res[a..(b + 1)].Count(l => l != null);
            int end = a + newCount - 1;
            int target = caretLine is int cl
                ? cl < a ? cl : cl > b ? cl - ((b - a + 1) - newCount) : a + res[a..(cl + 1)].Count(l => l != null) - 1
                : end;
            target = Math.Max(a, target);
            if (target != end && !EditorReader.Select(snap.Pattern, target, int.MaxValue, target, int.MaxValue, null))
                TextInserter.Navigate((target < end ? TextInserter.VK_UP : TextInserter.VK_DOWN, Math.Abs(end - target)), (TextInserter.VK_END, 1));
        }
        finally { FinishExpansion(); }
    }

    /// <summary>
    /// Replaces text from (l1, c1) to (l2, c2) of the module with <paramref name="newText"/>: selects the range through
    /// UIA (arrow keys as a fallback for whole lines), checks the selection, pastes through the clipboard (one Ctrl+Z
    /// undoes it) and gives the user's clipboard back. The caller holds the user's keys (_expanding). False on failure,
    /// after telling the user why.
    /// </summary>
    private bool ApplyEdit(EditorSnapshot snap, ModuleModel model, int l1, int c1, int l2, int c2, string oldText, string newText,
        int seq, string what, bool arrowFallback = false)
    {
        int pid = snap.ProcessId;
        var caret = snap.CaretRect;
        if (!ReadyToType(pid, 150) || !Fresh(seq)) return false;
        string beforeText = EditorReader.FullText(snap.Pattern);

        // clipboard first: the slow part (copying the user's data) must not sit between checking the selection and Ctrl+V
        var saved = ClipboardSwap.OnSta(ClipboardSwap.Save);
        if (saved is not { Ok: true })
        {
            Message(seq, what, "Не удалось сохранить содержимое буфера обмена — правка отменена, чтобы его не потерять", caret);
            return false;
        }
        void GiveBack() => ClipboardSwap.OnSta(() => { ClipboardSwap.Restore(saved); return true; });
        if (!ClipboardSwap.OnSta(() => ClipboardSwap.SetText(newText.Replace("\n", "\r\n"))))
        {
            GiveBack();
            Message(seq, what, "Буфер обмена занят другой программой", caret);
            return false;
        }

        bool uia = EditorReader.Select(snap.Pattern, l1, c1, l2, c2, oldText.Length > 0 ? oldText : null);
        string got = uia ? oldText : "";
        if (!uia && arrowFallback && c1 == 0 && c2 == model.Lines[l2].Length)
        {
            Log.Debug($"{what}: UIA-выделение не сработало, стрелками");
            TextInserter.Chord(TextInserter.VK_CONTROL, TextInserter.VK_HOME, extended: true);
            TextInserter.Navigate((TextInserter.VK_DOWN, l1));
            TextInserter.Select((TextInserter.VK_DOWN, l2 - l1), (TextInserter.VK_END, 1));
            int waits = 20 + l2 / 25; // thousands of arrows take 1C a while
            for (int i = 0; i < waits; i++)
            {
                Thread.Sleep(40);
                got = SelectionText(snap.Pattern);
                if (got == oldText) break;
            }
            uia = got == oldText;
        }
        if (!uia || got != oldText)
        {
            if (got.Length > 0) TextInserter.Navigate((TextInserter.VK_END, 1)); // drop the wrong selection: nothing must be typed over it
            GiveBack();
            Log.Write($"{what}: отменено, выделилось {got.Length} символов вместо {oldText.Length}");
            Message(seq, what, "Не удалось выделить текст в редакторе — повторите (если не поможет, разверните свёрнутые области)", caret);
            return false;
        }

        // right before Ctrl+V: still the same selection / caret (a mouse click is not held back like keys)
        bool StillThere() => oldText.Length > 0 ? SelectionText(snap.Pattern) == oldText : EditorReader.CaretIs(snap.Pattern, l1, c1);
        bool pasted = false, sent = false;
        if (StillThere() && EditorReader.IsConfiguratorForeground(out uint fg) && fg == (uint)pid)
        {
            TextInserter.Chord(TextInserter.VK_CONTROL, TextInserter.VK_V);
            sent = true;
            for (int i = 0; i < 75 && !pasted; i++)
            {
                Thread.Sleep(40);
                pasted = EditorReader.FullText(snap.Pattern) != beforeText;
            }
        }
        if (pasted || !sent) GiveBack(); // pasted, or Ctrl+V never sent: safe to give the clipboard back
        else Log.Write($"{what}: вставка не подтвердилась, буфер обмена не восстановлен (в нём новый текст)");
        if (!pasted) { Message(seq, what, sent ? "Не удалось вставить результат" : "Курсор сдвинулся — правка отменена", caret); return false; }
        _indexedAt = DateTime.MinValue;
        _dirty = true;
        _checkedModel = null; // problems must be computed again
        _problems = null;
        return true;
    }

    /// <summary>Alt+Enter: recomputes the problems on the current text and applies the fix of the same problem.</summary>
    private void DoFix((int line, string message) job, int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null) return;
        Reindex(snap.Pattern);
        var model = _engine.Model;
        if (model == null || !Fresh(seq)) return;
        var p = Diagnostics.Check(model, _engine.Metadata).FirstOrDefault(x => x.Line == job.line && x.Message == job.message && x.Fix != null);
        if (p?.Fix is not { } fix) { Message(seq, "Исправление", "Проблема уже исправлена или код изменился", snap.CaretRect); return; }
        string old = model.Lines[fix.Line][Math.Min(fix.Col, model.Lines[fix.Line].Length)..Math.Min(fix.EndCol, model.Lines[fix.Line].Length)];
        _expanding = true;
        try
        {
            if (!ApplyEdit(snap, model, fix.Line, fix.Col, fix.Line, fix.EndCol, old, fix.Text, seq, "Исправление")) return;
            if (fix.CaretLine >= 0) EditorReader.Select(snap.Pattern, fix.CaretLine, fix.CaretCol, fix.CaretLine, fix.CaretCol, null);
            Log.Write($"исправление: {fix.Title} (строка {fix.Line + 1})");
        }
        finally { FinishExpansion(); }
    }

    /// <summary>Ctrl+Alt+R → Enter: replaces the lines with occurrences in one paste, then puts the caret back.</summary>
    private void DoRename((string word, int? line, int col, string name) job, int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null) return;
        Reindex(snap.Pattern);
        var model = _engine.Model;
        if (model == null || !Fresh(seq)) return;
        var (plan, err) = Navigation.Rename(model, job.line, job.word, false, job.name);
        if (plan == null) { Message(seq, "Переименовать", err ?? "Не удалось", snap.CaretRect); return; }
        string oldText = string.Join("\n", model.Lines[plan.From..(plan.To + 1)]);
        string newText = string.Join("\n", plan.NewLines);
        _expanding = true;
        try
        {
            if (!ApplyEdit(snap, model, plan.From, 0, plan.To, model.Lines[plan.To].Length, oldText, newText, seq, "Переименовать", arrowFallback: true)) return;
            Log.Write($"переименовано «{job.word}» → «{job.name}»: {plan.Count} мест");
            if (job.line is int l && l < model.LineCount)
            {
                int shift = plan.Hits.Count(h => h.line == l && h.col + job.word.Length <= job.col);
                int col = job.col + shift * (job.name.Length - job.word.Length);
                EditorReader.Select(snap.Pattern, l, col, l, col, null);
            }
        }
        finally { FinishExpansion(); }
    }

    private static string SelectionText(System.Windows.Automation.TextPattern tp)
    {
        try { var r = tp.GetSelection(); return r.Length > 0 ? ModuleModel.Normalize(r[0].GetText(-1)) : ""; }
        catch { return ""; }
    }

    /// <summary>The method under the caret; on a directive or comment line right above a header — that method.</summary>
    private static MethodInfo? MethodForFormat(ModuleModel model, int? line)
    {
        if (line is not int l) return null;
        if (model.MethodAt(l) is { } m) return m;
        for (int k = l; k < model.LineCount && k <= l + 5; k++)
        {
            string t = model.Lines[k].TrimStart(' ', '\t');
            if (model.MethodAt(k) is { } next && next.StartLine == k) return next;
            if (!(t.StartsWith('&') || t.StartsWith("//"))) return null;
        }
        return null;
    }

    /// <summary>
    /// Parses the dump on a background thread (seconds on big configurations) so completion keeps working;
    /// the finished index is handed to the worker, which only swaps it in.
    /// </summary>
    private void StartMetadataLoad(string path)
    {
        int gen = Interlocked.Increment(ref _metadataGen);
        void Deliver(MetadataIndex? idx)
        {
            lock (_lock)
            {
                if (gen != _metadataGen) return; // a newer request superseded this one
                _loadedMetadata = idx; _metadataReady = true;
            }
            _signal.Set();
        }
        if (path.Length == 0) { Deliver(null); return; }
        new Thread(() =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var cfg = ConfigMetadata.Load(path);
                if (cfg == null) { PostUi(() => MetadataLoaded("не найден Configuration.xml", false)); return; }
                var idx = new MetadataIndex(cfg);
                if (idx.ObjectCount == 0)
                {
                    PostUi(() => MetadataLoaded("в выгрузке нет объектов — нужна иерархическая выгрузка в файлы", false));
                    return;
                }
                cfg.Prepare(); // module index for recognizing the open module
                Deliver(idx);
                string status = $"{(cfg.Name.Length > 0 ? cfg.Name : "конфигурация")}: {idx.ObjectCount} объектов";
                Log.Write($"метаданные загружены за {sw.ElapsedMilliseconds} мс — {status}");
                PostUi(() => MetadataLoaded(status, true));
            }
            catch (Exception ex)
            {
                Log.Write("metadata: " + ex);
                PostUi(() => MetadataLoaded("ошибка загрузки", false));
            }
        }) { IsBackground = true, Name = "metadata-load", Priority = ThreadPriority.BelowNormal }.Start();
    }

    private void PostUi(Action a)
    {
        try { _popup.BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    private void Post(RefreshResult r)
    {
        try { _popup.BeginInvoke(() => ShowResult(r)); }
        catch (InvalidOperationException) { /* shutting down */ }
    }

    /// <summary>The accept key was swallowed but nothing was inserted: give the key back (Enter must still break the line).</summary>
    private static void Replay(AcceptJob job)
    {
        if (job.ReplayVk != 0 && EditorReader.IsConfiguratorForeground(out _)) TextInserter.Press(job.ReplayVk);
    }

    private void DoAccept(AcceptJob job)
    {
        // Re-read the prefix instead of trusting the one shown: the user may have typed more since, or 1C may
        // not have processed the last typed character yet (UIA calls can overtake queued keyboard input).
        EditorSnapshot? snap = null;
        CodeContext ctx = default;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Thread.Sleep(30);
            snap = EditorReader.Read();
            if (snap == null) { Replay(job); return; }
            ctx = CodeContext.Parse(snap.Before);
            if (ctx.Prefix.StartsWith(job.ShownPrefix, StringComparison.OrdinalIgnoreCase)) break;
            if (attempt == 2)
            {
                // caret moved (click, other window): inserting now would corrupt the text
                Log.Write($"вставка отменена: ожидался префикс '{job.ShownPrefix}', в редакторе '{ctx.Prefix}'");
                Replay(job);
                return;
            }
        }
        int tail = 0;
        if (job.ReplaceWord)
            while (tail < snap!.After.Length && CodeContext.IsIdentChar(snap.After[tail])) tail++;
        if (job.Snippet != null)
        {
            int eat = ctx.Prefix.Length;
            if (job.Snippet.Postfix is { } expr)
            {
                // "Массив.дк": the expression and the dot go too; they must still be right before the caret
                string before = ModuleModel.Normalize(snap!.Before);
                if (!before.EndsWith(expr + "." + ctx.Prefix, StringComparison.Ordinal))
                {
                    Log.Write($"постфикс отменён: перед курсором нет «{expr}.{ctx.Prefix}»");
                    Replay(job);
                    return;
                }
                eat += expr.Length + 1;
            }
            _expanding = true;
            try { ExpandSnippet(job.Snippet, snap!, eat, tail); }
            finally { FinishExpansion(); }
            _engine.Usage.Record(job.Text);
            _indexedAt = DateTime.MinValue;
            return;
        }
        TextInserter.Replace(ctx.Prefix.Length, tail, job.Insert);
        _engine.Usage.Record(job.Text);
        _indexedAt = DateTime.MinValue;
        Log.Debug($"accepted '{job.Insert}' replacing '{ctx.Prefix}' (+{tail} after caret)");
        string insert = job.Insert;

        if (insert.EndsWith('.'))
        {
            // "Справочник." in query text: continue with the table list
            Thread.Sleep(40);
            int s2;
            lock (_lock) s2 = _pendingSeq = Interlocked.Increment(ref _seq);
            DoRefresh(s2, open: true, forced: false);
        }
        else if (insert.EndsWith('(') && _settings.ShowSignature)
        {
            // show parameter info right away for the call we just opened
            Thread.Sleep(40);
            int seq;
            lock (_lock) seq = _pendingSeq = Interlocked.Increment(ref _seq);
            DoRefresh(seq, open: false, forced: false);
        }
    }

    /// <summary>
    /// Types a template line by line. After each Enter, 1C applies its own auto-indent (and may add '|' inside
    /// a string), so we read the new line back and replace that with our indentation. Then the caret is moved
    /// to the $0 marker with arrow keys.
    /// </summary>
    private void ExpandSnippet(Snippets.Snippet sn, EditorSnapshot snap, int prefixLen, int tail)
    {
        var lines = Snippets.Lines(sn.Body);
        string lineBefore = snap.Before[(snap.Before.LastIndexOf('\n') + 1)..];
        lineBefore = lineBefore[..Math.Max(0, lineBefore.Length - prefixLen)];
        string baseIndent = new string(lineBefore.TakeWhile(c => c is ' ' or '\t').ToArray());

        int caretLine = -1, fromEnd = 0;
        int pid = snap.ProcessId;
        if (!ReadyToType(pid)) return;
        TextInserter.Replace(prefixLen, tail, lines[0].text);
        if (lines[0].caret >= 0) { caretLine = 0; fromEnd = lines[0].text.Length - lines[0].caret; }
        for (int i = 1; i < lines.Count; i++)
        {
            string prev = EditorReader.Read()?.Before ?? "";
            if (!ReadyToType(pid)) { Log.Write($"шаблон '{sn.Name}' прерван: окно сменилось или зажат модификатор"); return; }
            TextInserter.Replace(0, 0, "\n");
            // wait until 1C has processed Enter (a UIA read can overtake queued input), else indents double up
            EditorSnapshot? s = null;
            for (int k = 0; k < 10; k++)
            {
                Thread.Sleep(20);
                s = EditorReader.Read();
                if (s == null) break;
                string tailLine = s.Before[(s.Before.LastIndexOf('\n') + 1)..];
                if (s.Before != prev && tailLine.All(c => c is ' ' or '\t' or '|')) break;
            }
            if (s == null) { Log.Write($"шаблон '{sn.Name}' прерван: редактор недоступен"); return; }
            string cur = s.Before[(s.Before.LastIndexOf('\n') + 1)..];
            int del = cur.Length <= 200 && cur.All(c => c is ' ' or '\t' or '|') ? cur.Length : 0;
            var (indent, text, caret) = lines[i];
            TextInserter.Replace(del, 0, baseIndent + new string('\t', indent) + text);
            if (caret >= 0) { caretLine = i; fromEnd = text.Length - caret; }
        }
        int up = caretLine >= 0 ? lines.Count - 1 - caretLine : 0;
        if (!ReadyToType(pid)) return; // Shift/Ctrl + arrows would select or jump instead of moving the caret
        if (up > 0) TextInserter.Navigate((TextInserter.VK_UP, up), (TextInserter.VK_END, 1), (TextInserter.VK_LEFT, fromEnd));
        else if (fromEnd > 0) TextInserter.Navigate((TextInserter.VK_LEFT, fromEnd));
        Log.Debug($"шаблон '{sn.Name}': {lines.Count} строк");
    }

    /// <summary>Same Configurator still in front and no modifier held (waits up to tries×20 ms for modifiers to be released).</summary>
    private static bool ReadyToType(int pid, int tries = 25)
    {
        for (int i = 0; i < tries; i++)
        {
            if (!EditorReader.IsConfiguratorForeground(out uint fg) || fg != (uint)pid) return false;
            bool mods = Native.IsDown(Native.VK_SHIFT) || Native.IsDown(Native.VK_CONTROL) || Native.IsDown(Native.VK_MENU)
                        || Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN);
            if (!mods) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    /// <summary>Ends template mode and replays the keys the user typed meanwhile, in order.</summary>
    private void FinishExpansion()
    {
        List<(Keys vk, bool shift)> keys;
        lock (_typeAhead) { _expanding = false; keys = new List<(Keys, bool)>(_typeAhead); _typeAhead.Clear(); }
        if (keys.Count > 0 && EditorReader.IsConfiguratorForeground(out _)) TextInserter.ReplayKeys(keys);
    }

    protected override void ExitThreadCore()
    {
        _stopping = true;
        _signal.Set();
        _stateTimer.Stop();
        _hook.Dispose();
        _mouse?.Dispose();
        _engine.Usage.Save();
        _tray.Visible = false;
        _tray.Dispose();
        _popup.Dispose();
        _doc.Dispose();
        _sig.Dispose();
        _nav.Dispose();
        _hint.Dispose();
        _menu?.Dispose();
        _fonts?.Dispose();
        foreach (var i in _icons.Values) i.Dispose();
        base.ExitThreadCore();
    }
}
