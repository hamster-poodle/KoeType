using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hamster.Spelling;

namespace KoeType.Desktop
{
    internal enum DictationPhase
    {
        Idle,
        Recording,
        Transcribing,
        Inserting,
    }

    internal enum RecordingStyle
    {
        /// <summary>Key still down, not yet known whether it is a tap or a hold.</summary>
        Undecided,
        Toggle,
        Hold,
    }

    internal sealed record SpellingDecision(string Text, InsertOutcome? Failure = null, ManualCorrection[]? Corrections = null);

    /// <summary>
    /// One dictation at a time: hotkey → DictationService.Start → Stop/Cancel → result → guarded typing or copy fallback.
    /// The microphone is opened only inside Start() and released by the service when the capture ends.
    /// </summary>
    internal sealed class DictationController : IDisposable
    {
        private const int HoldThresholdMs = 450;

        /// <summary>From the end of recording; a result that reaches the target sooner never shows the processing mark.</summary>
        private const int ProcessingMarkDelayMs = 300;

        private readonly IDictationService? service;
        private readonly string? serviceError;
        private readonly HotkeyManager hotkeys;
        private readonly RecordingIndicator indicator;
        private readonly ResultHistory history;
        internal CorrectionDictionary Dictionary { get; }
        private readonly Task<SpellingModel?> spelling;
        private readonly WindowsCandidates candidates = new();
        private SpellingKeys? spellingKeys;
        // Each stage can serve the current utterance while one expired call unwinds.
        // Slow Windows lookups must never occupy the registered-word workers.
        private readonly SemaphoreSlim registeredWorkers = new(2, 2);
        private readonly SemaphoreSlim refinementWorkers = new(2, 2);
        private readonly CancellationTokenSource stopChoices = new();
        private readonly List<Task> pendingChoices = [];
        private readonly Func<DesktopSettings> settings;
        private readonly System.Windows.Forms.Timer holdTimer;
        private readonly SynchronizationContext? ui = SynchronizationContext.Current;

        private DictationCapture? capture;
        private string[]? speechLanguages;
        private MarkState? mark;
        private CancellationTokenSource? insertCancellation;
        private string? outputNotice;
        private long pressedAt;
        private int holdKey;
        private bool cancelRequested;
        private bool disposed;

        public DictationController(IDictationService? service, string? serviceError, HotkeyManager hotkeys, RecordingIndicator indicator, ResultHistory history, Func<DesktopSettings> settings, CorrectionDictionary? dictionary = null, Task<SpellingModel?>? spelling = null)
        {
            this.service = service;
            this.serviceError = serviceError;
            this.hotkeys = hotkeys;
            this.indicator = indicator;
            this.history = history;
            this.settings = settings;
            Dictionary = dictionary ?? new CorrectionDictionary();
            this.spelling = spelling ?? Task.Run(() =>
            {
                try { return new SpellingModel(System.IO.Path.Combine(AppContext.BaseDirectory, "models")); }
                catch (Exception ex) { DesktopLog.Error("表記モデルの読み込み", ex); return null; }
            });
            holdTimer = new System.Windows.Forms.Timer { Interval = 25 };
            holdTimer.Tick += OnHoldTimerTick;
            OutputMuteLease.Log = DesktopLog.Error;
        }

        public event EventHandler? StateChanged;
        public event Action? MicrophoneAccessDenied;
        public event Action<DictationResult>? InputBlocked;

        public DictationPhase Phase { get; private set; }

        public RecordingStyle Style { get; private set; }

        public string? LastNotice { get; private set; }

        /// <summary>The speech models' language codes, read once; empty when speech recognition is unavailable.</summary>
        public IReadOnlyCollection<string> SpeechLanguages
        {
            get
            {
                if (speechLanguages != null)
                {
                    return speechLanguages;
                }

                try
                {
                    speechLanguages = service?.SpeechLanguages.ToArray() ?? Array.Empty<string>();
                }
                catch (Exception ex)
                {
                    DesktopLog.Error("話す言語の一覧", ex);
                    speechLanguages = Array.Empty<string>();
                }

                return speechLanguages;
            }
        }

