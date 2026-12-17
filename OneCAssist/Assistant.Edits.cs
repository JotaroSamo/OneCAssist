using System;
using System.Windows.Automation.Text;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private bool HandleEditKey(Keys vk, bool ctrl, bool alt, bool shift, bool win)
    {
        if (win || shift || Native.IsDown(Native.VK_RMENU)) return false;
        EditCommand? cmd = null;
        if (_settings.LineShortcuts && ctrl != alt)
            cmd = vk switch
            {
                Keys.D when ctrl => EditCommand.Duplicate,
                Keys.Up when alt => EditCommand.Up,
                Keys.Down when alt => EditCommand.Down,
                _ => null
            };
        if (_settings.ExtractShortcuts && ctrl && alt && !_settings.CommandLetters.Contains((char)vk))
            cmd = vk switch
            {
                Keys.V => EditCommand.Variable,
                Keys.N => EditCommand.Method,
                Keys.K => EditCommand.Create,
                _ => null
            };
        if (cmd is not { } edit) return false;
        HideAll();
        if (alt && !ctrl) TextInserter.MaskAlt();
        QueueWorker(seq => DoEditorEdit(edit, seq));
        return true;
    }

    private void DoEditorEdit(EditCommand command, int seq)
    {
        const string title = "Правка модуля";
        if (!Fresh(seq) || EditorReader.Read() is not { } snap) return;
        var ranges = snap.Pattern.GetSelection();
        if (ranges.Length != 1) return;
        var prefix = snap.Pattern.DocumentRange.Clone();
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, ranges[0], TextPatternRangeEndpoint.Start);
        string before = ModuleModel.Normalize(prefix.GetText(-1));
        string selected = ModuleModel.Normalize(ranges[0].GetText(-1));
        Reindex(snap);
        if (!Fresh(seq) || _engine.Model is not { } model || !model.Text.StartsWith(before, StringComparison.Ordinal) ||
            !model.Text.AsSpan(before.Length).StartsWith(selected, StringComparison.Ordinal)) return;
        var plan = EditorEdits.Plan(model, before.Length, selected.Length, command, out string error);
        if (plan == null) { Message(seq, title, error, snap.CaretRect); return; }
        ApplyEditorPlan(snap, model, plan, before.Length, selected, title, seq);
    }

    private void ApplyEditorPlan(EditorSnapshot snap, ModuleModel model, EditorEdit plan, int offset,
        string selected, string title, int seq)
    {
        string old = string.Join("\n", model.Lines[plan.First..(plan.Last + 1)]);
        int start = EditorReader.NormOffset(model.Text, plan.First, 0);
        string expected = model.Text[..start] + plan.Replacement + model.Text[(start + old.Length)..];
        int target = EditorReader.NormOffset(expected, plan.TargetLine, plan.TargetCol);
        bool Current() => Fresh(seq) && _settings.Enabled && EditorReader.IsFocused(snap.Document) && Fresh(seq);
        if (target < 0 || !ReadyToType(snap.Document, 150, () => Fresh(seq)) ||
            !EditorReader.SelectionIs(snap.Pattern, offset, selected) || !Current()) return;
        bool confirmed = false;
        BeginExpansion(seq);
        try
        {
            if (!ApplyEdit(snap, model, plan.First, 0, plan.Last, model.Lines[plan.Last].Length,
                old, plan.Replacement, seq, title)) return;
            string raw = snap.Pattern.DocumentRange.GetText(-1);
            confirmed = ModuleModel.Normalize(raw) == expected && Current() &&
                EditorReader.Select(snap.Pattern, plan.TargetLine, plan.TargetCol, plan.TargetLine, plan.TargetCol, null, Current, raw) &&
                EditorReader.SelectionIs(snap.Pattern, target, "");
            if (!confirmed && Current()) Message(seq, title, "Текст изменён, проверьте положение курсора", snap.CaretRect);
        }
        finally
        {
            FinishExpansion(snap.Document, current => confirmed &&
                ModuleModel.Normalize(current.Pattern.DocumentRange.GetText(-1)) == expected &&
                EditorReader.SelectionIs(current.Pattern, target, ""));
        }
    }
}
