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
internal sealed partial class Assistant : ApplicationContext
{
    private sealed record RefreshResult(int Seq, bool Open, Rectangle Caret, List<Suggestion> Items,
        string Prefix, int CharWidth, SignatureInfo? Signature, DocumentId Document = default,
        string? Parameter = null, Rectangle ArgumentAnchor = default);

    private enum Command { Format, Definition, Usages, Structure, Problems, Rename, DocComment, Back, Forward, Search, Callers, Callees, Symbols, Panel }
    private readonly List<(int line, int col)> _forward = new();
    private DocumentId? _historyOwner;

    private sealed record AcceptJob(string Insert, string Text, bool ReplaceWord, string ShownPrefix, Snippets.Snippet? Snippet, ushort ReplayVk, DocumentId Document, int Seq, string? IntentId = null);

    private readonly KeyboardHook _hook;
    private readonly MouseHook? _mouse;
    private DocumentId _shownDocument; // UI
    private DocumentId _indexedDocument; // worker
    private string _shownPrefix = "";      // prefix the visible list was computed for (UI thread)
    private readonly PopupForm _popup = new();
    private readonly DocForm _doc = new();
    private readonly SignatureForm _sig = new();
    private readonly ParameterForm _parameter = new();
    private readonly PopupForm _nav = new();   // navigation list: structure, usages, problems (UI thread)
    private List<NavItem> _navItems = new();
    private string _navTitle = "", _navFilter = "";
    private TrayMenu? _menu;
    private readonly HintForm _hint = new();  // problem of the caret line (UI thread)
    private QuickFix? _hintFix;
    private int _hintLine = -1;
    private DocumentId _hintDocument, _problemsDocument;
    private string _hintMessage = "";
    private int _hintGen;                     // bumped by keys and clicks: drops hints computed before them
    private bool _peekOpen;                   // _doc shows another module's method (Ctrl+Alt+B): any key closes it
    // rename input in the navigation window (UI thread)
    private bool _renaming, _renameFresh;
    private string _renameWord = "", _renameScope = "";
    private int _renameCount;
    private bool _renameExported;
    private sealed record RenameJob(string word, int? line, int col, string name, DocumentId Document, string[] Source,
        HashSet<(int line, int col)>? Selection = null);
    private RenameJob? _renameInput;
    private RenamePlan? _previewPlan;
    private (int line, int col) _lockedHit;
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
    internal sealed record WorkerCommand(int Seq, Action<int> Execute)
    {
        internal void Run(int current)
        {
            if (Seq == current) Execute(Seq);
        }
    }
    private WorkerCommand? _pendingCommand;
    private DocumentId _navDocument;
    private sealed record FixJob(int Line, string Message, DocumentId Document, QuickFix Edit);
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
    private int _expansionSeq;
    private int _replaySeq = -1;             // the hold whose keys are being given back; its new keys wait for them
    private int _replayHeld;                 // replayed keys caught by a newer hold: they go before the physical ones
    private volatile bool _replayStopped;    // a click has moved the caret during the replay
    private readonly List<(Keys vk, bool shift, bool ctrl)> _typeAhead = new();
    private int _workerExpansion;            // worker: the hold it is going to finish
    private volatile bool _holdPlain;        // a plain insertion: short, so Ctrl+S or Esc wait for it too
    private Func<EditorSnapshot, bool>? _acceptCaret; // worker: refuses the held keys when the caret is not where they belong
    private bool _pasteSent;                 // worker: ApplyEdit has sent Ctrl+V
    private uint _badClipboard;              // worker: a clipboard that cannot be saved or is slow; words are typed then
    private volatile bool _awaitWorker;      // the insertion has not been taken by the worker yet
    private long _heldSince;                 // UI

    public Assistant()
    {
        _engine = new CompletionEngine(Path.Combine(AppContext.BaseDirectory, "extra-words.txt"), UsageStats.DefaultPath);
        _ = _popup.Handle; // create handles now so BeginInvoke works before the first Show
        _ = _doc.Handle;
        _ = _sig.Handle;
        _ = _nav.Handle;
        _ = _hint.Handle;
        StartPanel();
        _popup.ItemClicked += Accept;
        _nav.ItemClicked += s => NavAccept(s);
        _popup.SelectionChanged += () => _popup.BeginInvoke(UpdateDoc); // keep text measuring out of the hook callback
        ApplyStyle();

        _hook = new KeyboardHook { KeyDown = OnKeyDown, ShiftReleased = OnShiftReleased };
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

        _foreground = new ForegroundWatch(OnForegroundChanged);
        _stateTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _stateTimer.Tick += (_, _) => UpdateTrayState();
        _stateTimer.Tick += (_, _) => ReleaseStuckAccept();
        _stateTimer.Tick += (_, _) => ScheduleUpdateCheck();
        _stateTimer.Start();

        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "uia-worker" }; // MTA by default
        _worker.Start();
        if (!AppPaths.Isolated) Autostart.RefreshPath();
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
        m.Action(root, "Настройки…", OpenSettings);
        m.Action(root, "Проверить обновления", () => ScheduleUpdateCheck(true));
        m.Action(root, "Страница релизов", OpenReleases);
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
        m.Toggle(look, "Боковая панель у Конфигуратора", () => _settings.SidePanel,
            v => { _settings.SidePanel = v; _settings.PanelCollapsed = false; Changed(); });
        m.Toggle(look, "Подсказка клавиш под списком", () => _settings.ShowFooter, v => { _settings.ShowFooter = v; Changed(); });

        var compl = m.Sub(root, "Автодополнение").DropDownItems;
        m.Toggle(compl, "После точки показывать список OneCAssist", () => _settings.PreferOwnListAfterDot,
            v => { _settings.PreferOwnListAfterDot = v; Changed(); });
        m.Toggle(compl, "Панель описания", () => _settings.ShowDocs, v => { _settings.ShowDocs = v; Changed(); }, "Ctrl+Q");
        m.Toggle(compl, "Подсказка параметров при вводе «(»", () => _settings.ShowSignature, v => { _settings.ShowSignature = v; Changed(); });
        m.Toggle(compl, "Enter тоже вставляет", () => _settings.AcceptOnEnter, v => { _settings.AcceptOnEnter = v; Changed(); });
        m.Toggle(compl, "Скобки у методов", () => _settings.InsertParens, v => { _settings.InsertParens = v; Changed(); });
        m.Separator(compl);
        m.Toggle(compl, "Шаблоны и постфиксы (Если…, Массив.дк)", () => _settings.Snippets, v => { _settings.Snippets = v; Changed(); }, "Tab");
        m.Action(compl, "Свои шаблоны… (открыть файл)", OpenUserSnippets);

        m.Separator(compl);
        m.Toggle(compl, "Проблема строки над курсором", () => _settings.ShowProblemHint, v => { _settings.ShowProblemHint = v; if (!v) HideHint(); Changed(); }, "Alt+Enter");
        m.Toggle(compl, "Подчёркивать ошибку текущей строки", () => _settings.UnderlineErrors, v => { _settings.UnderlineErrors = v; HideHint(); Changed(); });
        m.Toggle(compl, "Тип переменной у курсора", () => _settings.ShowTypeHints, v => { _settings.ShowTypeHints = v; HideHint(); Changed(); });
        m.Toggle(compl, "Неиспользуемые локальные переменные", () => _settings.UnusedLocals, v => { _settings.UnusedLocals = v; HideHint(); Changed(); });
        var typing = m.Sub(root, "Автовставка").DropDownItems;
        m.Toggle(typing, "Точка с запятой при переходе на новую строку", () => _settings.AutoSemicolon, v => { _settings.AutoSemicolon = v; Changed(); });
        m.Toggle(typing, "Парные скобки и кавычки", () => _settings.AutoPairs, v => { _settings.AutoPairs = v; Changed(); });
        m.Toggle(typing, "Закрывать блоки по Enter", () => _settings.AutoBlocks, v => { _settings.AutoBlocks = v; Changed(); });

        var fmt = m.Sub(root, "Форматирование кода").DropDownItems;
        m.Info(fmt, () => "Метод под курсором или выделение  ·  " + Shortcut(0));
        m.Separator(fmt);
        m.Toggle(fmt, "Регистр ключевых слов (если → Если)", () => _settings.KeywordCase, v => { _settings.KeywordCase = v; Changed(); });
        m.Toggle(fmt, "Выравнивать «=» в блоках присваиваний", () => _settings.AlignAssignments, v => { _settings.AlignAssignments = v; Changed(); });

        var md = m.Sub(root, "Метаданные конфигурации").DropDownItems;
        m.Info(md, () => "Состояние: " + _mdStatus);
        m.Toggle(md, "Читать метаданные из открытой 1С", () => _settings.LiveMetadata,
            v => { _settings.LiveMetadata = v; Changed(); });
        m.Info(md, () => !_settings.LiveMetadata ? "Чтение из 1С выключено" :
            _settings.MetadataPath.Length > 0 ? "Приоритет у выгрузки XML" : _liveStatus);
        m.Separator(md);
        m.Action(md, "Указать папку выгрузки…", ChooseMetadataFolder);
        m.EnabledWhen(m.Action(md, "Перечитать", () => LoadMetadata(_settings.MetadataPath)), () => _settings.MetadataPath.Length > 0);
        m.EnabledWhen(m.Action(md, "Не использовать", () => { _settings.MetadataPath = ""; LoadMetadata(""); Changed(); }), () => _settings.MetadataPath.Length > 0);

