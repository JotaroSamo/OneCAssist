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

    private sealed record AcceptJob(string Insert, string Text, bool ReplaceWord, string ShownPrefix, Snippets.Snippet? Snippet, ushort ReplayVk);

    private readonly KeyboardHook _hook;
    private readonly MouseHook? _mouse;
    private string _shownPrefix = "";      // prefix the visible list was computed for (UI thread)
    private readonly PopupForm _popup = new();
    private readonly DocForm _doc = new();
    private readonly SignatureForm _sig = new();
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
        _popup.ItemClicked += Accept;
        _popup.SelectionChanged += () => _popup.BeginInvoke(UpdateDoc); // keep text measuring out of the hook callback
        ApplyStyle();

        _hook = new KeyboardHook { KeyDown = OnKeyDown };
        try { _mouse = new MouseHook { Event = OnMouse }; }
        catch (Exception ex) { Log.Write("mouse hook unavailable: " + ex.Message); }

        foreach (TrayState s in Enum.GetValues(typeof(TrayState))) _icons[s] = TrayIcons.Create(s);
        _tray = new NotifyIcon { Visible = true, ContextMenuStrip = BuildMenu() };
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

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("OneCAssist " + Program.Version) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Подсказки включены", null, (_, _) => ToggleEnabled()) { Checked = _settings.Enabled });
        menu.Items.Add(new ToolStripSeparator());

        var themes = new ToolStripMenuItem("Тема");
        foreach (var t in Theme.All)
        {
            var name = t.Name;
            themes.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => { _settings.Theme = name; Changed(); }) { Checked = _settings.Theme == name });
        }
        menu.Items.Add(themes);

        var sizes = new ToolStripMenuItem("Размер шрифта и окон");
        foreach (var sz in new[] { 6f, 7f, 8f, 9f, 10f, 11f, 12f, 14f, 16f })
        {
            var s = sz;
            string label = s + (s == 10f ? " (по умолчанию)" : s <= 7f ? " (очень мелко)" : "");
            sizes.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => { _settings.FontSize = s; Changed(); }) { Checked = Math.Abs(_settings.FontSize - s) < 0.1 });
        }
        menu.Items.Add(sizes);

        var rows = new ToolStripMenuItem("Строк в списке");
        foreach (var n in new[] { 5, 7, 10, 12, 15, 20 })
        {
            int r = n;
            rows.DropDownItems.Add(new ToolStripMenuItem(r.ToString(), null, (_, _) => { _settings.ListRows = r; Changed(); }) { Checked = _settings.ListRows == r });
        }
        menu.Items.Add(rows);
        menu.Items.Add(Toggle("Подсказка клавиш под списком", () => _settings.ShowFooter, v => _settings.ShowFooter = v));
        menu.Items.Add(Toggle("Показывать описание (Ctrl+Q)", () => _settings.ShowDocs, v => _settings.ShowDocs = v));
        menu.Items.Add(Toggle("Подсказка параметров при вводе «(»", () => _settings.ShowSignature, v => _settings.ShowSignature = v));
        menu.Items.Add(Toggle("Enter тоже вставляет", () => _settings.AcceptOnEnter, v => _settings.AcceptOnEnter = v));
        menu.Items.Add(Toggle("Вставлять скобки у методов", () => _settings.InsertParens, v => _settings.InsertParens = v));
        menu.Items.Add(Toggle("Шаблоны (Если…, Для Каждого…, Попытка…)", () => _settings.Snippets, v => _settings.Snippets = v));
        menu.Items.Add(new ToolStripMenuItem("Запускать вместе с Windows", null, (_, _) =>
        {
            if (!Autostart.Set(!Autostart.IsEnabled))
                _tray.ShowBalloonTip(3000, "OneCAssist", "Не удалось изменить автозапуск (подробности в логе).", ToolTipIcon.Warning);
            Changed();
        }) { Checked = Autostart.IsEnabled });

        var md = new ToolStripMenuItem("Метаданные конфигурации");
        md.DropDownItems.Add(new ToolStripMenuItem(_mdStatus) { Enabled = false });
        md.DropDownItems.Add(new ToolStripMenuItem("Указать папку выгрузки…", null, (_, _) => ChooseMetadataFolder()));
        if (_settings.MetadataPath.Length > 0)
        {
            md.DropDownItems.Add(new ToolStripMenuItem("Перечитать", null, (_, _) => LoadMetadata(_settings.MetadataPath)));
            md.DropDownItems.Add(new ToolStripMenuItem("Не использовать", null, (_, _) => { _settings.MetadataPath = ""; LoadMetadata(""); Changed(); }));
        }
        menu.Items.Add(md);
        menu.Items.Add(new ToolStripSeparator());
        if (File.Exists(Log.FilePath))
            menu.Items.Add("Открыть лог", null, (_, _) => { try { Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); } catch { } });
        menu.Items.Add("Выход", null, (_, _) => ExitThread());
        return menu;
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

    private ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set) =>
        new(text, null, (_, _) => { set(!get()); Changed(); }) { Checked = get() };

    private void Changed()
    {
        _settings.Save();
        ApplyStyle();
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = BuildMenu();
        // we are inside a Click handler of the old menu: dispose it after the handler returns
        if (old != null) _popup.BeginInvoke(() => old.Dispose());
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
            TrayState.Active => $"OneCAssist {Program.Version} — активен в Конфигураторе",
            TrayState.Idle => $"OneCAssist {Program.Version} — ждёт Конфигуратор",
            _ => $"OneCAssist {Program.Version} — на паузе",
        };
        if (state != TrayState.Active) HideAll();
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

        if (ctrl && alt && vk == Keys.Space) { Request(open: true, forced: true); return true; }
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
        if (!_popup.Visible && !_doc.Visible && !_sig.Visible) return;
        if (_popup.Visible && _popup.Bounds.Contains(p) || _doc.Visible && _doc.Bounds.Contains(p)) return; // our own windows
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
        if (_sig.Visible) _sig.Hide();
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
            bool signaled = _signal.WaitOne(700);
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

            if (!signaled) { IdleReindex(); continue; }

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
        if (!_dirty || Environment.TickCount64 - Volatile.Read(ref _lastKeyTicks) < 700) return;
        try
        {
            if (!EditorReader.IsConfiguratorForeground(out uint pid) || EditorReader.FocusedEditor(pid) is not { } tp) return;
            var sw = Stopwatch.StartNew();
            Reindex(tp);
            Log.Debug($"фоновая переиндексация: {sw.ElapsedMilliseconds} мс");
        }
        catch (Exception ex) { Log.Debug("idle reindex: " + ex.Message); }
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
            _expanding = true;
            try { ExpandSnippet(job.Snippet, snap!, ctx.Prefix.Length, tail); }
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

    /// <summary>Same Configurator still in front and no modifier held (waits up to ~0.5 s for modifiers to be released).</summary>
    private static bool ReadyToType(int pid)
    {
        for (int i = 0; i < 25; i++)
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
        _fonts?.Dispose();
        foreach (var i in _icons.Values) i.Dispose();
        base.ExitThreadCore();
    }
}