        public void HandleHotkey()
        {
            if (disposed)
            {
                return;
            }

            switch (Phase)
            {
                case DictationPhase.Idle:
                    Begin();
                    break;
                case DictationPhase.Recording:
                    if (Style != RecordingStyle.Hold)
                    {
                        Stop();
                    }

                    break;
                default:
                    // Previous result is still being processed; ignore rather than queue.
                    break;
            }
        }

        public void Stop()
        {
            if (Phase != DictationPhase.Recording || capture == null)
            {
                return;
            }

            holdTimer.Stop();
            SetPhase(DictationPhase.Transcribing);
            try
            {
                capture.Stop();
            }
            catch (Exception ex)
            {
                DesktopLog.Error("録音の停止", ex);
            }
        }

        public void Cancel()
        {
            HideMark();
            if (Phase == DictationPhase.Recording || Phase == DictationPhase.Transcribing)
            {
                cancelRequested = true;
                ReleaseSpellingKeys();
                holdTimer.Stop();
                if (Phase == DictationPhase.Recording)
                    SetPhase(DictationPhase.Transcribing);
                try
                {
                    capture?.Cancel();
                }
                catch (Exception ex)
                {
                    DesktopLog.Error("録音の取消", ex);
                }
            }
            else if (Phase == DictationPhase.Inserting)
            {
                insertCancellation?.Cancel();
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            Cancel();
            disposed = true;
            ReleaseSpellingKeys();
            holdTimer.Dispose();
            _ = Task.WhenAll([spelling, stopChoices.CancelAsync(), ..pendingChoices]).ContinueWith(_ =>
            {
                registeredWorkers.Dispose();
                refinementWorkers.Dispose();
                stopChoices.Dispose();
                if (spelling.IsCompletedSuccessfully) spelling.Result?.Dispose();
            }, TaskScheduler.Default);
            hotkeys.SetCancelEnabled(false);
        }

        private void Begin()
        {
            if (service == null)
            {
                EndSession(serviceError ?? "音声認識を準備できませんでした。");
                return;
            }

            // Read once: this recording keeps the spoken language it started with, whatever is chosen meanwhile.
            DesktopSettings current = settings();
            string? speechLanguage = SpeechLanguageChoice.ModelCode(current.SpeechLanguage);
            if (speechLanguage != null)
            {
                // Checked before the microphone opens. An unsupported choice is never replaced by another language.
                bool supported;
                try
                {
                    supported = service.SpeechLanguages.Contains(speechLanguage);
                }
                catch (Exception ex)
                {
                    DesktopLog.Error("話す言語の確認", ex);
                    EndSession(DescribeError(ex, "録音を開始できませんでした。"));
                    return;
                }

                if (!supported)
                {
                    DesktopLog.Info("対応していない話す言語: " + speechLanguage);
                    EndSession("話す言語「" + SpeechLanguageChoice.Endonym(SpeechLanguageChoice.Tag(speechLanguage)) + "」には対応していません。設定で話す言語を選び直してください。");
                    return;
                }
            }

            outputNotice = null;
            TargetSnapshot target = TargetSnapshot.Capture();
            pressedAt = Environment.TickCount64;
            cancelRequested = false;
            TypingAnchor win32Anchor = IndicatorPlacement.FromWin32(target);
            TaskCompletionSource<TypingAnchor?>? uiaAnchor = IndicatorPlacement.IsDecisive(win32Anchor, target)
                ? null
                : new TaskCompletionSource<TypingAnchor?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<FocusedElementInfo?> startFocus = FocusedElementInfo.QueryAsync(
                TimeSpan.FromMilliseconds(800),
                uiaAnchor == null ? null : (element, info) => uiaAnchor.TrySetResult(IndicatorPlacement.Probe(element, info, target)));
            DictationCapture session;
            try
            {
                session = service.Start(speechLanguage, current.MuteWhileRecording);
            }
            catch (Exception ex)
            {
                DesktopLog.Error("録音の開始", ex);
                EndSession(DescribeError(ex, "録音を開始できませんでした。マイクの接続を確認してください。"), ex);
                return;
            }

            capture = session;
            MarkState state = new MarkState(target, win32Anchor, uiaAnchor?.Task);
            mark = state;
            if (speechLanguage is null or "ja")
            {
                spellingKeys = new SpellingKeys(target, startFocus);
                spellingKeys.Arm(Stop);
            }

            Style = current.Mode == RecordingMode.ToggleOnly ? RecordingStyle.Toggle : RecordingStyle.Undecided;
            holdKey = (hotkeys.Gesture ?? current.Hotkey).VirtualKey;

            // Shown while recording when other sounds couldn't all be muted; nothing claims they were.
            outputNotice = session.OutputMuteProblem;
            SetPhase(DictationPhase.Recording, outputNotice);
            if (Style == RecordingStyle.Undecided)
            {
                holdTimer.Start();
            }

            _ = ShowIndicatorWhenPlacedAsync(session, state);
            _ = RunSessionAsync(session, state, startFocus, speechLanguage);
        }

        private async Task ShowIndicatorWhenPlacedAsync(DictationCapture session, MarkState state)
        {
            try
            {
                if (state.Uia is { IsCompleted: false })
                {
                    TimeSpan remaining = IndicatorPlacement.AnchorWait - TimeSpan.FromMilliseconds(Environment.TickCount64 - pressedAt);
                    if (remaining > TimeSpan.Zero)
                        await Task.WhenAny(state.Uia, Task.Delay(remaining)).ConfigureAwait(true);
                }

                // A slow provider must never show a mark for a cancelled, disconnected, or newer recording.
                if (disposed || Phase != DictationPhase.Recording || !ReferenceEquals(capture, session) || !ReferenceEquals(mark, state) || session.RecordingEnded.IsCompleted)
                    return;

                (Rectangle bounds, float scale) = state.GetPlacement();
                indicator.ShowAt(bounds, scale, IndicatorMode.Recording, () => session.InputLevel);
            }
            catch (Exception ex)
            {
                DesktopLog.Error("録音中表示の配置", ex);
            }
        }

        private async Task ShowProcessingWhenSlowAsync(MarkState state)
        {
            try
            {
                await Task.Delay(ProcessingMarkDelayMs).ConfigureAwait(true);
                if (!ReferenceEquals(mark, state) || state.Dispatched)
                    return;

                // A short recording may have ended before its mark was placed; the target monitor fallback applies then.
                (Rectangle bounds, float scale) = state.GetPlacement();
                indicator.ShowAt(bounds, scale, IndicatorMode.Processing);
            }
            catch (Exception ex)
            {
                DesktopLog.Error("処理中表示の配置", ex);
            }
        }

        /// <summary>The worker closes the delay gate immediately; only the UI thread touches the window.</summary>
        private void OnInputDispatched(MarkState state)
        {
            if (!state.MarkDispatched())
                return;
            ui?.Post(_ =>
            {
                if (ReferenceEquals(mark, state))
                    HideMark();
            }, null);
        }

        private void HideMark()
        {
            mark = null;
            if (indicator.Visible)
                indicator.Hide();
        }

        /// <summary>
        /// Current engine identifier for session hand-over, or null if nothing was transcribed.
        /// </summary>
        private string? TranscribedBy()
        {
            if (service == null)
                return null;
            IReadOnlyList<string> used = service.Engines;
            if (used.Count == 0)
                return null;
            return "cohere";
        }

        private async Task RunSessionAsync(DictationCapture session, MarkState state, Task<FocusedElementInfo?> startFocus,
            string? speechLanguage)
        {
            try
            {
                string raw;
                try
                {
                    // An unplugged microphone can close before the remaining audio is decoded.
                    await session.RecordingEnded.ConfigureAwait(true);
                    // Other sounds were restored (or not) when the microphone closed; the end notice reports a failure.
                    outputNotice = session.OutputMuteProblem;
                    if (!disposed && Phase == DictationPhase.Recording)
                    {
                        holdTimer.Stop();
                        SetPhase(DictationPhase.Transcribing);
                    }
                    raw = await session.Completion.ConfigureAwait(true);
                    if (disposed) return;
                    // Escape can arrive after the worker completed but before the UI received its result.
                    if (cancelRequested) throw new OperationCanceledException();
                }
                catch (Exception) when (disposed) { return; }
                catch (Exception ex) when (cancelRequested || ex is OperationCanceledException)
                {
                    EndSession();
                    return;
                }
                catch (PartialDictationException partial)
                {
                    // Never typed, so there is no spelling to choose: History keeps it as recognised.
                    string partialText = TextInsertion.Normalize(partial.PartialText);
                    if (partialText.Length != 0)
                        history.Add(new DictationResult(partialText, ResultStatus.PartialRecognition, partial.Message, TranscribedBy()));
                    EndSession(partial.Message, partial);
                    return;
                }
                catch (Exception ex)
                {
                    DesktopLog.Error("音声認識", ex);
                    EndSession(DescribeError(ex, "音声入力を完了できませんでした。"), ex);
                    return;
                }

                capture = null;
                holdTimer.Stop();
                string text = TextInsertion.Normalize(raw);
                if (text.Length == 0)
                {
                    EndSession("音声を聞き取れませんでした。");
                    return;
                }

                DictationResult result = history.Add(new DictationResult(text, model: TranscribedBy()));
                SetPhase(DictationPhase.Inserting);
                InsertOutcome outcome;
                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    insertCancellation = cancellation;
                    try
                    {
                        var decision = await ChooseSpellingAsync(text, state.Target, startFocus, cancellation.Token, speechLanguage).ConfigureAwait(true);
                        ReleaseSpellingKeys();
                        if (disposed || cancellation.IsCancellationRequested)
                        {
                            outcome = InsertOutcome.Failed("取り消したため、入力していません。");
                        }
                        else if (decision.Failure != null)
                        {
                            outcome = decision.Failure;
                        }
                        else
                        {
                            text = decision.Text;
                            if (result.Text != text)
                            {
                                result.Text = text;
                                history.NotifyChanged();
                            }

                            outcome = await TextInsertion.RunAsync(text, state.Target, startFocus, holdKey, cancellation.Token, () => OnInputDispatched(state)).ConfigureAwait(true);
                            if (outcome.Status == ResultStatus.Inserted && decision.Corrections is { Length: > 0 } changes &&
                                !Dictionary.TryLearn(changes))
                                DesktopLog.Info("確定した表記を要注意語に保存できませんでした。");
                        }
                    }
                    catch (Exception ex)
                    {
                        DesktopLog.Error("認識結果の入力", ex);
                        outcome = InsertOutcome.Unconfirmed("入力されたか確認できませんでした。入力欄を確認してください。", text.Length);
                    }
                    finally
                    {
                        insertCancellation = null;
                    }

                    if (disposed) return;
                    result.Status = outcome.Status;
                    result.Note = outcome.Partly
                        ? $"入力済み {outcome.SentChars} / {outcome.TotalChars} 文字。{outcome.Reason}"
                        : outcome.Reason;
                }

                history.NotifyChanged();
                // An unconfirmed result keeps its status in History; only its other problems are announced.
                EndSession(result.Status == ResultStatus.Unconfirmed ? UiLanguage.WithoutUnconfirmedNote(result.Note) : result.Note);
                if (outcome.OfferCopy && history.Latest == result) InputBlocked?.Invoke(result);
            }
            catch (Exception ex)
            {
                DesktopLog.Error("音声入力の後処理", ex);
                EndSession("音声入力でエラーが起きました。最後の結果を確認してください。");
            }
        }