        var keys = m.Sub(root, "Горячие клавиши").DropDownItems;
        m.Toggle(keys, "Поиск методов и объектов", () => _settings.DoubleShiftSearch, v => { _settings.DoubleShiftSearch = v; Changed(); }, "Shift × 2");
        m.Toggle(keys, "Переименование с предпросмотром", () => _settings.RenameOnF2, v => { _settings.RenameOnF2 = v; Changed(); }, "F2");
        m.Toggle(keys, "Переход к определению по F12", () => _settings.DefinitionOnF12,
            v => { _settings.DefinitionOnF12 = v; Changed(); });
        m.Info(keys, () => "Вызвать список подсказок", "Ctrl+Alt+Space");
        AddCommandKeys(m, keys);
        m.Info(keys, () => "Назад / вперёд", "Ctrl+Alt+← / →");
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
        if (_trayState != TrayState.Active) return "● Ждёт редактор 1С";
        if (!EditorReader.IsConfiguratorForeground(out _)) return "● Активен в консоли запросов";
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
        _engine.PredictNext = _settings.PredictNext;
        _doc.ApplyStyle(theme, _fonts);
        _sig.ApplyStyle(theme, _fonts);
        _parameter.ApplyStyle(theme, _fonts);
        _ghost.ApplyStyle(theme, _fonts);
        HideGhost();
        if (_parameter.Visible) _parameter.Hide();
        _nav.Rows = Math.Clamp(_settings.ListRows + 4, 8, 20);
        _nav.ShowFooter = true;
        _nav.ApplyStyle(theme, _fonts);
        _hint.ApplyStyle(theme, _fonts);
        StylePanel(theme, _fonts);
        _menu?.ApplyTheme(theme);
        old?.Dispose();
        HideAll();
    }

    private void UpdateTrayState(bool force = false)
    {
        var state = !_settings.Enabled ? TrayState.Disabled
            : EditorReader.IsEditorForeground(out _) ? TrayState.Active : TrayState.Idle;
        bool query = state == TrayState.Active && !EditorReader.IsConfiguratorForeground(out _);
        if (!force && state == _trayState && query == _queryTray) return;
        _queryTray = query;
        _trayState = state;
        _tray.Icon = _icons[state];
        _tray.Text = state switch
        {
            TrayState.Active when query => $"OneCAssist {Program.Version} — консоль запросов",
            TrayState.Active when _problemCount > 0 => $"OneCAssist {Program.Version} — активен · проблем: {_problemCount} ({Shortcut(4)})",
            TrayState.Active => $"OneCAssist {Program.Version} — активен в 1С",
            TrayState.Idle => $"OneCAssist {Program.Version} — ждёт редактор 1С",
            _ => $"OneCAssist {Program.Version} — на паузе",
        };
        if (state != TrayState.Active)
        {
            bool pendingList = state == TrayState.Idle && _settings.PreferOwnListAfterDot && NativeListBusy;
            HideAll(cancelRefresh: !pendingList);
        }
        _menu?.Refresh();
    }

    // ------------------------------------------------------------------ UI thread (hook callback)

    private bool OnKeyDown(Keys vk)
    {
        if (_parameter.Visible && !IsModifier(vk)) _parameter.Hide();
        if (vk is not (Keys.LShiftKey or Keys.RShiftKey or Keys.ShiftKey)) _shiftTaps.Reset();
        if (!_settings.Enabled) return false;
        bool nativeList = NativeCompletion.IsPopup(out _, out _, out _);
        if (nativeList && !_expanding) { OnNativeListKey(vk); return false; }
        bool query = !nativeList && !EditorReader.IsConfiguratorForeground(out _);
        if (query && !EditorReader.IsEditorForeground(out _))
        {
            HideAll();
            _stops = null;
            if (IsCharKey(vk) && !Native.IsDown(Native.VK_CONTROL) && !Native.IsDown(Native.VK_MENU) &&
                EditorReader.IsClientForeground()) Request(open: true);
            return false;
        }
        if (!query) { EditorReader.ForgetQuery(); _stops = null; }
        if (_popup.Visible && _shownDocument.Query != query || _nav.Visible && (_queryMenu != null) != query)
            HideAll();

        bool ctrl = Native.IsDown(Native.VK_CONTROL), alt = Native.IsDown(Native.VK_MENU);
        bool win = Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN);
        bool shift = Native.IsDown(Native.VK_SHIFT);
        bool plain = !ctrl && !alt && !win && !shift;
        if (!query && _settings.DoubleShiftSearch && !_expanding && !_nav.Visible && plain &&
            vk is Keys.LShiftKey or Keys.RShiftKey or Keys.ShiftKey)
            _shiftTaps.Down(vk, Native.GetForegroundWindow(), Environment.TickCount64);

        if (_expanding)
        {
            // a template is being typed line by line: hold the user's keys, replay them afterwards
            if (IsModifier(vk)) return false;
            lock (_typeAhead)
            {
                bool replaying = _replaySeq == _expansionSeq; // the given back keys change _seq themselves
                if (_expanding && !(_hook.Replayed && replaying)) // a key given back is handled below like a typed one
                {
                    if (!replaying && !Fresh(_expansionSeq)) return false;
                    if (!(_holdPlain ? CanBuffer(false, alt, win) : CanBuffer(ctrl, alt, win) && vk != Keys.Escape))
                    {
                        _replayStopped = true;
                        Interlocked.Increment(ref _seq); // cancel without trapping shortcuts
                        return false;
                    }
                    if (_hook.Replayed) _typeAhead.Insert(Math.Min(_replayHeld++, _typeAhead.Count), (vk, shift, ctrl));
                    else _typeAhead.Add((vk, shift, ctrl));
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
        if (query) HideGhost();
        else if (HandleGhostKey(vk, plain, shift)) return true;
        if (_panelInput && !query && HandlePanelKey(vk, ctrl, alt, win, shift)) return true;
        if (_nav.Visible && HandleNavKey(vk, ctrl, alt, win, shift)) return true;
        if (!IsModifier(vk))
        {
            _typedLast = !ctrl && !alt && !win && (IsCharKey(vk) || vk == Keys.Back);
            _nativeWanted = ctrl && !alt && !win && vk == Keys.Space;
        }
        if (!IsModifier(vk))
        {
            _caretCheck = true;
            Interlocked.Increment(ref _hintGen);
            Volatile.Write(ref _lastKeyTicks, Environment.TickCount64); // also Ctrl+V, Delete: the text may change without a list request
        }
        if (query && !IsModifier(vk))
        {
            HideHint();
            if (alt && !ctrl && !win && !shift && vk == Keys.Return ||
                ctrl && alt && !shift && !win && !Native.IsDown(Native.VK_RMENU) && CommandKey(vk) == Command.Format)
            {
                HideAll();
                _stops = null;
                if (!ctrl) TextInserter.MaskAlt();
                QueueWorker(seq => QueryCommand(seq, ctrl));
                return true;
            }
            if (!_popup.Visible && plain && vk == Keys.Tab && _stops is { } stops)
            {
                _stops = null;
                HideAll();
                QueueWorker(seq => AdvanceQuery(seq, stops));
                return true;
            }
            if (vk is Keys.Escape or Keys.Tab && !_popup.Visible || win || alt || ctrl) _stops = null;
        }
        if (!query && _hint.Visible && !IsModifier(vk))
        {
            if (alt && !ctrl && !win && vk == Keys.Return && _hintFix != null)
            {
                var job = new FixJob(_hintLine, _hintMessage, _hintDocument, _hintFix);
                HideAll();
                TextInserter.MaskAlt(); // now, while Alt is still held: one cheap SendInput, ignored by our hook
                QueueWorker(seq => DoFix(job, seq));
                return true;
            }
            HideHint();
        }

        if (!query && plain && vk == Keys.F2 && _settings.RenameOnF2)
        {
            HideAll();
            QueueCommand(Command.Rename);
            return true;
        }
        if (!query && plain && vk == Keys.F12 && _settings.DefinitionOnF12)
        {
            HideAll();
            QueueCommand(Command.Definition);
            return true;
        }
        bool altGr = Native.IsDown(Native.VK_RMENU); // AltGr arrives as Ctrl+Alt: it types ґ, ę, € on some layouts
        if (!query && !altGr && HandleEditKey(vk, ctrl, alt, shift, win)) return true;
        if (!query && ctrl && alt && shift && !win && !altGr && vk == Keys.E)
        {
            HideAll();
            QueueWorker(PreviewQuality);
            return true;
        }
        if (!query && ctrl && alt && !shift && !win && !altGr)
        {
            Command? cmd = CommandKey(vk);
            if (cmd == Command.Panel) { _panel.BeginInvoke(PanelKey); return true; }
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
        if (ctrl || alt || win) { if (query) EditorReader.ForgetQuery(); HideAll(); return false; }
        if (vk == Keys.Back) { Request(open: false); return false; } // update list / parameter info, don't open
        if (IsCharKey(vk))
        {
            // The list of the word is over. Left open, it would vanish and come back when 1C opens its own list a moment later.
            if (_popup.Visible && Native.KeyChar((uint)vk, shift) == '.') HidePopup(cancelRefresh: false);
            Request(open: true);
            if (!query) ObserveTyping(vk, shift);
            return false;
        }
        if (vk is Keys.Left or Keys.Right or Keys.Home or Keys.End)
        {
            HidePopup();
            if (_sig.Visible || _settings.ParameterHints) Request(open: false);
            return false;
        }

        HideAll(); // Up/Down without list, Enter, Delete, F-keys...
        if (query && vk is Keys.Tab or Keys.Escape) EditorReader.ForgetQuery();
        if (!query && plain && vk == Keys.Return) ObserveTyping(vk, false);
        return false;
    }

    internal static bool CanBuffer(bool ctrl, bool alt, bool win) => !ctrl && !alt && !win;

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
        _afterEnter = false;
        if (_ghost.Visible) _ghost.BeginInvoke(HideGhost);
        if (_parameter.Visible) _parameter.Hide();
        _shiftTaps.Reset();
        if (_panelInput && !wheel && !_panel.Bounds.Contains(p)) _panel.BeginInvoke(StopPanelInput);
        if (!wheel) { _replayStopped = true; Interlocked.Increment(ref _seq); Volatile.Write(ref _lastKeyTicks, Environment.TickCount64); }
        _caretCheck = true; // a click moves the caret
        Interlocked.Increment(ref _hintGen); // scrolling also invalidates the underline coordinates
        if (_hint.Visible && !_popup.Visible && !_nav.Visible) _hint.BeginInvoke(HideHint);
        if (_popup.Visible && _popup.Bounds.Contains(p) || _doc.Visible && _doc.Bounds.Contains(p)
            || _nav.Visible && _nav.Bounds.Contains(p)) return; // our own windows
        if (!wheel)
        {
            EditorReader.ForgetQuery();
            _stops = null;
        }
        if (!_popup.Visible && !_doc.Visible && !_sig.Visible && !_nav.Visible) return;
        HideAll(); // click elsewhere in the module / another pane, or scrolling the editor
    }

    /// <summary>Hides the list and its doc panel and cancels a pending refresh; parameter info stays.</summary>
    private void HidePopup(bool cancelRefresh = true)
    {
        if (cancelRefresh)
        {
            lock (_lock) { _pendingRefresh = _pendingOpen = _pendingForced = false; }
            Interlocked.Increment(ref _seq);
        }
        if (_popup.Visible) _popup.Hide();
        if (_doc.Visible) _doc.Hide();
    }

    private void HideAll(bool cancelRefresh = true)
    {
        HidePopup(cancelRefresh);
        HideNav();
        HideHint();
        _peekOpen = false;
        if (_sig.Visible) _sig.Hide();
        if (_parameter.Visible) _parameter.Hide();
        HideGhost();
    }

    // ------------------------------------------------------------------ navigation list (UI thread)

    /// <summary>Keys while the navigation list is open: arrows move, letters filter, Enter jumps, Esc closes.</summary>
    private bool HandleNavKey(Keys vk, bool ctrl, bool alt, bool win, bool shift)
    {
        if (_queryMenu != null) return HandleQueryMenuKey(vk, ctrl, alt, win, shift);
        if (_batch != null) return HandleBatchKey(vk, ctrl, alt, win);
        if (IsModifier(vk)) return false;
        if (_previewPlan != null)
        {
            if (ctrl || alt || win) { HideNav(); return false; }
            switch (vk)
            {
                case Keys.Up: _nav.MoveSelection(-1); break;
                case Keys.Down: _nav.MoveSelection(1); break;
                case Keys.PageUp: _nav.MoveSelection(-8); break;
                case Keys.PageDown: _nav.MoveSelection(8); break;
                case Keys.Space:
                    if (_nav.Selected is { } row) ToggleRename(row.Candidate.Index);
                    break;
                case Keys.Return:
                    if (_renameInput != null) QueueRename(_renameInput);
                    break;
                case Keys.Escape: HideNav(); break;
            }
            return true;
        }
        if (_renaming) return HandleRenameKey(vk, ctrl, alt, win, shift);
        if (alt && !ctrl && !win && vk == Keys.Return)
        {
            // Alt+Enter in the problems list: fix the selected problem
            int i = _nav.Selected?.Candidate.Index ?? -1;
            if (i >= 0 && i < _navItems.Count && _navItems[i] is { Fix: not null, Info: { } msg } it)
            {
                HideNav();
                TextInserter.MaskAlt();
                var job = new FixJob(it.Line, msg, _problemsDocument, it.Fix);
                QueueWorker(seq => DoFix(job, seq));
                return true;
            }
        }
        if (_search == null && _navItems.All(i => i.Line < 0))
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
        _queryMenu = null;
        _batch = null;
        _search = null;
        Interlocked.Increment(ref _filterGen);
        if (_nav.Visible) _nav.Hide();
        _navFilter = "";
        _renaming = false;
        _previewPlan = null;
        _nav.ToggleOnClick = false;
        _renameInput = null;
    }

    private void HideHint()
    {
        if (_hint.Visible) _hint.Hide();
        _hintFix = null;
    }

    private void ShowHint(Problem? p, Rectangle caret, string? type, Rectangle underline)
    {
        if (!_settings.Enabled || _popup.Visible || _sig.Visible || _nav.Visible || _peekOpen || caret.IsEmpty) return;
        if (!EditorReader.IsEditorForeground(out _)) return;
        if (p == null || !_settings.ShowProblemHint)
        {
            _hintFix = null;
            if (type != null && _settings.ShowTypeHints) _hint.ShowAbove(caret, CandidateKind.Local, type, "");
            else HideHint();
            return;
        }
        Log.Debug($"показана проблема [{p.Line + 1}]: {p.Message}");
        _hintFix = p.Fix;
        _hintLine = p.Line;
        _hintMessage = p.Message;
        var kind = p.Severity switch { Severity.Error => CandidateKind.Error, Severity.Warning => CandidateKind.Warning, _ => CandidateKind.Hint };
        _hint.ShowAbove(caret, kind, p.Message, p.Fix != null ? "Alt+Enter — " + p.Fix.Title : "",
            _settings.UnderlineErrors ? underline : Rectangle.Empty);
    }

    private void ShowPeek(int seq, DocInfo doc, Rectangle caret)
    {
        if (!Fresh(seq) || !EditorReader.IsConfiguratorForeground(out _)) return;
        HidePopup();
        _doc.ShowFor(doc, new Rectangle(caret.Left, caret.Bottom + 4, 0, 0));
        _peekOpen = true;
    }

    // rename: the navigation window becomes a one-line input for the new name
    private void ShowRename(int seq, string word, int? line, int col, int count, string scope, bool exported, Rectangle caret, DocumentId document, string[] source)
    {
        if (!Fresh(seq) || !_settings.Enabled || !EditorReader.IsConfiguratorForeground(out _) || caret.IsEmpty) return;
        HidePopup();
        HideHint();
        _navItems = new List<NavItem>();
        _renameInput = new RenameJob(word, line, col, "", document, source);
        _renameWord = word; _renameCount = count; _renameScope = scope; _renameExported = exported;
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
        $"Новое имя для «{_renameWord}»" + (_renameExported ? " (экспорт: другие модули не изменятся)" : "") + "  ·  Enter — просмотр  ·  Esc";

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
                if (_renameInput != null) QueueRename(_renameInput with { name = _navFilter });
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
    private void ShowNav(int seq, string title, List<NavItem> items, Rectangle caret, int select = 0, DocumentId document = default, SearchSession? search = null)
    {
        if (seq != Volatile.Read(ref _seq)) return;
        _batch = null;
        if (!_settings.Enabled || !EditorReader.IsConfiguratorForeground(out _) || caret.IsEmpty) return;
        HidePopup();
        HideHint();
        _renaming = false;
        _previewPlan = null;
        _nav.ToggleOnClick = false;
        _renameInput = null;
        _navTitle = title;
        _search = search;
        _shownFilter = "";
        _navDocument = document;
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
        _search?.Symbols == true ? $"{_navTitle}  ·  {(_navFilter.Length > 0 ? _navFilter : "введите имя")}  ·  Enter — открыть  ·  Esc"
        : _search == null && _navItems.All(i => i.Line < 0) ? _navTitle + "  ·  любая клавиша закрывает"
        : $"{_navTitle}{(_navFilter.Length > 0 ? $"  ·  фильтр: {_navFilter}" : "")}  ·  Enter — перейти"
          + (_navItems.Any(i => i.Fix != null) ? "  ·  Alt+Enter — исправить" : "") + "  ·  Esc";

    private void ApplyNavFilter()
    {
        if (!_nav.Visible) return;
        if (_search != null)
        {
            var job = new SearchFilter(_search, _navFilter, Interlocked.Increment(ref _filterGen), Volatile.Read(ref _seq));
            lock (_lock) _pendingFilter = job;
            _signal.Set();
            return;
        }
        var list = NavSuggestions();
        _nav.FooterText = NavFooter();
        if (list.Count == 0)
            list.Add(new Suggestion(new Candidate("Совпадений нет", CandidateKind.Hint) { Index = -1 }, 0, null));
        _nav.Replace(list);
    }

    private void NavAccept(Suggestion s)
    {
        if (!_nav.Visible || !ReferenceEquals(_nav.Selected, s)) return;
        if (_queryMenu != null) { QueryMenuClick(s); return; }
        if (_batch != null) { ToggleBatch(s.Candidate.Index); return; }
        if (_previewPlan != null) { ToggleRename(s.Candidate.Index); return; }
        if (_renaming) return;
        if (_search != null && _shownFilter != _navFilter) return;
        int i = s.Candidate.Index;
        if (i < 0) return;
        var it = i >= 0 && i < _navItems.Count ? _navItems[i] : null;
        var editor = it?.Preview is { } preview ? _search?.Editors.GetValueOrDefault(preview.Subtitle) : null;
        HideNav();
        if (it == null || it.Line < 0) return;
        var document = _navDocument;
        QueueWorker(seq => GoTo(it, seq, document, editor: editor));
    }

    private void QueueCommand(Command c) => QueueWorker(seq => DoCommand(c, seq));

    // Replacing a pending action also replaces its generation. Never re-tag an older edit or jump.
    private void QueueWorker(Action<int> execute)
    {
        lock (_lock) _pendingCommand = new WorkerCommand(Volatile.Read(ref _seq), execute);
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
        int seq = Volatile.Read(ref _seq);
        _typedLast = false;
        HoldForAccept(seq, plain: m.Candidate.Snippet == null);
        lock (_lock) { _pendingAccept = new AcceptJob(insert, m.Candidate.Text, replaceWord, shown, m.Candidate.Snippet, replayVk, _shownDocument, seq, m.Candidate.IntentId); }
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
        if (!_settings.Enabled || !EditorReader.IsEditorForeground(out var pid) ||
            r.Document.Valid && r.Document.ProcessId != pid)
        {
            HideAll(cancelRefresh: !NativeListBusy); // the worker may be closing the 1C list now
            return;
        }

        // parameter info
        if (_settings.ShowSignature && r.Signature != null && !r.Caret.IsEmpty) _sig.ShowAbove(r.Caret, r.Signature);
        else if (_sig.Visible) _sig.Hide();
        if (_settings.ParameterHints && r.Parameter != null && !r.ArgumentAnchor.IsEmpty)
            _parameter.ShowAt(r.ArgumentAnchor, r.Parameter);
        else if (_parameter.Visible) _parameter.Hide();

        // completion list
        if (r.Items.Count == 0 || r.Caret.IsEmpty) { HidePopup(); return; }
        if (!r.Open && !_popup.Visible) return;
        _shownDocument = r.Document;
        _shownPrefix = r.Prefix;
        _popup.ShowAt(r.Caret, r.Items, r.Prefix.Length, r.CharWidth);
        if (Log.Verbose) Log.Debug($"показан список [{r.Prefix}]: {string.Join("; ", r.Items.Take(15).Select(i => i.Candidate.Text))}");
    }

    // ------------------------------------------------------------------ worker thread

    private void WorkerLoop()
    {
        while (!_stopping)
        {
            bool signaled = _signal.WaitOne(FastHintPending ? 200 : 300);
            if (_stopping) break;

            string? mdPath;
            bool mdReady; MetadataIndex? md;
            lock (_lock)
            {
                mdPath = _pendingMetadata; _pendingMetadata = null;
                mdReady = _metadataReady; md = _loadedMetadata; _metadataReady = false; _loadedMetadata = null;
            }
            if (mdPath != null)
            {
                mdReady = false;
                StartMetadataLoad(mdPath);
            }
            if (mdReady)
            {
                _engine.SetMetadata(md);
                _checkedModel = null;
                _problems = null;
            }
            ReloadUserSnippets();

            if (!signaled) { IdleReindex(); continue; }

            WorkerCommand? cmd;
            SearchFilter? filter;
            lock (_lock)
            {
                cmd = _pendingCommand; _pendingCommand = null;
                filter = _pendingFilter; _pendingFilter = null;
            }
            if (cmd != null)
            {
                try { cmd.Run(Volatile.Read(ref _seq)); }
                catch (Exception ex) { Log.Write($"Ошибка команды: {ex}"); }
            }
            if (filter != null)
            {
                try { FilterWorkspace(filter); }
                catch (Exception ex) { Log.Write("Фильтр поиска: " + ex); }
            }

            AcceptJob? accept;
            lock (_lock) { accept = _pendingAccept; _pendingAccept = null; }
            if (accept != null)
            {
                try { DoAccept(accept); }
                catch (Exception ex) { Log.Write("accept error: " + ex); }
                // no 'continue': a key typed during the insertion may have queued a refresh (AutoResetEvent merges signals)
            }

            // Count time already spent on worker jobs. Manual invocation needs no text change.
            int delay, waitingSeq;
            lock (_lock)
            {
                if (!_pendingRefresh) continue;
                delay = RefreshDelay(_pendingForced, Environment.TickCount64 - _lastKeyTicks);
                waitingSeq = _pendingSeq;
            }
            if (delay > 0) Thread.Sleep(delay);
            bool open, forced; int seq;
            lock (_lock)
            {
                if (!_pendingRefresh) continue;
                // A new physical key during the delay has its own signal.
                if (_pendingSeq != waitingSeq) continue;
                open = _pendingOpen; forced = _pendingForced;
                _pendingRefresh = _pendingOpen = _pendingForced = false;
                seq = _pendingSeq; // if the list was hidden after this request, seq is already stale
            }
            try { DoRefresh(seq, open, forced); }
            catch (Exception ex) { Log.Write("refresh error: " + ex); }
        }
    }

    internal static int RefreshDelay(bool forced, long elapsed) =>
        forced || elapsed >= 16 ? 0 : 16 - (int)Math.Max(0, elapsed);

    private void DoRefresh(int seq, bool open, bool forced)
    {
        // The list of 1C is a separate foreground window of the Configurator, not a query console.
        bool Designer() => EditorReader.IsConfiguratorForeground(out _) || NativeCompletion.IsPopup(out _, out _, out _);
        // No window may be in front for a moment after the 1C list has been closed.
        for (int i = 0; i < 25 && !Designer() && NativeListBusy && Fresh(seq); i++) Thread.Sleep(20);
        if (!Designer())
        {
            RefreshQuery(seq, open, forced);
            return;
        }
        var sw = Stopwatch.StartNew();
        var snap = EditorReader.Read();
        NativeCompletion? native = null;
        if (open && _settings.PreferOwnListAfterDot && Fresh(seq) &&
            (snap == null || snap.Before.EndsWith('.')))
        {
            // The owned window can appear while UIA is reading the original document.
            for (int attempt = 0; attempt < 5 && Fresh(seq); attempt++)
            {
                if (!NativeCompletion.IsPopup(out _, out _, out _))
                {
                    if (snap == null || forced || attempt == 2) break; // a later one is reported by ForegroundWatch
                    Thread.Sleep(20);
                    continue;
                }
                native = NativeCompletion.Read();
                if (native != null)
                {
                    if (snap != null && !snap.Document.Matches(native.Snapshot.Document)) { YieldToNative(seq); return; }
                    snap = native.Snapshot;
                    break;
                }
                Thread.Sleep(20);
            }
            if (!Fresh(seq)) return;
        }
        if (native == null && NativeCompletion.IsPopup(out _, out _, out _)) { YieldToNative(seq); return; }
        // The 1C list has just been closed and the editor has no focus yet: the user must not be left without any list.
        if (snap == null && open && Environment.TickCount64 - _nativeClosedAt < 1000)
        {
            snap = EditorAfterClose(seq, null);
            Log.Debug($"список 1С закрыт, редактор активен={snap != null}");
        }
        if (snap == null) { Post(new RefreshResult(seq, open, Rectangle.Empty, new List<Suggestion>(), "", 0, null)); return; }
        if (native == null && TryTyping(seq, snap)) return;
        long tRead = sw.ElapsedMilliseconds;

        var ctx = CodeContext.Parse(snap.Before);
        _dirty = true;
        // Re-read the whole module at most every 1.5 s; big modules only in typing pauses (IdleReindex),
        // so long modules do not add latency to every keystroke.
        var model = _engine.Model;
        bool stale = (DateTime.UtcNow - _indexedAt).TotalMilliseconds > 1500;
        bool idle = Environment.TickCount64 - Volatile.Read(ref _lastKeyTicks) > 700;
        if (!_indexedDocument.Matches(snap.Document) || model == null || stale && (model.LineCount < 3000 || idle) || (DateTime.UtcNow - _indexedAt).TotalSeconds > 15)
            Reindex(snap);
        else if (ctx.InStringOrComment && model.LineCount < 3000 && QueryCompletion.Extract(ModuleModel.Normalize(snap.Before)) != null || // query text: aliases may follow the caret on the same line
                 !model.HasLinesBefore(ModuleModel.Normalize(snap.Before), snap.Before.Length < EditorReader.TailLength))
            Reindex(snap); // text before the caret is not in the model: another module or new lines -> stale
        long tIndex = sw.ElapsedMilliseconds;

        bool atStart = snap.Before.Length < EditorReader.TailLength;
        var names = PrepareLive(snap, ctx, native);
        var items = _engine.Query(snap.Before, ctx, atStart, forced, nativeNames: names);
        if (native != null)
        {
            // UIA can expose only the first page. Never replace a complete 1C list with a copy of that page.
            if (!Fresh(seq)) return;
            if (!items.Any(i => !i.Candidate.NativeOnly)) { YieldToNative(seq); return; }
            Volatile.Write(ref _nativeClosedAt, Environment.TickCount64);
            bool restored = native.Dismiss(() => Fresh(seq) && _settings.Enabled && _settings.PreferOwnListAfterDot);
            Log.Debug($"список 1С после точки: вариантов {items.Count}, редактор активен={restored}");
            if (!restored)
            {
                if (!Fresh(seq)) { Log.Debug("список 1С закрыт, но запрос уже отменён"); return; }
                if (NativeCompletion.IsPopup(out _, out _, out _)) { YieldToNative(seq); return; }
                // The list is closed, only the focus came back late. Giving up here would leave the user with no list at all.
                if (EditorAfterClose(seq, snap) is not { } late)
                {
                    Log.Debug($"список 1С закрыт, редактор не вернулся, запрос актуален={Fresh(seq)}");
                    YieldToNative(seq);
                    return;
                }
                if (late.Before != snap.Before || late.After != snap.After) { RequestAgain(seq); return; }
                snap = late;
            }
        }
        var sig = _settings.ShowSignature || _settings.ParameterHints ? _engine.Signature(snap.Before, atStart) : null;
        Log.Debug($"prefix='{ctx.Prefix}' dot={ctx.AfterDot} new={ctx.AfterNew} str={ctx.InStringOrComment} -> {items.Count}" +
                  $"{(sig != null ? $" sig={sig.Sig.Name}#{sig.Active}" : "")} [read {tRead} ms, model {tIndex - tRead} ms, total {sw.ElapsedMilliseconds} ms]");
        var parameter = snap.Collapsed && _settings.ParameterHints ? ParameterForm.Label(sig, snap.After) : null;
        var anchor = parameter == null ? Rectangle.Empty : EditorReader.ArgumentLabelAnchor(snap);
        Post(new RefreshResult(seq, open, snap.CaretRect, items, ctx.Prefix, snap.CharWidth, sig, snap.Document, parameter, anchor));
    }

    internal static ModuleModel ModelFor(ModuleModel? previous, DocumentId owner, DocumentId current, string text)
    {
        if (!owner.Matches(current)) return new ModuleModel(text);
        if (previous != null && previous.Text == ModuleModel.Normalize(text)) return previous;
        return new ModuleModel(text, previous?.LastCaret ?? 0);
    }

    private void Reindex(EditorSnapshot snap)
    {
        // An empty document is valid. A failed UIA call must abort the request.
        string text = snap.Pattern.DocumentRange.GetText(-1);
        var model = ModelFor(_engine.Model, _indexedDocument, snap.Document, text);
        if (!ReferenceEquals(model, _engine.Model)) _engine.SetModel(model);
        _indexedDocument = snap.Document;
        _indexedAt = DateTime.UtcNow;
        _dirty = false;
    }

    private bool FastHintPending => _caretCheck && (_settings.ShowProblemHint || _settings.ShowTypeHints || _settings.PredictNext && _afterEnter) &&
        _engine.Model is { LineCount: <= 3000 }; // index + checks: about 60 ms at this size

    /// <summary>No keystrokes for a while: bring the model up to date so the next keystroke is fast.</summary>
    private void IdleReindex()
    {
        long last = Volatile.Read(ref _lastKeyTicks);
        try
        {
            if (!EditorReader.IsConfiguratorForeground(out uint pid))
            {
                if (_settings.Enabled) IdleQuery();
                return;
            }
            if (Environment.TickCount64 - last < (FastHintPending ? 180 : 700)) return;
            UpdateCatalog(pid);
            if (_dirty || last != _keyTicksIndexed || PanelNeedsModule()) // also Ctrl+V, Ctrl+Z, Delete: edits that requested no list
            {
                if (EditorReader.Read() is not { } snap) return;
                var sw = Stopwatch.StartNew();
                Reindex(snap);
                RememberTyping(snap);
                _keyTicksIndexed = last;
                Log.Debug($"фоновая переиндексация: {sw.ElapsedMilliseconds} мс");
            }
            CountProblems(); // no-op when the model has not changed
            PublishPanel(_caretCheck);
            if (_caretCheck)
            {
                _caretCheck = false;
                PredictNext();
                CaretHint();
            }
        }
        catch (Exception ex) { Log.Debug("idle reindex: " + ex.Message); }
    }

    /// <summary>Shows the problem of the caret line above it (problems come from the last idle check).</summary>
    private void CaretHint()
    {
        if (!_settings.ShowProblemHint && !_settings.ShowTypeHints) return;
        var model = _engine.Model;
        var probs = _problems;
        if (model == null || probs == null || !ReferenceEquals(model, _checkedModel)) return;
        if (!EditorReader.IsConfiguratorForeground(out _)) return;
        int seq = Volatile.Read(ref _seq), gen = Volatile.Read(ref _hintGen);
        var snap = EditorReader.Read();
        if (snap == null || !_indexedDocument.Matches(snap.Document) || snap.Before.Length == 0 && snap.After.Length == 0) return;
        string before = ModuleModel.Normalize(snap.Before);
        if (!snap.Collapsed || model.LocateCaretLine(before, snap.Before.Length < EditorReader.TailLength) is not int line) return;
        var p = !_settings.ShowProblemHint ? null : probs.Where(x => x.Line == line).OrderBy(x => x.Severity).ThenBy(x => x.Fix == null).FirstOrDefault();
        int newline = before.LastIndexOf('\n');
        int col = before.Length - newline - 1;
        bool located = (newline >= 0 || snap.Before.Length < EditorReader.TailLength) &&
            model.Lines[line].AsSpan().StartsWith(before.AsSpan(newline + 1), StringComparison.Ordinal);
        var type = located && p == null && _settings.ShowTypeHints ? LocalTypeNote(model, line, col) : null;
        var underline = located && _settings.UnderlineErrors && p is { Severity: Severity.Error or Severity.Warning }
            ? ProblemBounds(snap, model.Lines[line], col, p.Col) : Rectangle.Empty;
        var caret = snap.CaretRect;
        PostUi(() =>
        {
            if (!Fresh(seq) || gen != Volatile.Read(ref _hintGen)) return;
            _hintDocument = snap.Document;
            ShowHint(p, caret, type, underline);
        });
    }

    /// <summary>Problem count for the tray (only when the module changed).</summary>
    private void CountProblems()
    {
        var model = _engine.Model;
        bool unused = _settings.UnusedLocals;
        if (model == null || (ReferenceEquals(model, _checkedModel) && unused == _checkedUnusedLocals) || model.LineCount > 8000) return;
        var probs = Diagnostics.Check(model, _engine.Metadata, unused);
        _checkedUnusedLocals = unused;
        _problems = probs;
        _checkedModel = model;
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
        PostUi(() =>
        {
            if (!Fresh(seq) || !_settings.Enabled) return;
            if (EditorReader.IsConfiguratorForeground(out _))
                ShowNav(seq, title, new List<NavItem> { new(-1, 0, text, "", CandidateKind.Hint) }, caret);
            else if (EditorReader.IsEditorForeground(out _))
                _tray.ShowBalloonTip(3000, title, text, ToolTipIcon.Info);
        });

    private void DoCommand(Command cmd, int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null) return;
        Reindex(snap);
        var model = _engine.Model;
        if (model == null || !Fresh(seq)) return;
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        string beforeCommand = ModuleModel.Normalize(snap.Before);
        if (!atStart && cmd is Command.Definition or Command.Usages or Command.Rename)
        {
            // Explicit navigation must distinguish identical tails in different methods.
            if (EditorReader.ReadPrefix(snap) is not { } raw || !Fresh(seq)) return;
            string prefix = ModuleModel.Normalize(raw);
            if (!Navigation.ValidPrefix(model, prefix, beforeCommand)) return;
            beforeCommand = prefix;
            atStart = true;
        }
        int? line = model.LocateCaretLine(beforeCommand, atStart);
        var (word, afterDot) = Navigation.WordAt(beforeCommand, snap.After);
        var caret = snap.CaretRect;

        switch (cmd)
        {
            case Command.Definition:
                if (word.Length == 0) { Message(seq, "Перейти к определению", "Поставьте курсор на имя переменной или метода", caret); return; }
                if (afterDot)
                {
                    var md = _engine.Metadata;
                    var path = ModulePath(model, line, snap.Before);
                    if (md != null && path != null &&
                        md.ResolveModule(path)?.SourcePath is { } file && JumpToMethod(md, file, word, snap, seq)) return;
                    if (!Fresh(seq) || !EditorReader.IsFocused(snap.Document)) return;
                    if (md != null && path != null && md.MethodSource(path, word) is { } src)
                    {
                        var doc = new DocInfo { Title = src.title, Subtitle = src.location + " · любая клавиша закрывает", Code = src.code };
                        PostUi(() => ShowPeek(seq, doc, caret));
                        return;
                    }
                    if (md != null && RelatedObject(model, md, line, snap.Before, word) is { } related)
                    {
                        OpenRelated(related, md, snap, seq);
                        return;
                    }
                    Message(seq, "Перейти к определению", md == null
                        ? $"«{word}» — член другого модуля. Подключите выгрузку конфигурации (меню → Метаданные), чтобы смотреть код общих модулей"
                        : $"«{word}»: код не найден в выгрузке (смотрю общие модули и модули менеджеров)", caret);
                    return;
                }
                var def = Navigation.Definition(model, line, word, afterDot, CaretCol(beforeCommand));
                if (def == null) { Message(seq, "Перейти к определению", $"«{word}» не объявлено в этом модуле", caret); return; }
                GoTo(def, seq, snap.Document);
                return;

            case Command.Symbols:
            case Command.Search:
            case Command.Callers:
            case Command.Callees:
                StartSearch(cmd, word, afterDot, model, snap, seq);
                return;
            case Command.Forward:
            case Command.Back:
                var stack = cmd == Command.Back ? _back : _forward;
                var opposite = cmd == Command.Back ? _forward : _back;
                if (stack.Count == 0 || _historyOwner != snap.Document || line == null)
                { Message(seq, "История", "В этом направлении переходов нет", caret); return; }
                var (bl, bc) = stack[^1];
                if (bl >= model.LineCount) return;
                stack.RemoveAt(stack.Count - 1);
                opposite.Add((line.Value, CaretCol(snap.Before)));
                GoTo(new NavItem(bl, Math.Min(bc, model.Lines[bl].Length), "", "", CandidateKind.Hint), seq, snap.Document, push: false);
                return;

            case Command.Rename:
                if (word.Length == 0 || afterDot)
                {
                    Message(seq, "Переименовать", afterDot ? $"«{word}» — член другого объекта: переименовать можно только имена этого модуля" : "Поставьте курсор на имя", caret);
                    return;
                }
                int rcol = CaretCol(beforeCommand);
                if (line == null || !Navigation.Usages(model, line, word, false)
                    .Any(u => u.Line == line && u.Col <= rcol && rcol <= u.Col + word.Length))
                { Message(seq, "Переименовать", "Поставьте курсор на имя в коде модуля", caret); return; }
                var rdef = Navigation.Definition(model, line, word, false);
                if (rdef == null) { Message(seq, "Переименовать", $"«{word}» не объявлено в этом модуле: переименовать можно переменную, параметр или метод модуля", caret); return; }
                var rv = model.FindVar(word, model.MethodAt(line));
                var rm = rv == null ? model.FindMethod(word) : null;
                int rcount = Navigation.RenameCount(model, line, word);
                string rscope = rv is { Method: { } rmm } ? $"методе {rmm.Name}" : "модуле";
                PostUi(() => ShowRename(seq, word, line, rcol, rcount, rscope, rm?.Export == true, caret, snap.Document, model.Lines));
                return;

            case Command.DocComment:
                if (MethodForFormat(model, line) is not { } dmi) { Message(seq, "Описание метода", "Поставьте курсор в метод или на его заголовок", caret); return; }
                if (Navigation.DocComment(model, dmi) is not { } dc) { Message(seq, "Описание метода", $"У метода «{dmi.Name}» уже есть комментарий-описание", caret); return; }
                BeginExpansion(seq);
                try
                {
                    if (ApplyEdit(snap, model, dc.line, 0, dc.line, 0, "", dc.text, seq, "Описание метода"))
                    {
                        if (Fresh(seq) && EditorReader.IsFocused(snap.Document))
                            EditorReader.Select(snap.Pattern, dc.caretLine, dc.caretCol, dc.caretLine, dc.caretCol, null);
                        Log.Write($"описание метода {dmi.Name}");
                    }
                }
                finally { FinishExpansion(snap.Document); }
                return;

            case Command.Usages:
                if (word.Length == 0) { Message(seq, "Использования", "Поставьте курсор на имя", caret); return; }
                int usageCol = CaretCol(beforeCommand);
                var uses = Navigation.Usages(model, line, word, afterDot, usageCol);
                if (uses.Count == 0) { Message(seq, "Использования", $"«{word}» в коде модуля не используется", caret); return; }
                int cur = uses.FindIndex(u => u.Line == line && u.Col <= usageCol && usageCol <= u.Col + word.Length);
                if (cur < 0) cur = Math.Max(0, uses.FindIndex(u => u.Line == line));
                PostUi(() => ShowNav(seq, $"Использования «{word}»: {uses.Count}", uses, caret, cur, snap.Document));
                return;

            case Command.Structure:
                var st = Navigation.Structure(model);
                if (st.Count == 0) { Message(seq, "Структура модуля", "В модуле нет процедур и функций", caret); return; }
                var here = model.MethodAt(line);
                int sel = here == null ? 0 : Math.Max(0, st.FindIndex(x => x.Line == here.StartLine));
                PostUi(() => ShowNav(seq, $"Структура модуля: {model.Methods.Count} методов", st, caret, sel, snap.Document));
                return;

            case Command.Problems:
                bool unused = _settings.UnusedLocals;
                var probs = Diagnostics.Check(model, _engine.Metadata, unused);
                _checkedUnusedLocals = unused;
                _checkedModel = model;
                _problems = probs;
                PostUi(() => { _problemCount = probs.Count; UpdateTrayState(force: true); });
                if (probs.Count == 0) { Message(seq, "Проблемы", "Проблем не найдено ✓", caret); return; }
                var items = probs.Select(p => new NavItem(p.Line, p.Col, $"{p.Line + 1}: {p.Message}",
                    model.MethodAt(p.Line)?.Name ?? "",
                    p.Severity switch { Severity.Error => CandidateKind.Error, Severity.Warning => CandidateKind.Warning, _ => CandidateKind.Hint },
                    p.Message, p.Fix)).ToList();
                int near = Math.Max(0, items.FindIndex(i => i.Line >= (line ?? 0)));
                PostUi(() =>
                {
                    if (!Fresh(seq)) return;
                    _problemsDocument = snap.Document;
                    ShowNav(seq, $"Проблемы: {probs.Count}", items, caret, near, snap.Document);
                });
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

    private void GoTo(NavItem target, int seq, DocumentId document, bool push = true, EditorReader.OpenModule? editor = null)
    {
        var snap = EditorReader.Read();
        if (snap == null || !document.Matches(snap.Document) || !Fresh(seq)) return;
        if (target.Preview is { } preview)
        {
            if (editor != null && EditorReader.TryJump(document, editor, target.Line, () => Fresh(seq))) return;
            if (!Fresh(seq) || !EditorReader.IsFocused(document)) return;
            PostUi(() => ShowPeek(seq, preview, snap.CaretRect));
            return;
        }
        var model = _engine.Model;
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        int? cur = model?.LocateCaretLine(ModuleModel.Normalize(snap.Before), atStart);
        if (model == null || cur == null)
        {
            Reindex(snap);
            model = _engine.Model;
            cur = model?.LocateCaretLine(ModuleModel.Normalize(snap.Before), atStart);
        }
        if (model == null || cur == null || target.Line >= model.LineCount || !_indexedDocument.Matches(document)) return;
        if (!Fresh(seq) || !EditorReader.IsFocused(document)) return;
        if (push)
        {
            if (_historyOwner != snap.Document) _back.Clear();
            _historyOwner = snap.Document;
            _forward.Clear();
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
            if (!ReadyToType(snap.Document, 150) || !Fresh(seq)) return; // the user typed meanwhile: do not move the caret under them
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

        BeginExpansion(seq); // hold the user's keys: a click or arrow now would move the selection under the paste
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
            if (target != end && Fresh(seq) && EditorReader.IsFocused(snap.Document) && !EditorReader.Select(snap.Pattern, target, int.MaxValue, target, int.MaxValue, null)
                && ReadyToType(snap.Document) && Fresh(seq))
                TextInserter.Navigate((target < end ? TextInserter.VK_UP : TextInserter.VK_DOWN, Math.Abs(end - target)), (TextInserter.VK_END, 1));
        }
        finally { FinishExpansion(snap.Document); }
    }

    /// <summary>
    /// Replaces text from (l1, c1) to (l2, c2) of the module with <paramref name="newText"/>: selects the range through
    /// UIA (arrow keys as a fallback for whole lines), checks the selection, pastes through the clipboard (one Ctrl+Z
    /// undoes it) and gives the user's clipboard back. The caller holds the user's keys (_expanding). False on failure,
    /// after telling the user why.
    /// </summary>
    private bool ApplyEdit(EditorSnapshot snap, ModuleModel model, int l1, int c1, int l2, int c2, string oldText, string newText,
        int seq, string what, bool arrowFallback = false, bool quiet = false)
    {
        void Tell(string text) { if (quiet) Log.Debug($"{what}: {text}"); else Message(seq, what, text, snap.CaretRect); }
        bool Current() => ReadyToType(snap.Document, 1) && Fresh(seq);
        _pasteSent = false;
        if (quiet && ClipboardSwap.Unchanged(_badClipboard)) return false;
        if (!ReadyToType(snap.Document, 150, () => Fresh(seq)) || !Fresh(seq)) return false;
        string beforeText = snap.Pattern.DocumentRange.GetText(-1);
        if (ModuleModel.Normalize(beforeText) != model.Text) return false;
        int offset = EditorReader.NormOffset(model.Text, l1, c1);
        if (offset < 0 || !model.Text.AsSpan(offset).StartsWith(oldText, StringComparison.Ordinal)) return false;
        if (IsSemicolonInsertion(l1, c1, l2, c2, oldText, newText))
        {
            if (c1 > model.Lines[l1].Length) return false;
            if (!EditorReader.SelectionIs(snap.Pattern, offset, "") &&
                !EditorReader.Select(snap.Pattern, l1, c1, l2, c2, null, Current, beforeText)) return false;
            if (snap.Pattern.DocumentRange.GetText(-1) != beforeText ||
                !EditorReader.SelectionIs(snap.Pattern, offset, "") || !Current()) return false;

            // One Unicode key pair, never retry or fall back to paste after dispatch.
            InvalidateEditedModel();
            TextInserter.Replace(0, 0, ";");
            for (int i = 0; i < 16 && Fresh(seq); i++)
            {
                if (i > 0) Thread.Sleep(10);
                var actual = ModuleModel.Normalize(snap.Pattern.DocumentRange.GetText(-1));
                if (SemicolonApplied(model.Text, actual, offset)) return true;
                if (actual != model.Text) break;
            }
            if (Fresh(seq) && EditorReader.IsFocused(snap.Document))
                Tell("Не удалось подтвердить вставку «;». Проверьте строку перед повтором");
            return false;
        }
        string expected = model.Text[..offset] + newText + model.Text[(offset + oldText.Length)..];

        // clipboard first: the slow part (copying the user's data) must not sit between checking the selection and Ctrl+V
        RestoreQueryCopy();
        uint clipboard = ClipboardSwap.Stamp;
        long saving = Environment.TickCount64;
        var saved = ClipboardSwap.OnSta(ClipboardSwap.Save, readOnly: true);
        if (saved is not { Ok: true })
        {
            _badClipboard = clipboard;
            Tell("Не удалось сохранить содержимое буфера обмена — правка отменена, чтобы его не потерять");
            return false;
        }
        if (quiet && Environment.TickCount64 - saving > 400)
        {
            _badClipboard = clipboard; // typing is faster than copying this every time
            return false;
        }
        if (!Current() || !ClipboardSwap.Unchanged(saved.Stamp)) return false;
        bool uia = EditorReader.Select(snap.Pattern, l1, c1, l2, c2, oldText.Length > 0 ? oldText : null,
            Current, beforeText);
        string got = uia ? oldText : "";
        if (!uia && arrowFallback && c1 == 0 && c2 == model.Lines[l2].Length)
        {
            Log.Debug($"{what}: UIA-выделение не сработало, стрелками");
            if (!Current()) return false;
            TextInserter.Chord(TextInserter.VK_CONTROL, TextInserter.VK_HOME, extended: true);
            if (!Current()) return false;
            TextInserter.Navigate((TextInserter.VK_DOWN, l1));
            if (!Current()) return false;
            TextInserter.Select((TextInserter.VK_DOWN, l2 - l1), (TextInserter.VK_END, 1));
            int waits = 20 + l2 / 25; // thousands of arrows take 1C a while
            for (int i = 0; i < waits; i++)
            {
                Thread.Sleep(40);
                if (!Fresh(seq)) return false;
                got = SelectionText(snap.Pattern);
                if (got == oldText) break;
            }
            uia = got == oldText;
        }
        if (!uia || got != oldText)
        {
            if (got.Length > 0 && Current()) TextInserter.Navigate((TextInserter.VK_END, 1)); // drop the wrong selection: nothing must be typed over it
            Log.Write($"{what}: отменено, выделилось {got.Length} символов вместо {oldText.Length}");
            Tell("Не удалось выделить текст в редакторе — повторите (если не поможет, разверните свёрнутые области)");
            return false;
        }

        // right before Ctrl+V: still the same selection / caret (a mouse click is not held back like keys)
        bool StillThere() => EditorReader.SelectionIs(snap.Pattern, offset, oldText);
        if (!StillThere() || !Current()) return false;
        uint stamp = ClipboardSwap.OnSta(() => ClipboardSwap.SetText(newText.Replace("\n", "\r\n"), saved));
        if (stamp == 0)
        {
            Tell("Буфер обмена занят или изменён — правка отменена");
            return false;
        }
        try
        {
            if (snap.Pattern.DocumentRange.GetText(-1) != beforeText ||
                !StillThere() || !Current() || !ClipboardSwap.Unchanged(stamp)) return false;
            ClipboardSwap.Settle();
            if (!StillThere() || !Current() || !ClipboardSwap.Unchanged(stamp)) return false;
            _pasteSent = true;
            TextInserter.Chord(TextInserter.VK_CONTROL, TextInserter.VK_V);
            bool pasted = false, probed = false;
            for (int i = 0; i < 75 && !pasted; i++)
            {
                Thread.Sleep(40);
                string now = snap.Pattern.DocumentRange.GetText(-1);
                pasted = ModuleModel.Normalize(now) == expected;
                if (quiet && i == 10 && now == beforeText && (probed = true) && PasteIgnored(snap, offset, oldText, beforeText, Current))
                {
                    Log.Write($"{what}: 1С не приняла вставку из буфера обмена, ввод по символам");
                    _pasteSent = false;
                    return false;
                }
            }
            if (!pasted)
            {
                _dirty = true;
                Message(seq, what, "Вставка не подтверждена. Проверьте текст перед повтором", snap.CaretRect);
                return false;
            }
            if (probed) // a late paste: the arrow key has moved the caret past the inserted text
            {
                var (l, c) = QueryPosition(expected, offset + newText.Length);
                if (!EditorReader.Select(snap.Pattern, l, c, l, c, null, Current)) _acceptCaret = _ => false;
            }
        }
        finally
        {
            ClipboardSwap.OnSta(() => { ClipboardSwap.Restore(saved, stamp); return true; });
        }
        InvalidateEditedModel();
        return true;
    }

    private void InvalidateEditedModel()
    {
        _indexedAt = DateTime.MinValue;
        _dirty = true;
        _checkedModel = null;
        _problems = null;
    }

    internal static bool IsSemicolonInsertion(int l1, int c1, int l2, int c2, string oldText, string newText) =>
        l1 >= 0 && c1 >= 0 && l1 == l2 && c1 == c2 && oldText.Length == 0 && newText == ";";

    internal static bool SemicolonApplied(string before, string after, int offset) =>
        (uint)offset <= (uint)before.Length && after.Length == before.Length + 1 && after[offset] == ';' &&
        before.AsSpan(0, offset).SequenceEqual(after.AsSpan(0, offset)) &&
        before.AsSpan(offset).SequenceEqual(after.AsSpan(offset + 1));

    /// <summary>Alt+Enter: verify the same problem against the current document before editing.</summary>
    private void DoFix(FixJob job, int seq)
    {
        var timer = Stopwatch.StartNew();
        var snap = EditorReader.Read();
        if (snap == null || !job.Document.Matches(snap.Document)) return;
        Reindex(snap);
        var model = _engine.Model;
        if (model == null || !Fresh(seq)) return;
        var problems = ReferenceEquals(model, _checkedModel) && _problems != null && _checkedUnusedLocals == _settings.UnusedLocals
            ? _problems : Diagnostics.Check(model, _engine.Metadata, _settings.UnusedLocals);
        var p = problems.FirstOrDefault(x =>
            x.Line == job.Line && x.Message == job.Message && x.Fix == job.Edit);
        if (p?.Fix is not { } fix) { Message(seq, "Исправление", "Проблема уже исправлена или код изменился", snap.CaretRect); return; }
        string old = model.Lines[fix.Line][Math.Min(fix.Col, model.Lines[fix.Line].Length)..Math.Min(fix.EndCol, model.Lines[fix.Line].Length)];
        BeginExpansion(seq);
        try
        {
            if (!ApplyEdit(snap, model, fix.Line, fix.Col, fix.Line, fix.EndCol, old, fix.Text, seq, "Исправление")) return;
            if (fix.CaretLine >= 0 && Fresh(seq) && EditorReader.IsFocused(snap.Document)) EditorReader.Select(snap.Pattern, fix.CaretLine, fix.CaretCol, fix.CaretLine, fix.CaretCol, null);
            Log.Write($"исправление: {fix.Title} (строка {fix.Line + 1}, {timer.ElapsedMilliseconds} мс)");
        }
        finally { FinishExpansion(snap.Document); }
    }

    private void QueueRename(RenameJob job)
    {
        HideNav();
        QueueWorker(seq => DoRename(job, seq));
    }

    private void ToggleRename(int index)
    {
        if (_previewPlan == null || _renameInput?.Selection is not { } selected || index < 0 || index >= _previewPlan.Count) return;
        var hit = _previewPlan.Hits[index];
        if (hit == _lockedHit) return;
        if (!selected.Remove(hit)) selected.Add(hit);
        var plan = _previewPlan;
        _nav.BeginInvoke(() =>
        {
            if (_nav.Visible && _previewPlan == plan && _renameInput != null)
            {
                int keep = _nav.Selected?.Candidate.Index ?? 0;
                _nav.Replace(PreviewRows(_renameInput, plan));
                _nav.MoveSelection(keep);
            }
        });
    }

    private List<Suggestion> PreviewRows(RenameJob job, RenamePlan plan)
    {
        _nav.FooterText = $"{job.Selection!.Count}/{plan.Count} · Пробел — выбор · Enter — применить · Esc — отмена";
        var rows = new List<Suggestion>();
        foreach (var hit in plan.Hits)
        {
            var (line, col) = hit;
            var raw = job.Source[line];
            string before = raw[Math.Max(0, col - 20)..col].TrimStart();
            string after = Navigation.Short(raw[(col + job.word.Length)..].TrimEnd(), 28);
            string mark = hit == _lockedHit ? "[=]" : job.Selection.Contains(hit) ? "[x]" : "[ ]";
            string text = $"{mark} {line + 1}:{col + 1}  {before}{raw.Substring(col, job.word.Length)} → {job.name}{after}";
            rows.Add(new Suggestion(new Candidate(text, CandidateKind.Local)
                { Index = rows.Count, Detail = hit == _lockedHit ? "объявление" : "" }, 0, null));
        }
        return rows;
    }

    private void DoRename(RenameJob job, int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null || !job.Document.Matches(snap.Document)) return;
        Reindex(snap);
        var model = _engine.Model;
        if (model == null || !Fresh(seq)) return;
        if (!job.Source.SequenceEqual(model.Lines))
        { Message(seq, "Переименовать", "Модуль изменился. Повторите переименование", snap.CaretRect); return; }
        var (plan, err) = Navigation.Rename(model, job.line, job.word, false, job.name, job.Selection);
        if (plan == null) { Message(seq, "Переименовать", err ?? "Не удалось", snap.CaretRect); return; }
        if (job.Selection == null)
        {
            var def = Navigation.Definition(model, job.line, job.word, false);
            if (def == null || !plan.Hits.Contains((def.Line, def.Col)))
            { Message(seq, "Переименовать", "Не удалось подтвердить объявление", snap.CaretRect); return; }
            var preview = job with { Selection = plan.Hits.ToHashSet() };
            PostUi(() =>
            {
                if (!Fresh(seq) || !_settings.Enabled || !EditorReader.IsConfiguratorForeground(out _)) return;
                HidePopup();
                HideHint();
                _previewPlan = plan;
                _nav.ToggleOnClick = true;
                _lockedHit = (def.Line, def.Col);
                _renameInput = preview;
                _nav.ShowAt(snap.CaretRect, PreviewRows(preview, plan), 0, 0);
            });
            return;
        }
        string oldText = string.Join("\n", model.Lines[plan.From..(plan.To + 1)]);
        string newText = string.Join("\n", plan.NewLines);
        BeginExpansion(seq);
        try
        {
            if (!ApplyEdit(snap, model, plan.From, 0, plan.To, model.Lines[plan.To].Length, oldText, newText, seq, "Переименовать", arrowFallback: true)) return;
            Log.Write($"переименовано «{job.word}» → «{job.name}»: {plan.Count} мест");
            if (job.line is int l && l < model.LineCount && Fresh(seq) && EditorReader.IsFocused(job.Document))
            {
                int shift = plan.Hits.Count(h => h.line == l && h.col + job.word.Length <= job.col);
                int col = job.col + shift * (job.name.Length - job.word.Length);
                EditorReader.Select(snap.Pattern, l, col, l, col, null);
            }
        }
        finally { FinishExpansion(snap.Document); }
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
        void Report(string message, bool ok) => PostUi(() =>
        {
            if (gen == Volatile.Read(ref _metadataGen)) MetadataLoaded(message, ok);
        });
        void Deliver(MetadataIndex? idx)
        {
            lock (_lock)
            {
                if (gen != _metadataGen) return; // a newer request superseded this one
                _loadedMetadata = idx; _metadataReady = true;
            }
            _signal.Set();
        }
        if (path.Length == 0) { _engine.Intents.Config = null; Deliver(null); return; }
        var previous = _engine.Metadata?.Config;
        if (previous != null && !string.Equals(previous.Root, path, StringComparison.OrdinalIgnoreCase))
        {
            _engine.SetMetadata(null);
            _engine.Intents.Config = null;
            _checkedModel = null;
            _problems = null;
            previous = null;
        }
        new Thread(() =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var cfg = ConfigMetadata.Load(path, previous);
                if (cfg == null) { Report("не найден Configuration.xml", false); return; }
                var idx = new MetadataIndex(cfg);
                if (idx.ObjectCount == 0)
                {
                    Report("в выгрузке нет объектов — нужна иерархическая выгрузка в файлы", false);
                    return;
                }
                if (gen != Volatile.Read(ref _metadataGen)) return;
                cfg.Workspace = WorkspaceIndex.Load(cfg.Root, previous?.Workspace, () => gen != Volatile.Read(ref _metadataGen) || _stopping);
                if (gen != Volatile.Read(ref _metadataGen) || _stopping) return;
                cfg.Prepare();
                Log.Debug($"Индекс: обновлено модулей {cfg.Workspace.Changed}, XML из кэша {cfg.ReusedXml}");
                Deliver(idx);
                string status = $"{(cfg.Name.Length > 0 ? cfg.Name : "конфигурация")}: {idx.ObjectCount} объектов";
                Log.Write($"метаданные загружены за {sw.ElapsedMilliseconds} мс — {status}");
                Report(status, true);
                if (_settings.PredictNext && (cfg.Workspace.Changed > 0 || _engine.Intents.Config == null)) LearnHabits(cfg.Root, gen);
            }
            catch (Exception ex)
            {
                Log.Write("metadata: " + ex);
                Report("ошибка загрузки", false);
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
    private void Replay(AcceptJob job)
    {
        if (job.ReplayVk != 0 && ReadyToType(job.Document) && Fresh(job.Seq)) TextInserter.Press(job.ReplayVk);
    }

    private void DoAccept(AcceptJob job)
    {
        bool inserted;
        _workerExpansion = job.Seq;
        _awaitWorker = false;
        _acceptCaret = null;
        try { inserted = InsertAccepted(job); }
        finally { FinishExpansion(job.Document, _acceptCaret); }
        if (inserted) ContinueAfter(job);
    }

    /// <summary>True when a plain (not template) text was typed into the editor.</summary>
    private bool InsertAccepted(AcceptJob job)
    {
        // Re-read the prefix instead of trusting the one shown: the user may have typed more since, or 1C may
        // not have processed the last typed character yet (UIA calls can overtake queued keyboard input).
        EditorSnapshot? snap = null;
        CodeContext ctx = default;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Thread.Sleep(30);
            // 1C may open its own list between the choice and the insertion.
            bool native = NativeCompletion.IsPopup(out _, out _, out _);
            if (native) _nativeClosedAt = Environment.TickCount64;
            if (native && (!_settings.PreferOwnListAfterDot || NativeCompletion.Read()?.Dismiss(() => Fresh(job.Seq)) != true &&
                NativeCompletion.IsPopup(out _, out _, out _)))
            {
                if (attempt < 2 && _settings.PreferOwnListAfterDot && Fresh(job.Seq)) continue;
                Log.Write("вставка отменена: открыт список 1С");
                return false;
            }
            snap = EditorReader.ReadActive();
            if (snap == null && Environment.TickCount64 - _nativeClosedAt < 1000) snap = EditorAfterClose(job.Seq, null); // the focus comes back late
            if (snap == null || !MayReplay(job.Document, snap.Document, job.Seq, Volatile.Read(ref _seq), snap.Collapsed)) return false;
            ctx = CodeContext.Parse(snap.Before);
            if (ctx.Prefix.StartsWith(job.ShownPrefix, StringComparison.OrdinalIgnoreCase)) break;
            if (attempt == 2)
            {
                // caret moved (click, other window): inserting now would corrupt the text
                Log.Write($"вставка отменена: ожидался префикс '{job.ShownPrefix}', в редакторе '{ctx.Prefix}'");
                Replay(job);
                return false;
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
                    return false;
                }
                eat += expr.Length + 1;
            }
            if (job.Document.Query) ExpandQuery(job.Snippet.Body, snap!, eat, tail, job.Seq);
            else ExpandSnippet(job.Snippet, snap!, eat, tail, job.Seq);
            if (job.IntentId != null) _engine.Intents.Taken(job.IntentId);
            else _engine.Usage.Record(job.Text);
            _indexedAt = DateTime.MinValue;
            return false;
        }
        if (PasteWord(snap!, ctx.Prefix, tail, job) is not { } pasted)
        {
            if (!ReadyToType(job.Document) || !Fresh(job.Seq)) return false;
            if (Remainder(ctx.Prefix, tail, job.Insert) is { } rest) TextInserter.Replace(0, 0, rest);
            else TextInserter.Replace(ctx.Prefix.Length, tail, job.Insert);
        }
        else if (!pasted) return false;
        _engine.Usage.Record(job.Text);
        _indexedAt = DateTime.MinValue;
        Log.Debug($"accepted '{job.Insert}' replacing '{ctx.Prefix}' (+{tail} after caret)");
        return true;
    }

    private void ContinueAfter(AcceptJob job)
    {
        string insert = job.Insert;

        if (insert.EndsWith('.'))
        {
            // "Справочник." in query text: continue with the table list
            Thread.Sleep(40);
            int s2;
            lock (_lock)
            {
                if (!Fresh(job.Seq)) return;
                s2 = _pendingSeq = Interlocked.Increment(ref _seq);
            }
            DoRefresh(s2, open: true, forced: false);
        }
        else if (insert.EndsWith('(') && (_settings.ShowSignature || _settings.ParameterHints))
        {
            // show parameter info right away for the call we just opened
            Thread.Sleep(40);
            int seq;
            lock (_lock)
            {
                if (!Fresh(job.Seq)) return;
                seq = _pendingSeq = Interlocked.Increment(ref _seq);
            }
            DoRefresh(seq, open: false, forced: false);
        }
    }

    /// <summary>
    /// Inserts a word as one paste: 1C undoes typed text letter by letter. Null: nothing has been changed, type it
    /// (a console, a huge module, a clipboard that cannot be saved). False: the text is no longer what we expected.
    /// </summary>
    private bool? PasteWord(EditorSnapshot snap, string prefix, int tail, AcceptJob job)
    {
        if (job.Document.Query || Remainder(prefix, tail, job.Insert) is { Length: < 2 } || _engine.Model is { LineCount: > 5000 }) return null;
        var sw = Stopwatch.StartNew();
        if (!QueryText(snap, out var source, out int caret) || caret < prefix.Length || caret + tail > source.Length) return null;
        var (line, col) = QueryPosition(source, caret);
        if (ApplyEdit(snap, new ModuleModel(source), line, col - prefix.Length, line, col + tail, source[(caret - prefix.Length)..(caret + tail)],
                job.Insert, job.Seq, "Вставка слова", quiet: true))
        {
            Log.Debug($"слово вставлено целиком за {sw.ElapsedMilliseconds} мс");
            return true;
        }
        return Untouched(snap, line, col, job.Seq) != null ? null : false;
    }

    /// <summary>
    /// Has 1C handled Ctrl+V without pasting anything? Keys are handled in order, so once an arrow key sent after it
    /// has dropped the selection and the text is still the same, the paste cannot come later.
    /// </summary>
    private static bool PasteIgnored(EditorSnapshot snap, int offset, string selected, string text, Func<bool> current)
    {
        if (selected.Length == 0 || !current()) return false;
        TextInserter.Navigate((TextInserter.VK_RIGHT, 1));
        for (int i = 0; i < 25; i++)
        {
            Thread.Sleep(20);
            if (EditorReader.SelectionIs(snap.Pattern, offset + selected.Length, "")) return snap.Pattern.DocumentRange.GetText(-1) == text;
        }
        return false;
    }

    /// <summary>What is left to type when the word already starts with the typed prefix; null: the prefix has to be replaced.</summary>
    internal static string? Remainder(string prefix, int tail, string insert) =>
        tail == 0 && insert.StartsWith(prefix, StringComparison.Ordinal) ? insert[prefix.Length..] : null;

    /// <summary>
    /// After a failed ApplyEdit: drops the selection it may have left and returns the editor if the text may be typed
    /// instead. Null once Ctrl+V has been sent: 1C may still process it, and the text would appear twice.
    /// </summary>
    private EditorSnapshot? Untouched(EditorSnapshot snap, int line, int col, int seq)
    {
        if (_pasteSent)
        {
            _acceptCaret = _ => false; // the held keys would land in an unknown place
            return null;
        }
        if (!Fresh(seq) || EditorReader.Read() is not { } now || !now.Document.Matches(snap.Document)) return null;
        if ((!now.Collapsed || now.Before != snap.Before) && EditorReader.IsFocused(snap.Document))
        {
            EditorReader.Select(snap.Pattern, line, col, line, col, null, () => Fresh(seq));
            now = EditorReader.Read();
        }
        return now is { Collapsed: true } && now.Document.Matches(snap.Document) && now.Before == snap.Before && now.After == snap.After ? now : null;
    }

    /// <summary>
    /// Inserts a template as one paste, so that one Ctrl+Z takes it back. Typing line by line is the fallback for an
    /// editor that refuses the selection or a clipboard that cannot be saved: only if the text is still untouched.
    /// </summary>
    private void ExpandSnippet(Snippets.Snippet sn, EditorSnapshot snap, int prefixLen, int tail, int seq)
    {
        if (!QueryText(snap, out var source, out int caret) || caret < prefixLen || caret + tail > source.Length)
        {
            Log.Debug($"шаблон '{sn.Name}': позиция не определена, ввод по строкам");
            TypeSnippet(sn, snap, prefixLen, tail, seq);
            return;
        }
        int start = caret - prefixLen;
        var (line, col) = QueryPosition(source, start);
        var (text, stop) = Snippets.Text(sn.Body, source[(start - col)..start]);
        if (!ApplyEdit(snap, new ModuleModel(source), line, col, line, col + prefixLen + tail, source[start..(caret + tail)], text, seq, "Шаблон", quiet: true))
        {
            if (Untouched(snap, line, col + prefixLen, seq) is { } now) TypeSnippet(sn, now, prefixLen, tail, seq);
            return;
        }
        if (stop < text.Length)
        {
            var (l, c) = QueryPosition(source[..start] + text, start + stop);
            if (!EditorReader.Select(snap.Pattern, l, c, l, c, null, () => Fresh(seq) && EditorReader.IsFocused(snap.Document)))
            {
                Log.Write($"шаблон '{sn.Name}': не удалось поставить курсор");
                _acceptCaret = _ => false; // keys typed for $0 must not land after the template
            }
        }
        Log.Debug($"шаблон '{sn.Name}' вставлен целиком");
    }

    /// <summary>
    /// Types a template line by line. After each Enter, 1C applies its own auto-indent (and may add '|' inside
    /// a string), so we read the new line back and replace that with our indentation. Then the caret is moved
    /// to the $0 marker with arrow keys.
    /// </summary>
    private void TypeSnippet(Snippets.Snippet sn, EditorSnapshot snap, int prefixLen, int tail, int seq)
    {
        var lines = Snippets.Lines(sn.Body);
        string lineBefore = snap.Before[(snap.Before.LastIndexOf('\n') + 1)..];
        lineBefore = lineBefore[..Math.Max(0, lineBefore.Length - prefixLen)];
        string baseIndent = new string(lineBefore.TakeWhile(c => c is ' ' or '\t').ToArray());

        int caretLine = -1, fromEnd = 0;
        if (!ReadyToType(snap.Document) || !Fresh(seq)) return;
        TextInserter.Replace(prefixLen, tail, lines[0].text);
        if (lines[0].caret >= 0) { caretLine = 0; fromEnd = lines[0].text.Length - lines[0].caret; }
        for (int i = 1; i < lines.Count; i++)
        {
            if (EditorReader.Read() is not { } last || last.Document != snap.Document) return;
            string prev = last.Before;
            if (!ReadyToType(snap.Document) || !Fresh(seq)) { Log.Write($"шаблон '{sn.Name}' прерван: окно сменилось или зажат модификатор"); return; }
            TextInserter.Replace(0, 0, "\n");
            // wait until 1C has processed Enter (a UIA read can overtake queued input), else indents double up
            EditorSnapshot? s = null;
            for (int k = 0; k < 10; k++)
            {
                Thread.Sleep(20);
                s = EditorReader.Read();
                if (s == null || s.Document != snap.Document) return;
                string tailLine = s.Before[(s.Before.LastIndexOf('\n') + 1)..];
                if (s.Before != prev && tailLine.All(c => c is ' ' or '\t' or '|')) break;
            }
            if (s == null || s.Before == prev) { Log.Write($"шаблон '{sn.Name}' прерван: редактор недоступен"); return; }
            string cur = s.Before[(s.Before.LastIndexOf('\n') + 1)..];
            if (cur.Length > 200 || !cur.All(c => c is ' ' or '\t' or '|')) return;
            int del = cur.Length;
            var (indent, text, caret) = lines[i];
            if (!ReadyToType(snap.Document) || !Fresh(seq)) return;
            TextInserter.Replace(del, 0, baseIndent + new string('\t', indent) + text);
            if (caret >= 0) { caretLine = i; fromEnd = text.Length - caret; }
        }
        int up = caretLine >= 0 ? lines.Count - 1 - caretLine : 0;
        if (!ReadyToType(snap.Document) || !Fresh(seq)) return; // Shift/Ctrl + arrows would select or jump instead of moving the caret
        if (up > 0) TextInserter.Navigate((TextInserter.VK_UP, up), (TextInserter.VK_END, 1), (TextInserter.VK_LEFT, fromEnd));
        else if (fromEnd > 0) TextInserter.Navigate((TextInserter.VK_LEFT, fromEnd));
        Log.Debug($"шаблон '{sn.Name}': {lines.Count} строк");
    }

    /// <summary>Same Configurator still in front and no modifier held (waits up to tries×20 ms for modifiers to be released).</summary>
    private static bool ReadyToType(DocumentId document, int tries = 25, Func<bool>? stillCurrent = null)
    {
        for (int i = 0; i < tries; i++)
        {
            if (stillCurrent?.Invoke() == false || !EditorReader.IsEditorForeground(out uint fg) ||
                fg != (uint)document.ProcessId) return false;
            bool mods = Native.IsDown(Native.VK_SHIFT) || Native.IsDown(Native.VK_CONTROL) || Native.IsDown(Native.VK_MENU)
                        || Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN);
            if (!mods) return EditorReader.IsFocused(document);
            if (i + 1 < tries) Thread.Sleep(20);
        }
        return false;
    }

    /// <summary>Worker: holds the user's keys while it edits the text.</summary>
    private void BeginExpansion(int seq)
    {
        _workerExpansion = seq;
        lock (_typeAhead)
        {
            if (!Fresh(seq)) return; // the UI thread has already started a newer hold
            _expansionSeq = seq;
            _typeAhead.Clear();
            _replayHeld = 0;
            _holdPlain = false;
            _expanding = true;
        }
    }

    /// <summary>UI thread: keys typed right after Tab wait for the insertion, otherwise they would cancel it.</summary>
    private void HoldForAccept(int seq, bool plain)
    {
        lock (_typeAhead)
        {
            // A replayed Tab starts the next insertion: the keys pressed during that replay are still waiting.
            if (!(_expanding && _replaySeq == _expansionSeq && !_replayStopped)) _typeAhead.Clear();
            _replayHeld = 0;
            _expansionSeq = seq;
            _holdPlain = plain; // Esc or Ctrl+key still cancels a long template
            _awaitWorker = true;
            _heldSince = Environment.TickCount64;
            _expanding = true;
        }
    }

    /// <summary>UI timer: the worker is busy (a huge module, 1C not responding). Give the keys back instead of freezing the input.</summary>
    private void ReleaseStuckAccept()
    {
        if (!_expanding || !_awaitWorker || Environment.TickCount64 - _heldSince < 700) return;
        // A letter replayed under a held Ctrl would become a shortcut: wait for the next tick.
        if (Native.IsDown(Native.VK_SHIFT) || Native.IsDown(Native.VK_CONTROL) || Native.IsDown(Native.VK_MENU) ||
            Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN)) return;
        lock (_lock)
        {
            if (_pendingAccept == null) return; // already being inserted
            _pendingAccept = null;
        }
        List<(Keys vk, bool shift, bool ctrl)> keys;
        int seq;
        lock (_typeAhead) { _expanding = _awaitWorker = false; seq = _expansionSeq; keys = new(_typeAhead); _typeAhead.Clear(); }
        // A click elsewhere changes the seq: never type at another place.
        bool replay = Fresh(seq) && EditorReader.IsEditorForeground(out _);
        Log.Write($"вставка отменена: редактор 1С не отвечает{(replay || keys.Count == 0 ? "" : $", пропущено нажатий: {keys.Count}")}");
        if (replay && keys.Count > 0) TextInserter.ReplayKeys(keys);
    }

    internal static bool MayReplay(DocumentId expected, DocumentId actual, int started, int current, bool collapsed) =>
        expected.Matches(actual) && started == current && collapsed;

    /// <summary>Letters reach the module through an open 1C list; Tab or Enter would choose its item.</summary>
    private bool HeldLettersForNativeList(DocumentId document)
    {
        if (!NativeCompletion.IsPopup(out _, out _, out uint owner) || owner != (uint)document.ProcessId) return false;
        lock (_typeAhead) return _typeAhead.TrueForAll(k => !k.ctrl && IsCharKey(k.vk));
    }

    /// <summary>
    /// Ends the hold and replays the keys the user typed meanwhile, in order. All slow checks run while the keys are
    /// still held: a key slipping through before the replay would change the order and cancel the rest.
    /// </summary>
    private void FinishExpansion(DocumentId document, Func<EditorSnapshot, bool>? replayAt = null)
    {
        int seq = _workerExpansion;
        bool moved = false, first = true;
        // The hold ends only when nothing is left to replay: a key pressed during the replay must not overtake the held ones.
        while (true)
        {
            bool replay = false;
            List<(Keys vk, bool shift, bool ctrl)> keys = new();
            try
            {
                lock (_typeAhead)
                {
                    if (_expansionSeq != seq) return; // a newer hold belongs to another insertion
                    if (_typeAhead.Count == 0) { _expanding = false; return; }
                }
                if (!first) replay = !_replayStopped && (HeldLettersForNativeList(document) || ReadyToType(document)); // the caret has been checked, only the queue goes on
                // A failed paste may leave an entire method selected. Never replay typing over it.
                else if (ReadyToType(document) && EditorReader.ReadActive() is { } current &&
                    MayReplay(document, current.Document, seq, Volatile.Read(ref _seq), current.Collapsed))
                {
                    moved = replayAt != null && !replayAt(current);
                    replay = !moved && Fresh(seq) && ReadyToType(document, 1);
                }
                else if (replayAt == null && _holdPlain) replay = HeldLettersForNativeList(document);
            }
            finally
            {
                lock (_typeAhead)
                    if (_expansionSeq == seq)
                    {
                        if (!replay) _expanding = false;
                        else if (first) { _replayStopped = false; _replaySeq = seq; }
                        keys = new(_typeAhead);
                        _typeAhead.Clear();
                    }
            }
            if (keys.Count == 0) return;
            if (!replay || first && !Fresh(seq))
            {
                lock (_typeAhead) if (_expansionSeq == seq) { _expanding = false; _typeAhead.Clear(); }
                Log.Write($"{(moved ? "Автовставка: позиция курсора не подтверждена" : "Ввод во время вставки отменён")}, пропущено нажатий: {keys.Count}");
                if (moved) PostUi(() => _tray.ShowBalloonTip(3500, "OneCAssist", "Проверьте строку после автовставки. Позиция курсора изменилась, повтор ввода отменён.", ToolTipIcon.Warning));
                return;
            }
            TextInserter.ReplayKeys(keys);
            first = false;
        }
    }

    protected override void ExitThreadCore()
    {
        _stopping = true;
        _signal.Set();
        _stateTimer.Stop();
        StopPanel();
        _hook.Dispose();
        _mouse?.Dispose();
        _foreground?.Dispose();
        _engine.Usage.Save();
        _tray.Visible = false;
        RestoreQueryCopy();
        _tray.Dispose();
        _popup.Dispose();
        _doc.Dispose();
        _sig.Dispose();
        _parameter.Dispose();
        _ghost.Dispose();
        _nav.Dispose();
        _hint.Dispose();
        _menu?.Dispose();
        _fonts?.Dispose();
        foreach (var i in _icons.Values) i.Dispose();
        ClipboardSwap.WaitRestored(); // the user's data, if another program has been holding the clipboard
        base.ExitThreadCore();
    }
}
