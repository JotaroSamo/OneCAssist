using System;
using System.Threading;
using System.Windows.Forms;
using OneCAssist.Completion;
using OneCAssist.UI;

namespace OneCAssist;

/// <summary>The guessed next statement: shown after Enter on an empty line, inserted by Tab, gone with any other key.</summary>
internal sealed partial class Assistant
{
    private readonly GhostForm _ghost = new();
    private Suggestion? _guess;             // UI thread
    private DocumentId _guessDocument;
    private int _learning;                  // the habits of the dump are read by the first empty line that needs them
    private volatile bool _afterEnter;      // Tab is offered only right after Enter: elsewhere it indents

    private void HideGhost()
    {
        _guess = null;
        if (_ghost.Visible) _ghost.Hide();
    }

    /// <summary>Hook thread (= UI thread): no UIA and no files here.</summary>
    private bool HandleGhostKey(Keys vk, bool plain, bool shift)
    {
        if (IsModifier(vk)) return false;
        _afterEnter = vk == Keys.Return && plain;
        if (!_ghost.Visible || _guess is not { } guess) return false;
        var document = _guessDocument;
        HideGhost();
        if (!plain && !shift) return false;
        if (plain && vk == Keys.Tab)
        {
            _shownPrefix = "";
            _shownDocument = document;
            Accept(guess, replaceWord: false, replayVk: 0x09);
            return true;
        }
        if (plain && vk == Keys.Escape) return true;
        if (IsCharKey(vk) && guess.Candidate.IntentId is { } id &&
            char.ToUpperInvariant(Native.KeyChar((uint)vk, shift)) != char.ToUpperInvariant(guess.Candidate.Text[0])) // the same first letter: maybe the guess was right
            ThreadPool.QueueUserWorkItem(_ => _engine.Intents.Ignored(id));
        return false;
    }

    /// <summary>Worker thread, in a typing pause; the model is up to date.</summary>
    private void PredictNext()
    {
        if (!_settings.PredictNext || !_afterEnter || _engine.Model is not { } model) return;
        int seq = Volatile.Read(ref _seq), gen = Volatile.Read(ref _hintGen);
        if (EditorReader.Read() is not { Collapsed: true } snap || !_indexedDocument.Matches(snap.Document) || snap.CaretRect.IsEmpty) return;
        int end = snap.After.AsSpan().IndexOfAny('\r', '\n');
        if ((end < 0 ? snap.After : snap.After[..end]).Trim().Length > 0) return;
        string before = snap.Before[(snap.Before.LastIndexOfAny(new[] { '\r', '\n' }) + 1)..];
        if (before.Trim().Length > 0) return;
        // another Enter came after the model was read: it is newer than the model, look again in the next pause
        bool atStart = snap.Before.Length < EditorReader.TailLength;
        if (Volatile.Read(ref _lastKeyTicks) != _keyTicksIndexed || !model.HasLinesBefore(ModuleModel.Normalize(snap.Before), atStart)) { _caretCheck = true; return; }
        if (_engine.Intents.Config == null && _engine.Metadata?.Config.Root is { Length: > 0 } root && Interlocked.Exchange(ref _learning, 1) == 0)
        {
            int load = Volatile.Read(ref _metadataGen);
            new Thread(() => LearnHabits(root, load)) { IsBackground = true, Name = "habits", Priority = ThreadPriority.BelowNormal }.Start();
        }
        var guesses = _engine.PredictStatement(snap.Before, atStart);
        if (guesses.Count == 0) return;
        double p = (guesses[0].Score - 200) / 100.0;
        Log.Debug($"предсказание: {guesses[0].Candidate.Text} ({p * 100:0} %), вариантов {guesses.Count}");
        if (p < IntentPredictor.Sure) return;
        var caret = snap.CaretRect;
        PostUi(() =>
        {
            if (!Fresh(seq) || gen != Volatile.Read(ref _hintGen) || !_afterEnter || !_settings.Enabled || _popup.Visible || _nav.Visible ||
                !EditorReader.IsConfiguratorForeground(out _)) return;
            if (!_ghost.ShowAt(caret, guesses[0].Candidate.Text, p)) return;
            _guess = guesses[0];
            _guessDocument = snap.Document;
        });
    }

    /// <summary>Reads the habits of the configuration dump. Own thread or the metadata thread.</summary>
    private void LearnHabits(string root, int gen)
    {
        try
        {
            var stats = IntentStats.FromFolder(root, () => _stopping || gen != Volatile.Read(ref _metadataGen));
            if (_stopping || gen != Volatile.Read(ref _metadataGen)) return;
            _engine.Intents.Config = stats;
            Log.Write($"предсказание строк: изучено операторов в выгрузке — {stats.Statements}");
        }
        catch (Exception ex) { Log.Write("предсказание строк: " + ex.Message); }
        finally { Volatile.Write(ref _learning, 0); }
    }
}