        private static async Task<T> RunChoiceStageAsync<T>(SemaphoreSlim workers, CancellationToken token, Func<Task<T>> start)
        {
            await workers.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                var result = await start().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return result;
            }
            finally { workers.Release(); }
        }

        private async Task<SpellingPlan?> AutomaticAsync(string text, SpellingIndex dictionary, bool japanese,
            CancellationToken cancellation)
        {
            if (disposed || !spelling.IsCompletedSuccessfully || spelling.Result is not { } model ||
                cancellation.IsCancellationRequested) return null;
            var shutdown = stopChoices.Token;
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, shutdown,
                spellingKeys?.Lost ?? CancellationToken.None);
            var token = lifetime.Token;
            bool kana = japanese && SpellingModel.IsKanaUtterance(text);

            SpellingPlan? ChooseRegistered()
            {
                if (kana) return model.RestoreKana(text, dictionary, token);
                var matches = dictionary.FindMatches(text);
                if (matches.Count == 0) return japanese ? new SpellingPlan(text, matches, []) : null;
                token.ThrowIfCancellationRequested();
                var result = model.Choose(text, matches, token);
                return result == null ? null : new SpellingPlan(text, matches, result);
            }

            var registered = RunChoiceStageAsync(registeredWorkers, token, () => Task.Run(ChooseRegistered, token));
            async Task<SpellingPlan?> WithWindowsCandidates()
            {
                using (lifetime)
                {
                    SpellingPlan? first = null;
                    try
                    {
                        first = await registered.ConfigureAwait(false);
                        if (first == null || !japanese) return first;
                        // Bound only the wait for Windows (including a busy STA pool).
                        // Neither kana loading nor local scoring is a stalled lookup.
                        lifetime.CancelAfter(250);
                        return await RunChoiceStageAsync(refinementWorkers, token,
                            () => candidates.RefineAsync(model, first, dictionary, token, kana,
                                () => lifetime.CancelAfter(Timeout.Infinite))).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { return first; }
                    catch (Exception ex) { DesktopLog.Error(first == null ? "表記の選択" : "変換候補の選択", ex); return first; }
                }
            }

            // Track the actual workers for disposal, not the deadline-limited wait.
            // Only this utterance's completed first pass can survive its timeout.
            var choice = WithWindowsCandidates();
            pendingChoices.RemoveAll(t => t.IsCompleted);
            pendingChoices.Add(choice);
            SpellingPlan? plan;
            try { plan = await choice.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { plan = registered.IsCompletedSuccessfully ? registered.Result : null; }
            return shutdown.IsCancellationRequested ? null : plan;
        }

        // Cohere's auto mode doesn't report a language code. Kana are decisive.
        // With Han alone, keep even a single Japanese word ("橋。") but avoid
        // applying Japanese readings to e.g. simplified Chinese. Probe the
        // Windows Japanese repertoire only; the transcript stays Unicode.
        private static readonly Encoding? JapaneseCharacters = CodePagesEncodingProvider.Instance.GetEncoding(
            932, new EncoderReplacementFallback(""), DecoderFallback.ReplacementFallback);

        private static bool JapaneseResult(string text, string? speechLanguage)
        {
            if (speechLanguage != null) return speechLanguage == "ja";
            if (text.Any(c => c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ' or >= 'ｦ' and <= 'ﾝ')) return true;
            bool hasKanji = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] is >= '가' and <= '힣') return false;
                if (text[i] is not (>= '\u3400' and <= '\u4dbf' or >= '一' and <= '鿿' or >= '\uf900' and <= '\ufaff')) continue;
                if (JapaneseCharacters?.GetByteCount(text.AsSpan(i, 1)) == 0) return false;
                hasKanji = true;
            }
            return hasKanji;
        }

