using System;
using System.Threading;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private sealed record TypingKey(int Seq, Keys Key, bool Shift, long Time);
    private TypingKey? _typingKey;
    private (DocumentId Id, string Before, string After) _typingAnchor;

    // Called only for keys that will reach the editor. No UIA from the hook.
    private void ObserveTyping(Keys vk, bool shift)
    {
        if (vk == Keys.Return)
        {
            if (!_settings.AutoBlocks && !_settings.AutoSemicolon) return;
            Request(open: false);
        }
        else if (!_settings.AutoPairs || vk is not (Keys.D9 or Keys.D2 or Keys.Oem4 or Keys.Oem7)) return;
        Volatile.Write(ref _typingKey, new(Volatile.Read(ref _seq), vk, shift, Environment.TickCount64));
    }

    private void RememberTyping(EditorSnapshot snap)
    {
        _typingAnchor = snap.Collapsed && (_settings.AutoSemicolon || _settings.AutoBlocks || _settings.AutoPairs)
            ? (snap.Document, ModuleModel.Normalize(snap.Before), snap.After) : default;
    }

    private bool TryTyping(int seq, EditorSnapshot snap)
    {
        var old = _typingAnchor;
        RememberTyping(snap);
        var trigger = Volatile.Read(ref _typingKey);
        if (trigger == null || trigger.Seq != seq || !Fresh(seq) || !snap.Collapsed ||
            !old.Id.Matches(snap.Document) || Environment.TickCount64 - trigger.Time > 250) return false;
        if (Interlocked.CompareExchange(ref _typingKey, null, trigger) != trigger) return false;
        char key = trigger.Key == Keys.Return ? '\n' : Native.KeyChar((uint)trigger.Key, trigger.Shift);
        if (key is not ('\n' or '(' or '[' or '"') || key != '\n' && !_settings.AutoPairs) return false;
        string before = ModuleModel.Normalize(snap.Before);
        if (!TypingRules.ChangedByKey(old.Before, old.After, before, snap.After, key)) return false;
        // The user might still be holding Shift. New input cancels instead of being swallowed.
        if (!ReadyToType(snap.Document, 9, () => Fresh(seq)) || !Fresh(seq)) return false;
        Reindex(snap);
        if (_engine.Model is not { } model || model.LocateCaretLine(before, snap.Before.Length < EditorReader.TailLength) is not int line) return false;
        int col = before.Length - before.LastIndexOf('\n') - 1;
        var plan = TypingRules.Plan(model, line, col, key, _settings.AutoSemicolon, _settings.AutoBlocks);
        if (plan == null) return false;
        int offset = EditorReader.NormOffset(model.Text, line, col);
        int insert = EditorReader.NormOffset(model.Text, plan.Line, plan.Col);
        bool Current() => Fresh(seq) && _settings.Enabled && ReadyToType(snap.Document, 1) && Fresh(seq);
        if (offset < 0 || insert < 0 || !EditorReader.SelectionIs(snap.Pattern, offset, "") || !Current()) return false;
        string expected = model.Text.Insert(insert, plan.Text);
        int target = EditorReader.NormOffset(expected, line, plan.TargetCol);
        if (target < 0) return false;
        bool confirmed = false;
        BeginExpansion(seq);
        try
        {
            if (key == '\n')
            {
                if (!ApplyEdit(snap, model, plan.Line, plan.Col, plan.Line, plan.Col, "", plan.Text, seq, "Автоввод")) return true;
            }
            else
            {
                if (ModuleModel.Normalize(snap.Pattern.DocumentRange.GetText(-1)) != model.Text ||
                    !EditorReader.SelectionIs(snap.Pattern, offset, "") || !Current()) return true;
                InvalidateEditedModel();
                TextInserter.Replace(0, 0, plan.Text);
            }
            for (int attempt = 0; attempt < 12 && Fresh(seq); attempt++)
            {
                if (attempt > 0) Thread.Sleep(10);
                string raw = snap.Pattern.DocumentRange.GetText(-1);
                string actual = ModuleModel.Normalize(raw);
                if (actual == model.Text) continue;
                if (actual != expected || !Current()) return true;
                if (EditorReader.Select(snap.Pattern, line, plan.TargetCol, line, plan.TargetCol, null, Current, raw) &&
                    Fresh(seq) && EditorReader.Read() is { } updated && snap.Document.Matches(updated.Document) &&
                    updated.Collapsed && EditorReader.SelectionIs(updated.Pattern, target, ""))
                {
                    confirmed = true;
                    RememberTyping(updated);
                }
                return key == '\n';
            }
            return true;
        }
        finally
        {
            FinishExpansion(snap.Document, current => confirmed &&
                ModuleModel.Normalize(current.Pattern.DocumentRange.GetText(-1)) == expected &&
                EditorReader.SelectionIs(current.Pattern, target, ""));
        }
    }
}
