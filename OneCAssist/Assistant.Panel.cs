using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using OneCAssist.Completion;
using OneCAssist.UI;

namespace OneCAssist;

/// <summary>Side panel next to the Configurator: placement and clicks on the UI thread, data on the worker.</summary>
internal sealed partial class Assistant
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);

    private readonly PanelForm _panel = new();
    private readonly PanelDock _dock = new();
    private readonly System.Windows.Forms.Timer _panelTimer = new() { Interval = 50 };
    private IntPtr _panelFront;               // foreground window at the last tick (UI)
    private bool _panelTopmost, _panelActive;
    private bool _panelInput;                 // letters go to the search field of the panel (UI)
    private string _panelFilter = "";
    private volatile bool _panelStale;        // the panel has been opened: publish even without changes
    private ModuleModel? _panelModel;         // what the panel shows (worker)
    private List<Problem>? _panelProblems;
    private int _panelLine = -1;
    private DocumentId _panelDocument;

    private bool PanelOn => _settings.Enabled && _settings.SidePanel;

    private void StartPanel()
    {
        _ = _panel.Handle;
        _panel.MethodClicked += PanelJump;
        _panel.ProblemClicked += PanelJump;
        _panel.FixClicked += PanelFix;
        _panel.TabClicked += problems =>
        {
            StopPanelInput();
            _settings.PanelProblems = problems;
            _settings.PanelCollapsed = false;
            PanelChanged();
        };
        _panel.ToggleClicked += () =>
        {
            StopPanelInput();
            _settings.PanelCollapsed = !_settings.PanelCollapsed;
            PanelChanged();
        };
        _panel.SearchClicked += StartPanelInput;
        _panelTimer.Tick += (_, _) => PanelTick();
    }

    private void StylePanel(Theme theme, UiFonts fonts)
    {
        _panel.ApplyStyle(theme, fonts);
        ApplyPanel();
    }

    private void PanelChanged()
    {
        _settings.Save();
        _menu?.Refresh();
        ApplyPanel();
    }

    /// <summary>Applies the settings: shows, hides or resizes the panel.</summary>
    private void ApplyPanel()
    {
        _panel.Configure(_settings.PanelCollapsed, _settings.PanelProblems);
        if (PanelOn)
        {
            if (_panelTimer.Enabled) { PanelTick(); return; }
            _panelStale = true;
            _panelFront = IntPtr.Zero;
            _panelTimer.Start();
            PanelTick();
            return;
        }
        StopPanelInput();
        if (!_panelTimer.Enabled) return;
        _panelTimer.Stop();
        _panel.Hide();
        _dock.Release();
    }

    private void PanelTick()
    {
        var (bounds, topmost) = _dock.Tick(_panel.WantedWidth, Native.IsDown(1) && !_panel.Bounds.Contains(Cursor.Position));
        if (bounds.IsEmpty)
        {
            if (_panel.Visible) { StopPanelInput(); _panel.Hide(); }
            return;
        }
        if (_panel.Bounds != bounds) _panel.Bounds = bounds;
        var front = Native.GetForegroundWindow();
        bool shown = !_panel.Visible;
        if (shown) _panel.Show();
        if (shown || front != _panelFront || topmost != _panelTopmost)
        {
            _panelFront = front;
            _panelTopmost = topmost;
            _dock.Place(_panel.Handle, topmost);
            bool active = PanelDock.ForegroundHost() == _dock.Host;
            if (_panelInput && !active) StopPanelInput();
            // Back from another program, perhaps to another Configurator: no key or click tells the worker about it.
            if (active && !_panelActive) _panelStale = true;
            _panelActive = active;
            Native.GetWindowThreadProcessId(_dock.Host, out uint pid);
            if (_panel.Data is { } data && data.Document.ProcessId != pid) _panel.SetData(null, -1);
        }
    }

    // ------------------------------------------------------------------ search field: keys come from the hook

    /// <summary>Ctrl+Alt+P: opens the panel with the search field; once more collapses it.</summary>
    private void PanelKey()
    {
        if (_panelInput)
        {
            StopPanelInput();
            _settings.PanelCollapsed = true;
            PanelChanged();
            return;
        }
        _settings.SidePanel = true;
        _settings.PanelCollapsed = _settings.PanelProblems = false;
        PanelChanged();
        StartPanelInput();
    }

    private void StartPanelInput()
    {
        HideAll();
        ActivateHost();
        _panelInput = true;
        _panelFilter = "";
        _panel.SetSearch(true, "");
    }

    private void StopPanelInput()
    {
        if (!_panelInput) return;
        _panelInput = false;
        _panelFilter = "";
        _panel.SetSearch(false, "");
    }

    // Hook callback: decide only, drawing comes later.
    private bool HandlePanelKey(Keys vk, bool ctrl, bool alt, bool win, bool shift)
    {
        if (IsModifier(vk)) return false;
        if (ctrl || alt || win)
        {
            if (ctrl && alt && !win && CommandKey(vk) == Command.Panel) return false; // collapses the panel
            _panel.BeginInvoke(StopPanelInput);
            return false;
        }
        switch (vk)
        {
            case Keys.Up: _panel.BeginInvoke(() => _panel.MoveSelection(-1)); return true;
            case Keys.Down: _panel.BeginInvoke(() => _panel.MoveSelection(1)); return true;
            case Keys.PageUp: _panel.BeginInvoke(() => _panel.MoveSelection(-8)); return true;
            case Keys.PageDown: _panel.BeginInvoke(() => _panel.MoveSelection(8)); return true;
            case Keys.Escape: _panel.BeginInvoke(StopPanelInput); return true;
            case Keys.Return or Keys.Tab:
                _panel.BeginInvoke(() =>
                {
                    var method = _panel.Selected;
                    StopPanelInput();
                    if (method != null) PanelJump(method);
                });
                return true;
            case Keys.Back:
                if (_panelFilter.Length > 0) _panelFilter = _panelFilter[..^1];
                break;
            default:
                char c = Native.KeyChar((uint)vk, shift);
                if (!char.IsLetterOrDigit(c) && c != '_') return true; // never let a stray key change the module
                _panelFilter += c;
                break;
        }
        _panel.BeginInvoke(() => { if (_panelInput) _panel.SetSearch(true, _panelFilter); });
        return true;
    }

    // ------------------------------------------------------------------ jumps and fixes

    private void ActivateHost()
    {
        if (_dock.Host != IntPtr.Zero && PanelDock.ForegroundHost() != _dock.Host) SetForegroundWindow(_dock.Host); // the click gives us this right
    }

    private void PanelJump(PanelMethod m) => PanelJump(m.Line, m.Col, model => PanelModel.Methods(model)
        .Where(x => x.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)).Select(x => (x.Line, x.Col)));

    private void PanelJump(PanelProblem p) => PanelJump(p.Problem.Line, p.Problem.Col, model => Diagnostics.Check(model, _engine.Metadata, _settings.UnusedLocals)
        .Where(x => x.Message == p.Problem.Message).Select(x => (x.Line, x.Col)));

    /// <summary>The module may have changed since the panel was drawn: <paramref name="find"/> gives the places in the new text.</summary>
    private void PanelJump(int line, int col, Func<ModuleModel, IEnumerable<(int Line, int Col)>> find)
    {
        if (_panel.Data is not { } data) return;
        HideAll();
        ActivateHost();
        QueueWorker(seq =>
        {
            if (!PanelFocus(data.Document, seq, out var before) || EditorReader.Read() is not { } snap || !data.Document.Matches(snap.Document)) return;
            var shown = _panelModel;
            Reindex(snap);
            if (_engine.Model is not { } model || !Fresh(seq)) return;
            if (!ReferenceEquals(model, shown))
            {
                var places = find(model).OrderBy(x => Math.Abs(x.Line - line)).ToList();
                if (places.Count == 0) { Log.Debug("панель: место уже удалено из модуля"); _panelStale = true; return; }
                (line, col) = places[0];
            }
            GoTo(new NavItem(line, col, "", "", CandidateKind.Hint), seq, data.Document);
            // Ctrl+Alt+← must return to the caret of the user, not to the place of our click.
            if (before != null && _back.Count > 0 && _historyOwner == data.Document &&
                model.LocateCaretLine(ModuleModel.Normalize(before.Before), before.Before.Length < EditorReader.TailLength) is int from)
                _back[^1] = (from, CaretCol(before.Before));
            _caretCheck = true;
        });
    }

    private void PanelFix(PanelProblem p)
    {
        if (_panel.Data is not { } data || p.Problem.Fix is not { } fix) return;
        HideAll();
        ActivateHost();
        var job = new FixJob(p.Problem.Line, p.Problem.Message, data.Document, fix);
        QueueWorker(seq =>
        {
            if (!PanelFocus(data.Document, seq, out _)) return;
            DoFix(job, seq);
            _panelStale = _caretCheck = true;
        });
    }

    /// <summary>The caret may be in the metadata tree or in another module: gives the focus to the module of the panel.</summary>
    private bool PanelFocus(DocumentId document, int seq, out EditorSnapshot? before)
    {
        if (EditorReader.FocusEditor(document, () => Fresh(seq), out before)) return true;
        if (!Fresh(seq)) return false;
        Log.Debug("панель: модуль закрыт или недоступен");
        _panelModel = null;
        _panelDocument = default;
        PostUi(() => _panel.SetData(null, -1));
        return false;
    }

    // ------------------------------------------------------------------ data (worker)

    /// <summary>The panel has nothing to show yet, or the user is back from another program.</summary>
    private bool PanelNeedsModule() => PanelOn && (_panelStale || _engine.Model == null);

    /// <summary>Called in typing pauses after the problems have been counted.</summary>
    private void PublishPanel(bool caretMoved)
    {
        if (!PanelOn || _engine.Model is not { } model) return;
        var problems = ReferenceEquals(model, _checkedModel) ? _problems : null;
        bool changed = _panelStale || !ReferenceEquals(model, _panelModel) || !ReferenceEquals(problems, _panelProblems) || _panelDocument != _indexedDocument;
        if (!changed && !caretMoved) return;
        int line = _panelLine;
        if (caretMoved || changed)
        {
            if (EditorReader.Read() is not { } snap || !_indexedDocument.Matches(snap.Document)) return;
            line = model.LocateCaretLine(ModuleModel.Normalize(snap.Before), snap.Before.Length < EditorReader.TailLength) ?? -1;
        }
        if (!changed)
        {
            if (line == _panelLine) return;
            _panelLine = line;
            PostUi(() => _panel.SetCaret(line));
            return;
        }
        _panelStale = false;
        _panelModel = model;
        _panelProblems = problems;
        _panelLine = line;
        _panelDocument = _indexedDocument;
        var data = new PanelData(_indexedDocument, PanelModel.Methods(model), problems == null ? null : PanelModel.Problems(model, problems));
        Log.Debug($"панель: методов {data.Methods.Count}, проблем {data.Problems?.Count ?? -1}");
        PostUi(() => _panel.SetData(data, line));
    }

    private void StopPanel()
    {
        _panelTimer.Stop();
        _dock.Release();
        _panelTimer.Dispose();
        _panel.Dispose();
    }
}
