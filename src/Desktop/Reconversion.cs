using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hamster.Spelling;

namespace KoeType.Desktop;

// The initial result is already in the editor. Each confirmed replacement
// becomes the only text a subsequent edit may replace. Never replay input.
internal sealed class Reconversion(string source, ReviewWord[] words, WindowsCandidates candidates,
    SpellingKeys keys, DictationRange range, TargetSnapshot target, Task<FocusedElementInfo?> focus,
    DictationResult result, ResultHistory history, CorrectionDictionary dictionary)
{
    private readonly string initial = result.Text;
    private readonly string[] before = words.Select(w => w.Candidates[0]).ToArray();
    private readonly int[] picks = new int[words.Length];
    private readonly HashSet<int> loaded = [];
    private ManualCorrection[] confirmed = [];
    private SpellingStrip? menu;
    private int active = -1;
    private bool closed;

    public bool Active => !closed && keys.Active;

    public async Task RunAsync()
    {
        await foreach (var command in keys.Commands)
        {
            if (!Active || !keys.CheckTarget()) return;
            if (command.Key is Keys.Enter or Keys.Escape)
            {
                // Keep consuming repeats until the physical key is released.
                while (Active && NativeMethods.IsKeyDown((int)command.Key)) await Task.Delay(15);
                if (!Active) return;
                if (command.Key == Keys.Escape)
                {
                    confirmed = [];
                    if (result.Text != initial) await ReplaceAsync(initial);
                }
                else if (await range.MatchesAsync(result.Text) && Active) Finish(accept: true);
                return;
            }
            if (!await ChangeAsync(command)) return;
        }
    }

    private async Task<bool> ChangeAsync(SpellingKeys.Command command)
    {
        int next, delta;
        if (command.Candidate >= 0)
        {
            if (active < 0 || command.Word != active) return true;
            next = active;
            delta = command.Candidate - picks[active];
        }
        else
        {
            var key = command.Key switch
            {
                Keys.Left => ConversionKey.Left,
                Keys.Right => ConversionKey.Right,
                Keys.Up => ConversionKey.PreviousCandidate,
                _ => ConversionKey.Space
            };
            (next, delta) = ConversionNavigation.Move(words, active, key, static w => w.Selectable);
            if (next < 0) return false;
        }
        var word = words[next];
        if (word.Reading.Length != 0 && loaded.Add(next))
        {
            string display = word.Candidates[picks[next]];
            var forms = await candidates.ManualAsync(word.Reading, display, word.Candidates);
            if (!Active) return false;
            words[next] = word = word with { Candidates = forms };
            picks[next] = Array.IndexOf(forms, display);
        }
        int[] pending = (int[])picks.Clone();
        pending[next] = ConversionNavigation.Cycle(picks[next], word.Candidates.Count, delta);
        string text = CorrectionDictionary.Compose(source, words, pending);
        if (text == result.Text)
        {
            if (!await range.MatchesAsync(text)) return false;
        }
        else
        {
            if (!await ReplaceAsync(text)) return false;
            picks[next] = pending[next];
            confirmed = words.Select((w, i) => new ManualCorrection(w.Reading, before[i], w.Candidates[picks[i]]))
                .Where(c => c.Reading.Length != 0 && WindowsJapanese.CanLearn(c.Reading, c.Before, c.After)).ToArray();
        }
        if (!Active || !keys.CheckTarget()) return false;
        if (menu == null)
        {
            var anchor = await AnchorAsync();
            if (!Active || !keys.CheckTarget()) return false;
            menu = new SpellingStrip(source, words, picks, keys, target, anchor);
        }
        menu.Display(active = next);
        return true;
    }

    private async Task<bool> ReplaceAsync(string next)
    {
        if (!Active) return false;
        var edit = new Replacement(range, result.Text, () => Active);
        keys.Editing = edit;
        try { return await ApplyAsync(next, edit); }
        finally
        {
            range.EndEdit();
            keys.Editing = null;
        }
    }

    private async Task<bool> ApplyAsync(string next, Replacement edit)
    {
        var outcome = await TextInsertion.RunAsync(next, target, focus, 0, keys.Lost, replacement: edit);
        if (closed || outcome.Status == ResultStatus.NotInserted) return false;
        confirmed = [];
        bool verified = outcome.Status is ResultStatus.Inserted or ResultStatus.Unconfirmed &&
            await range.MatchesAsync(next);
        bool distinct = !next.StartsWith(edit.Expected, StringComparison.Ordinal) &&
                        !edit.Expected.StartsWith(next, StringComparison.Ordinal);
        if (!verified && distinct && keys.Accepted && outcome.Status is ResultStatus.Inserted or ResultStatus.Unconfirmed)
            verified = await range.MatchesAsync(next, followedByTyping: true);
        if (!verified)
        {
            // Reading the clipboard is not proof that the editor accepted a
            // correction. Leave its last confirmed text in History.
            await Task.Run(() => range.RestoreCaret(edit.Expected));
            if (closed || await range.MatchesAsync(edit.Expected, followedByTyping: keys.Accepted && distinct)) return false;
        }
        if (closed) return false;
        if (verified) result.Text = next;
        else
        {
            result.Status = ResultStatus.Unconfirmed;
            result.Note = outcome.Reason;
        }
        history.NotifyChanged();
        return verified;
    }

    private async Task<Rectangle?> AnchorAsync()
    {
        var position = IndicatorPlacement.FromWin32(TargetSnapshot.Capture());
        if (position.Caret != null) return position.Caret;
        var probe = new TaskCompletionSource<TypingAnchor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(400),
            (element, info) => probe.TrySetResult(IndicatorPlacement.Probe(element, info, target, preferCaret: true)));
        await Task.WhenAny(probe.Task, Task.Delay(100));
        return IndicatorPlacement.Choose(position, probe.Task.IsCompletedSuccessfully ? probe.Task.Result : null,
            target, preferCaret: true);
    }

    public void Finish(bool accept)
    {
        if (closed) return;
        closed = true;
        keys.Stop(accept);
        keys.Dispose();
        menu?.Dispose();
        if (keys.Accepted && confirmed.Length > 0 && !dictionary.TryLearn(confirmed))
            DesktopLog.Info("確定した表記を要注意語に保存できませんでした。");
    }
}