        // Only a close ranking or an explicit Space opens review. A confident
        // result can go straight to guarded insertion, even if Enter is taken.
        internal async Task<SpellingDecision> ChooseSpellingAsync(string text, TargetSnapshot target,
            Task<FocusedElementInfo?> startFocus, CancellationToken cancellation, string? speechLanguage = null)
        {
            Dictionary.Refresh();
            var dictionary = Dictionary.Index;
            bool japanese = JapaneseResult(text, speechLanguage);
            var plan = await AutomaticAsync(text, dictionary, japanese, cancellation);
            if (disposed || cancellation.IsCancellationRequested) return new(text, InsertOutcome.Failed("取り消したため、入力していません。"));
            if (spellingKeys?.Failure is { } lost) return new(text, lost);
            if (spellingKeys?.FullReviewRequested != true && (plan == null || !plan.Ranks.Any(r => r.Length > 1)))
                return new(plan == null ? text : CorrectionDictionary.Compose(plan.Text, plan.Slots, plan.Ranks.Select(r => r[0]).ToArray()));

            // The Japanese dictionary works even while the model is loading.
            if (plan == null)
            {
                var matches = dictionary.FindMatches(text);
                plan = new(text, matches, matches.Select(m => new[] { Math.Max(0, m.Candidates.ToList().IndexOf(m.Source)) }).ToArray());
            }
            using var temporary = spellingKeys == null ? new SpellingKeys(target, startFocus) : null;
            temporary?.PrepareReview();
            var keys = spellingKeys ?? temporary!;
            if (keys.Failure != null) return new(text, keys.Failure);
            using var reviewing = CancellationTokenSource.CreateLinkedTokenSource(cancellation, keys.Lost);
            var token = reviewing.Token;
            try
            {
                var words = candidates.ReviewAsync(plan, dictionary, japanese, token);
                var original = await startFocus.WaitAsync(token);
                var anchor = new TaskCompletionSource<TypingAnchor?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var focus = await FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(700),
                    (element, info) => anchor.TrySetResult(IndicatorPlacement.Probe(element, info, target, preferCaret: true))).WaitAsync(token);
                var now = TargetSnapshot.Capture();
                var failure = TargetGuard.Check(target, original, now, focus);
                if (failure != null) return new(text, failure);
                if (!keys.CanConfirm) return new(text, InsertOutcome.Failed("入力していません。"));
                var win32 = IndicatorPlacement.FromWin32(now);
                if (win32.Caret == null && !anchor.Task.IsCompleted)
                    await Task.WhenAny(anchor.Task, Task.Delay(75, token));
                var position = IndicatorPlacement.Choose(win32, anchor.Task.IsCompletedSuccessfully ? anchor.Task.Result : null, target, preferCaret: true);
                var slots = await words.WaitAsync(token);
                if (slots.Length == 0) slots = [new(0, plan.Text, [plan.Text], "")];
                // Opening a word reorders its menu; learn from the pre-review spelling.
                var initial = slots.Select(s => s.Candidates[0]).ToArray();
                var picks = new int[slots.Length];
                using var strip = new SpellingStrip(plan.Text, slots, picks, candidates, keys, target, position);
                HideMark();
                failure = await strip.PromptAsync(token);
                if (failure != null) return new(text, failure);
                token.ThrowIfCancellationRequested();
                var changes = slots.Select((s, i) => new ManualCorrection(s.Reading, initial[i], s.Candidates[picks[i]]))
                    .Where(c => c.Reading.Length != 0 && c.Before != c.After).ToArray();
                return new(CorrectionDictionary.Compose(plan.Text, slots, picks), Corrections: changes);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return new(text, keys.Failure ?? InsertOutcome.Failed("取り消したため、入力していません。"));
            }
        }

        private void ReleaseSpellingKeys()
        {
            spellingKeys?.Dispose();
            spellingKeys = null;
        }

        private void EndSession(string? notice = null, Exception? failure = null)
        {
            if (outputNotice != null)
            {
                notice += outputNotice;
                outputNotice = null;
            }

            holdTimer.Stop();
            capture = null;
            ReleaseSpellingKeys();
            HideMark();
            SetPhase(DictationPhase.Idle, notice);
            // A late device error can be wrapped in a partial recognition. Finish
            // saving the result and releasing the microphone before opening Settings.
            if (MicrophoneAccess.WasDenied(failure)) MicrophoneAccessDenied?.Invoke();
        }

        private void SetPhase(DictationPhase phase, string? notice = null)
        {
            Phase = phase;
            LastNotice = notice;
            if (phase == DictationPhase.Transcribing)
            {
                // All stop gestures meet here, including release after a hold.
                spellingKeys?.PrepareReview();
                if (indicator.Visible) indicator.Hide();
                // One deadline from recording stop through insertion. Cancel already retired the mark.
                if (mark is MarkState state && ui != null)
                    _ = ShowProcessingWhenSlowAsync(state);
            }
            hotkeys.SetCancelEnabled(phase != DictationPhase.Idle);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnHoldTimerTick(object? sender, EventArgs e)
        {
            if (Phase != DictationPhase.Recording || Style == RecordingStyle.Toggle)
            {
                holdTimer.Stop();
                return;
            }

            long elapsed = Environment.TickCount64 - pressedAt;
            bool down = hotkeys.IsTriggerDown(holdKey);
            if (Style == RecordingStyle.Undecided)
            {
                if (!down)
                {
                    // Short tap: keep recording until the next press.
                    Style = RecordingStyle.Toggle;
                    holdTimer.Stop();
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                else if (elapsed >= HoldThresholdMs)
                {
                    Style = RecordingStyle.Hold;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }

                return;
            }

            if (Style == RecordingStyle.Hold && !down)
            {
                Stop();
            }
        }

        /// <summary>
        /// A notice for a failure, in KoeType's source form so it can be shown in either UI language. The first message
        /// in the exception chain that KoeType knows how to word is kept (with its numbers and paths); anything else,
        /// e.g. raw OS or library text, becomes the fallback plus a pointer to the log, which has the full detail.
        /// </summary>
        internal static string DescribeError(Exception ex, string fallback)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                string message = (e.Message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (UiLanguage.IsKnownMessage(message))
                {
                    return message;
                }
            }

            if (ex.Message.StartsWith("録音を続けられませんでした", StringComparison.Ordinal))
            {
                fallback = "録音を続けられませんでした。マイクの接続を確認してください。";
            }

            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is System.Runtime.InteropServices.COMException)
                {
                    return fallback + $"エラーコード: 0x{e.HResult:X8}。詳細はログに記録しました。";
                }
            }

            return fallback + "詳細はログに記録しました。";
        }

        /// <summary>Both marks share this dictation's first placement. Only the dispatch flag crosses threads.</summary>
        private sealed class MarkState(TargetSnapshot target, TypingAnchor win32, Task<TypingAnchor?>? uia)
        {
            private (Rectangle Bounds, float Scale)? placement;
            private int dispatched;

            public TargetSnapshot Target { get; } = target;

            public Task<TypingAnchor?>? Uia { get; } = uia;

            public bool Dispatched => Volatile.Read(ref dispatched) != 0;

            /// <summary>True only for the first dispatch notification.</summary>
            public bool MarkDispatched() => Interlocked.Exchange(ref dispatched, 1) == 0;

            public (Rectangle Bounds, float Scale) GetPlacement()
            {
                if (placement is { } saved) return saved;
                TypingAnchor? automation = Uia is { IsCompletedSuccessfully: true } ? Uia.Result : null;
                Rectangle? anchor = IndicatorPlacement.Choose(win32, automation, Target);
                var result = IndicatorPlacement.Compute(anchor, Target);
                placement = result;
                return result;
            }
        }
    }
}
