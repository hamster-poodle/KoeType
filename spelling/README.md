# Hamster.Spelling

This .NET 10 library is the common spelling engine for KoeType and HamType.
Keep the two checkouts side by side. Both reference `Spelling.csproj` directly;
building either app includes the same `Hamster.Spelling.dll`. To produce the
library package separately, run `dotnet pack spelling -c Release` in KoeType.

- `SpellingModel.Choose` ranks registered alternatives at UTF-16 spans. One
  returned index means a decision, multiple indices mean a close call, and
  `null` means keep the original. The hosts own confirmation and insertion.
- `SpellingModel.ChooseHomophones` checks phonetic dictionary candidates against
  the surrounding Japanese text. Pass ordered, non-overlapping UTF-16 slots
  with the original spelling first. Each result indexes the supplied candidates;
  zero retains the original. Both methods use the same model and compound-word
  scoring. Neither writes to the personal dictionary.
- On Windows, `WindowsCandidates.Lookup` supplies the same Japanese candidates
  for automatic selection and both apps' Space lists. Manual and fixed choices
  take precedence. For Japanese or auto-detected dictation, KoeType passes the
  recognized text to `WindowsCandidates.TranscriptionAsync`. It reads word
  boundaries and pronunciations on an STA worker before matching personal
  spellings and fixed readings. For kana-only input containing てんぶのさい
  or てんぷのさい, both apps use `WindowsJapanese.Convert` on the whole
  sentence. It keeps the original reading for personal entries and editing.
  `RefineAsync` uses the same analysis to
  compare common homophones at the original UTF-16 offsets. Dispose the
  `WindowsCandidates` instance when the session ends.
  A close call between the transcription and a plausible homophone has two
  ranked indices, with the transcription first. A resolved personal choice
  is never reopened just because Windows has more candidates.
  The host keeps the personal result if Windows lookup exceeds its deadline.
  Local kana restoration and model scoring do not consume that lookup budget.
- `WindowsCandidates.ReviewAsync` keeps the original offsets and combines
  automatic choices with other words in the transcription. Candidate zero is
  the spelling inserted immediately. After a verified insertion, the first
  conversion key opens the menu. `ManualAsync` (or `Menu`
  with an existing lookup) merges the displayed spelling, personal choices and
  Windows candidates. For a kana reading, hiragana and katakana come first.
  Locate the displayed spelling by value in this menu; retain the pre-review
  spelling for learning when the user accepts a verified correction.
- Typing and dictation share `ConversionNavigation.Move`, `Cycle` and `FirstRow`.
  Left and Right only navigate words, starting at the last and first respectively.
  Down/Space and Up/Shift+Space cycle forward and back in the vertical list.
  With several words the first press opens the first word without changing it.
  In HamType composition and KoeType re-convertible dictation right after
  insertion, `Shift+Right` (also usable from the start) and `Shift+Left` expand
  the selection to include adjacent particles or standalone digits at the range
  edge, and the opposite direction shrinks it. Expanding alone does not change
  the displayed spelling, and manually combined ranges are excluded from
  automatic personal dictionary learning.
  Standalone single half-width or full-width digits at the start or middle of
  Japanese text can also be selected individually with Left/Right without
  splitting multi-digit numbers, decimals, dates, or URLs. Selecting one offers
  hiragana and katakana readings (Space once selects hiragana; Up selects
  katakana, then hiragana) while preserving the rest of the text even when
  length changes. No automatic replacement or personal dictionary learning occurs
  for standalone single-digit edits.
- `assets.json` pins the two files to put in the model directory. Regenerate
  them with `prepare.py`, and recalibrate `NameContext.g.cs` with
  `calibrate_names.py` when changing the model. The weights are external to
  the NuGet package. The voice-only kana decoder also uses `kana.bin`.
- On Windows, `CorrectionDictionary` reads the user's groups and readings.
  Call `Refresh()` before taking the `Index` snapshot for a conversion. The
  IME and Japanese dictation both match whole words. The longest registered
  spelling takes precedence among matches that respect word boundaries.
  `TryLearn` merges a batch of confirmed manual choices by reading or spelling
  without changing fixed terms. Supply the original displayed word and final
  spelling, not the whole sentence, previews, automatic decisions, manually
  combined ranges, or standalone single-digit edits. `Replace`
  expects the snapshot originally opened by the grid. A stale edit cannot
  overwrite a newer dictionary.

From KoeType, run `dotnet run -c Release --project tests/spelling -- app/models`
and `dotnet run -c Release --project tests/direct-input -- app/models`.
Run `dotnet run -c Release --project tests/web-input` separately to check
Windows WebView2 textareas and contenteditable fields. Both input tests
use their own foreground windows and isolated dictionaries.
Set `KOETYPE_DEPTH_PCM` to a 16 kHz mono signed PCM16 file of
「深度モデルと地震の震度です。」 to include actual speech recognition in the
isolated field test.
From HamType, `./build.ps1 -Test -Bundle` checks the IME and creates the
combined Windows archive with one copy of the model and runtime.
