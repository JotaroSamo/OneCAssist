using System;
using System.Linq;
using System.Windows.Automation.Text;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private sealed record BatchPreview(DocumentId Document, string Source, QualityChecks.Batch Plan);
    private BatchPreview? _batch;

    private void PreviewQuality(int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null || !Fresh(seq)) return;
        Reindex(snap);
        if (_engine.Model is not { } model || !Fresh(seq)) return;
        var plan = QualityChecks.Plan(model, Diagnostics.Check(model, _engine.Metadata));
        if (plan == null)
        {
            Message(seq, "Пакетная правка", "Нет подходящих исправлений или превышен лимит 500 замен", snap.CaretRect);
            return;
        }
        var preview = new BatchPreview(snap.Document, model.Text, plan);
        var rows = plan.Changes.Select(f =>
        {
            string source = model.Lines[f.Line];
            string left = source[Math.Max(0, f.Col - 16)..f.Col].TrimStart();
            string right = source[f.EndCol..Math.Min(source.Length, f.EndCol + 16)].TrimEnd();
            string change = f.Text.Length > 0 ? f.Text.Trim() : "удалить";
            return new NavItem(f.Line, f.Col, $"{f.Line + 1}:{f.Col + 1}  {left}【{source[f.Col..f.EndCol]} → {change}】{right}",
                f.Title, CandidateKind.Hint);
        }).ToList();
        if (!Fresh(seq) || !EditorReader.IsFocused(snap.Document)) return;
        PostUi(() =>
        {
            ShowNav(seq, "Пакетная правка", rows, snap.CaretRect, document: snap.Document);
            if (!ReferenceEquals(_navItems, rows) || !_nav.Visible) return;
            _batch = preview;
            _nav.FooterText = $"Исправлений: {rows.Count}  ·  Enter — применить все  ·  Esc — отмена";
        });
    }

    private bool HandleBatchKey(Keys vk, bool ctrl, bool alt, bool win)
    {
        if (IsModifier(vk)) return false;
        if (ctrl || alt || win) { HideNav(); return false; }
        switch (vk)
        {
            case Keys.Up: _nav.MoveSelection(-1); break;
            case Keys.Down: _nav.MoveSelection(1); break;
            case Keys.PageUp: _nav.MoveSelection(-8); break;
            case Keys.PageDown: _nav.MoveSelection(8); break;
            case Keys.Return:
                var preview = _batch;
                HideNav();
                if (preview != null) QueueWorker(seq => ApplyQuality(preview, seq));
                break;
            case Keys.Escape: HideNav(); break;
            default: HideNav(); return false;
        }
        return true;
    }

    private void ApplyQuality(BatchPreview preview, int seq)
    {
        var snap = EditorReader.Read();
        if (snap == null || !Fresh(seq) || !preview.Document.Matches(snap.Document)) return;
        Reindex(snap);
        if (_engine.Model is not { } model || !Fresh(seq)) return;
        if (model.Text != preview.Source)
        {
            Message(seq, "Пакетная правка", "Текст изменился. Откройте предпросмотр заново", snap.CaretRect);
            return;
        }
        var plan = preview.Plan;
        var ranges = snap.Pattern.GetSelection();
        if (ranges.Length != 1) return;
        var prefix = snap.Pattern.DocumentRange.Clone();
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, ranges[0], TextPatternRangeEndpoint.Start);
        string before = ModuleModel.Normalize(prefix.GetText(-1));
        string selected = ModuleModel.Normalize(ranges[0].GetText(-1));
        if (!model.Text.StartsWith(before, StringComparison.Ordinal) ||
            !model.Text.AsSpan(before.Length).StartsWith(selected, StringComparison.Ordinal)) return;
        int line = before.AsSpan().Count('\n');
        int col = before.Length - before.LastIndexOf('\n') - 1;
        var edit = new EditorEdit(plan.First, plan.Last, plan.After, line, plan.MoveColumn(line, col));
        ApplyEditorPlan(snap, model, edit, before.Length, selected, "Пакетная правка", seq);
    }
}
