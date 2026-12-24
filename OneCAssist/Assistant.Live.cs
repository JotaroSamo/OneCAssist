using System;
using System.Threading.Tasks;
using System.Windows.Automation;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private volatile string _liveStatus = "Ожидание Конфигуратора";
    private Task<LiveCatalog>? _scan;
    private (uint Pid, IntPtr Window) _scanOwner, _catalogOwner;
    private long _nextScan;
    private LiveCatalog? _catalog;
    private (DocumentId Id, string Before, string After, long Until) _listAnchor;
    private string[] _nativeNames = Array.Empty<string>();

    // The completion worker owns the snapshot. A single background MTA task reads UIA
    // without holding up keystrokes, even if a large tree takes seconds to enumerate.
    private void UpdateCatalog(uint pid, bool query = false)
    {
        var owner = (Pid: pid, Window: Native.GetForegroundWindow());
        if (!_settings.Enabled || !EditorReader.IsEditorForeground(out uint current) || current != pid ||
            query == EditorReader.IsConfiguratorForeground(out _) ||
            owner.Window != Native.GetForegroundWindow()) return;
        if (_catalogOwner != owner || !_settings.LiveMetadata || _engine.Metadata != null)
        {
            _catalog = null;
            _catalogOwner = owner;
            _nextScan = 0;
            _liveStatus = "Ожидание дерева 1С";
        }
        if (_scan is { IsCompleted: true } scan)
        {
            _scan = null;
            if (_scanOwner == owner && _settings.LiveMetadata && _engine.Metadata == null)
            {
                var latest = scan.GetAwaiter().GetResult();
                if (!latest.SameAs(_catalog))
                {
                    _catalog = latest;
                    _liveStatus = latest.Count > 0 ? $"В дереве 1С объектов: {latest.Count}" : "Нет доступных ветвей 1С";
                    Log.Debug(_liveStatus);
                }
            }
        }
        if (!_settings.LiveMetadata || _engine.Metadata != null || _scan != null ||
            Environment.TickCount64 < _nextScan) return;
        _nextScan = Environment.TickCount64 + 6000;
        _scanOwner = owner;
        _scan = Task.Run(() =>
        {
            if (query) return QueryDesigner.Read((int)pid);
            try
            {
                var root = AutomationElement.FromHandle(owner.Window);
                if (root.Current.ProcessId == pid) return LiveCatalog.Read(root);
            }
            catch (Exception ex) { Log.Debug("Дерево 1С: " + ex.Message); }
            return new LiveCatalog();
        });
    }

    internal static bool SameDot(string anchor, string before, int prefixLength)
    {
        if (before.Length + prefixLength > EditorReader.TailLength || !before.EndsWith('.')) return false;
        int trim = Math.Max(0, anchor.Length + prefixLength - EditorReader.TailLength);
        return trim <= anchor.Length && anchor.AsSpan(trim).SequenceEqual(before);
    }

    private string[] PrepareLive(EditorSnapshot snap, CodeContext ctx, NativeCompletion? native)
    {
        bool enabled = _settings.LiveMetadata && _engine.Metadata == null;
        var hwnd = native?.Owner ?? Native.GetForegroundWindow();
        _engine.Live = enabled && _catalogOwner == ((uint)snap.ProcessId, hwnd) ? _catalog : null;
        string before = snap.Before[..(snap.Before.Length - ctx.Prefix.Length)];
        if (!enabled || !ctx.AfterDot || ctx.InStringOrComment ||
            !_listAnchor.Id.Matches(snap.Document) || _listAnchor.After != snap.After ||
            _listAnchor.Until < Environment.TickCount64 || !SameDot(_listAnchor.Before, before, ctx.Prefix.Length))
            _nativeNames = Array.Empty<string>();
        if (!enabled || native == null || !ctx.AfterDot || ctx.InStringOrComment ||
            Chain.Backward(snap.Before, ctx.DotIndex) is not { Count: > 0 } chain) return _nativeNames;
        if (chain[0].Name.ToLowerInvariant() is not ("объект" or "этотобъект" or "элементы" or "движения" or
            "документы" or "справочники" or "регистрынакопления" or "регистрысведений")) return Array.Empty<string>();
        _nativeNames = native.VisibleNames();
        _listAnchor = (snap.Document, before, snap.After, Environment.TickCount64 + 15000);
        return _nativeNames;
    }
}
