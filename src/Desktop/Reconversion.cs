using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hamster.Spelling;

namespace KoeType.Desktop;

// The initial result is already in the editor. Each confirmed replacement
// becomes the only text a subsequent edit may replace. Never replay input.
internal sealed class Reconversion(string source, ReviewWord[] slots, WindowsCandidates candidates,
    SpellingKeys keys, DictationRange range, TargetSnapshot target, Task<FocusedElementInfo?> focus,
    DictationResult result, ResultHistory history, CorrectionDictionary dictionary)
{
    private readonly string initial = result.Text;
    private ReviewWord[] words = slots;
    private int[] picks = new int[slots.Length];
    private sealed record Selection(ReviewWord[] Words, int[] Picks, int Origin, int Edge);
    private Selection? selection, joined;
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

    // Keep the original segmentation while resizing. Only picking a different
    // spelling replaces the selected words with a single editable word.
    private int Resize(int direction)
    {
        if (joined is { } prior && Math.Sign(prior.Origin - prior.Edge) == direction)
            selection = prior;
        var parts = selection?.Words ?? words;
        var choices = selection?.Picks ?? picks;
        bool Adjacent(int i, int j)
        {
            int left = Math.Min(i, j);
            return (uint)j < parts.Length && parts[i].Reading.Length > 0 && parts[j].Reading.Length > 0 &&
                parts[left].Start + parts[left].Source.Length == parts[left + 1].Start;
        }
        int origin = selection?.Origin ?? active;
        if (origin < 0)
        {
            origin = direction < 0 ? Array.FindLastIndex(parts, w => w.Selectable) : Array.FindIndex(parts, w => w.Selectable);
            // From the caret, include a trailing particle or a leading digit.
            if (Adjacent(origin, origin - direction) && parts[origin - direction].RangeOnly) origin -= direction;
        }
        int edge = selection?.Edge ?? origin;
        int next = edge + direction;
        if (!Adjacent(edge, next)) return active < 0 ? origin : active;
        joined = null;
        if (next == origin)
        {
            (words, picks, selection) = (parts, choices, null);
            return parts[origin].RangeOnly ? edge : origin;
        }

        int first = Math.Min(origin, next), end = Math.Max(origin, next) + 1;
        var group = parts[first..end];
        string reading = string.Concat(group.Select(w => w.Reading));
        string display = string.Concat(group.Select((w, i) => w.Candidates[choices[first + i]]));
        string original = source[parts[first].Start..(parts[end - 1].Start + parts[end - 1].Source.Length)];
        var personal = dictionary.Index.Candidates(reading, original);
        var combined = new ReviewWord(parts[first].Start, original, [display, .. personal ?? []], reading) { Before = null };
        selection = new(parts, choices, origin, next);
        words = [.. parts.AsSpan(0, first), combined, .. parts.AsSpan(end)];
        picks = [.. choices.AsSpan(0, first), 0, .. choices.AsSpan(end)];
        return first;
    }

    private async Task<bool> ChangeAsync(SpellingKeys.Command command)
    {
        int next, delta;
        if (command.Candidate >= 0)
        {
            if (active < 0 || !ReferenceEquals(command.Word, words[active])) return true;
            next = active;
            delta = command.Candidate - picks[active];
        }
        else if ((command.Key & Keys.Shift) != 0)
        {
            next = Resize((command.Key & Keys.KeyCode) == Keys.Left ? -1 : 1);
            delta = 0;
        }
        else if (selection is { } span && command.Key is Keys.Left or Keys.Right)
        {
            (words, picks, selection) = (span.Words, span.Picks, null);
            next = command.Key == Keys.Left ? Math.Min(span.Origin, span.Edge) : Math.Max(span.Origin, span.Edge);
            while (!words[next].Selectable) next += command.Key == Keys.Left ? 1 : -1;
            delta = 0;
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
            if (next != active) joined = null;
        }
        var word = words[next];
        if (word.Reading.Length != 0 && !word.HasMenu)
        {
            string display = word.Candidates[picks[next]];
            var forms = await candidates.ManualAsync(word.Reading, display, word.Candidates);
            if (!Active) return false;
            words[next] = word = word with { Candidates = forms, HasMenu = true };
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
            if (selection != null && delta != 0) (joined, selection) = (selection, null);
            // A combined range has no individual word to learn.
            confirmed = words.Select((w, i) => new ManualCorrection(w.Before == null ? "" : w.Reading,
                    w.Before ?? "", w.Candidates[picks[i]]))
                .Where(c => c.Reading.Length != 0 && WindowsJapanese.CanLearn(c.Reading, c.Before, c.After)).ToArray();
        }
        if (!Active || !keys.CheckTarget()) return false;
        if (menu == null)
        {
            var anchor = await AnchorAsync();
            if (!Active || !keys.CheckTarget()) return false;
            menu = new SpellingStrip(keys, target, anchor);
        }
        menu.Display(text, words, picks, active = next);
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
