using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Automation;
using static System.Windows.Automation.Text.TextPatternRangeEndpoint;
using Hamster.Spelling;
using KoeType;
using KoeType.Desktop;
using NAudio.Wave;

internal static class WebInputTests
{
    private const string Heard = "橋と橋。", Edited = "橋とハシ。";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args is ["--target", var profile])
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            return WebTarget.Run(profile);
        }
        UiLanguage.Apply("ja");
        int result = 1;
        using var context = new ApplicationContext();
        using var start = new System.Windows.Forms.Timer { Interval = 1 };
        start.Tick += async (_, _) =>
        {
            start.Stop();
            try { await Run(); result = 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { context.ExitThread(); }
        };
        start.Start();
        Application.Run(context);
        return result;
    }

    private static async Task Run()
    {
        string folder = Directory.CreateTempSubdirectory("koetype-web-").FullName;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                ArgumentList = { "--target", Path.Combine(folder, "WebView2") },
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            }) ?? throw new InvalidOperationException("Cannot launch the WebView2 test field");
            try
            {
                NativeMethods.AllowSetForegroundWindow(process.Id);
                var handle = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                if (!long.TryParse(handle, out long hwnd)) throw new IOException("WebView2 initialization failed");
                if (NativeMethods.GetWindowThreadProcessId((IntPtr)hwnd, out var pid) == 0 || pid != process.Id)
                    throw new IOException("Unexpected WebView2 test window");
                if (NativeMethods.GetForegroundWindow() != (IntPtr)hwnd)
                {
                    // Same non-printing key-up as the native field test.
                    var up = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
                    up.U.ki.wVk = 0xff;
                    up.U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
                    NativeMethods.SendInput(1, [up], Marshal.SizeOf<NativeMethods.INPUT>());
                    NativeMethods.SetForegroundWindow((IntPtr)hwnd);
                    for (int i = 0; i < 40 && NativeMethods.GetForegroundWindow() != (IntPtr)hwnd; i++)
                        await Task.Delay(25);
                }
                var page = new Page(process, (IntPtr)hwnd);
                await Check(page, "rich", "cold", Path.Combine(folder, "cold.json"));
                Console.WriteLine("PASS first dictation before WebView2 accessibility initialization");
                await CheckFieldProperties(page);
                await CheckLateFocus(page);
                CheckUnicodeInput();
                foreach (string field in new[] { "rich", "plain" })
                {
                    if (!OpenClipboard(IntPtr.Zero)) throw new Exception("Could not hold the clipboard for the test");
                    try
                    {
                        uint before = GetClipboardSequenceNumber();
                        await Check(page, field, "locked", Path.Combine(folder, $"{field}-locked.json"));
                        if (before != GetClipboardSequenceNumber()) throw new Exception("Clipboard changed");
                    }
                    finally { CloseClipboard(); }
                    Console.WriteLine($"PASS {field} / no typing into auto-advancing web fields while clipboard is locked");
                }
                foreach (string field in new[] { "rich", "plain" })
                foreach (string test in new[] { "short-busy", "reference", "quick-switch", "busy-switch", "busy-switch-back", "busy-replaced",
                    "busy-start", "busy-stop", "switch-during-check",
                    "unavailable", "switch-back", "refuse-first", "review", "digit", "continue",
                    "switch", "switch-before-input", "moved-before-input", "selected-before-input", "changed-before-input", "replaced",
                    "empty", "selected", "end", "changed", "moved", "refuse", "interrupt" })
                {
                    Console.WriteLine($"RUN {field} / {test}");
                    await Check(page, field, test, Path.Combine(folder, $"{field}-{test}.json"));
                    Console.WriteLine($"PASS {field} / {test}");
                }
            }
            finally
            {
                if (!process.HasExited)
                {
                    try
                    {
                        await process.StandardInput.WriteLineAsync("quit");
                        await process.WaitForExitAsync().WaitAsync(Timeout);
                    }
                    finally
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                            await process.WaitForExitAsync().WaitAsync(Timeout);
                        }
                    }
                }
            }
            if (process.ExitCode != 0) throw new IOException($"WebView2 child exited {process.ExitCode}");
        }
        finally
        {
            // The WebView2 runtime can briefly hold files after the last control closes.
            for (int i = 0; ; i++)
            {
                try { Directory.Delete(folder, recursive: true); break; }
                catch (Exception ex) when (i < 100 && ex is IOException or UnauthorizedAccessException)
                { await Task.Delay(100); }
            }
        }
    }

    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

    static void CheckUnicodeInput()
    {
        const string message = "もう残件はなさそうですか？ 🎤 한국어 ABC";
        var inputs = TextInsertion.UnicodeInput(message);
        if (inputs?.Length != message.Length * 2) throw new Exception("Incomplete text batch");
        for (int i = 0; i < inputs.Length; i++)
        {
            var key = inputs[i].U.ki;
            if (inputs[i].type != NativeMethods.INPUT_KEYBOARD || key.wVk != 0 || key.wScan != message[i / 2] ||
                key.dwFlags != (i % 2 == 0 ? 4u : 4u | NativeMethods.KEYEVENTF_KEYUP) || key.dwExtraInfo != TextInsertion.InputMarker)
                throw new Exception($"Incorrect Unicode input at {i}");
        }
        foreach (char c in "\r\n\t\0\u001b\u2028\u2029")
            if (TextInsertion.UnicodeInput("a" + c + "b") != null) throw new Exception("Control key in text batch");
        Console.WriteLine("PASS OpenCode Unicode order, surrogate pairs, key releases and control characters");
    }

    static async Task CheckFieldProperties(Page page)
    {
        async Task<FocusedElementInfo> Focus(string command, string id, bool readOnly = false)
        {
            page.Guard(await page.Read(command), id);
            var watch = Stopwatch.StartNew();
            do
            {
                var info = await FocusedElementInfo.QueryAsync(TimeSpan.FromMilliseconds(700));
                if (info is { HasKeyboardFocus: true, IsEnabled: true, RuntimeId.Length: > 0 } &&
                    (id == "secret" ? info.IsPassword : !info.IsPassword && info.ValueReadOnly == readOnly))
                    return info;
                await Task.Delay(25);
            } while (watch.Elapsed < Timeout);
            throw new Exception($"UI Automation did not report {command}");
        }
        var first = await Focus("plain", "plain");
        var locked = await Focus("readonly", "plain", true);
        var restored = await Focus("writable", "plain");
        var password = await Focus("password", "secret");
        if (!first.SameElementAs(locked) || !first.SameElementAs(restored) || first.SameElementAs(password))
            throw new Exception("Unexpected field identity");
        Console.WriteLine("PASS fresh focus, read-only and password properties");
    }

    private sealed record State(string Active, string Value, string Other, int Enters, int Arrows, int Selected,
        int Appearances, bool Duplicate, int Pastes, int Changes, int Keys, bool VisitedOther, bool Stray);

    private sealed class Page(Process child, IntPtr window)
    {
        private IntPtr focus;

        public async Task<State> Read(string command = "read")
        {
            await child.StandardInput.WriteLineAsync(command).ConfigureAwait(false);
            var line = await child.StandardOutput.ReadLineAsync().WaitAsync(Timeout).ConfigureAwait(false);
            return JsonSerializer.Deserialize<State>(line ?? throw new EndOfStreamException())
                ?? throw new InvalidDataException("Missing DOM state");
        }

        public void Guard(State state, string field, bool sending = false)
        {
            if (state.Stray) throw new InvalidOperationException($"Input reached another editor: {state}");
            var now = TargetSnapshot.Capture();
            if (child.HasExited || now.ProcessId != child.Id || now.Foreground != window || now.InMenu ||
                !NativeMethods.IsChild(window, now.FocusWindow) || state.Active != field ||
                (focus != IntPtr.Zero && focus != now.FocusWindow) ||
                (sending && (Control.ModifierKeys != Keys.None || NativeMethods.IsKeyDown(NativeMethods.VK_LWIN) ||
                NativeMethods.IsKeyDown(NativeMethods.VK_RWIN))))
                throw new InvalidOperationException($"Lost dedicated field: {state.Active}, hwnd={now.FocusWindow}, expected={focus}, " +
                    $"child={NativeMethods.IsChild(window,now.FocusWindow)}, pid={now.ProcessId}/{child.Id}, " +
                    $"window={now.Foreground}/{window}, menu={now.InMenu}, modifiers={Control.ModifierKeys}");
            focus = now.FocusWindow;
        }

        public async Task Press(string field, Keys key, DictationController controller, bool armed = true)
        {
            var state = await Read();
            if (controller.Phase != DictationPhase.Idle || controller.CanReconvert != armed)
                throw new InvalidOperationException($"Reconversion ended before {key}");
            var down = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
            if (key == Keys.Packet)
            {
                // A literal continuation, independent of the user's IME mode and keyboard layout.
                down.U.ki.dwFlags = 4; // KEYEVENTF_UNICODE
                down.U.ki.wScan = '続';
            }
            else
            {
                down.U.ki.wVk = (ushort)(key & Keys.KeyCode);
                if ((key & Keys.KeyCode) is Keys.Left or Keys.Right) down.U.ki.dwFlags = 1; // KEYEVENTF_EXTENDEDKEY
            }
            var up = down;
            up.U.ki.dwFlags |= NativeMethods.KEYEVENTF_KEYUP;
            var shift = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
            shift.U.ki.wVk = (ushort)Keys.ShiftKey;
            var release = shift;
            release.U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
            NativeMethods.INPUT[] inputs = key.HasFlag(Keys.Shift) ? [shift, down, up, release] : [down, up];
            Guard(state, field, sending: true);
            if (NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) != inputs.Length)
                throw new InvalidOperationException($"Could not send {key}");
        }
    }

    private static SpellingStrip? Strip => Application.OpenForms.OfType<SpellingStrip>().SingleOrDefault(s => s.Visible);

    static async Task CheckLateFocus(Page page)
    {
        foreach (var command in new[] { "announce", "switch" })
        {
            page.Guard(await page.Read("plain"), "plain");
            var watch = Stopwatch.StartNew();
            while (!await Task.Run(() => Ready("plain", "前後", "前", "")))
            {
                if (watch.Elapsed >= Timeout) throw new TimeoutException("Missing opening caret");
                await Task.Delay(10);
            }
            var target = TargetSnapshot.Capture();
            using var keys = new SpellingKeys(target, null);
            if (!await keys.WaitForOpeningAsync(keys.Lost)) throw new Exception("Could not capture field");
            await Task.Delay(50);
            bool same = command == "announce";
            var outcome = await TextInsertion.RunAsync(Heard, target, keys.Original, 0, keys.Lost,
                captureRange: range =>
                {
                    if (range == null || keys.Position == null) throw new Exception("Missing recording position");
                    page.Guard(page.Read(command).GetAwaiter().GetResult(), same ? "plain" : "rich");
                }, recording: keys);
            var state = await page.Read();
            page.Guard(state, same ? "plain" : "rich");
            if (state.Other != "前後" || state.Value != (same ? $"前{Heard}後" : "前後") ||
                state.Pastes != (same ? 1 : 0) || state.Changes != state.Pastes ||
                outcome.Status != (same ? ResultStatus.Inserted : ResultStatus.NotInserted))
                throw new Exception($"Late {command}: {state}, {outcome.Status} {outcome.Reason}");
            Console.WriteLine($"PASS late focus / {command}");
        }
    }

    private static async Task Check(Page page, string field, string test, string path)
    {
        var dictionary = new CorrectionDictionary(path);
        if (!dictionary.Available || dictionary.Entries.Count != 0) throw new InvalidDataException(path);
        using var keys = new HotkeyManager();
        using var indicator = new RecordingIndicator();
        var history = new ResultHistory();
        var settings = new DesktopSettings { MuteWhileRecording = false };
        string heard = test == "digit" ? "3から始まる。" : Heard;
        using var controller = new DictationController(new Recording(heard), null, keys, indicator, history,
            () => settings, dictionary, Task.FromResult<SpellingModel?>(null));

        async Task Expect(string active, string value, string transcript, bool armed, string? selected = null)
        {
            var watch = Stopwatch.StartNew();
            State state;
            do
            {
                state = await page.Read();
                page.Guard(state, active);
                if (state.Other != "前後" || state.Enters != 0 || state.Arrows != 0 || state.Duplicate || state.Appearances > 1)
                    throw new InvalidOperationException($"Unexpected page input: {state}");
                if (state.Value == value && state.Appearances == 1 && state.Selected == 0 &&
                    controller.Phase == DictationPhase.Idle && controller.CanReconvert == armed &&
                    history.Items.Count == 1 && history.Latest is { Status: ResultStatus.Inserted } latest &&
                    latest.Text == transcript &&
                    (selected == null ? Strip == null : Strip is { ContainsFocus: false } strip &&
                        strip.AccessibleDescription == selected)) return;
                await Task.Delay(25);
            } while (watch.Elapsed < Timeout);
            throw new TimeoutException($"Expected {value}, selected={selected}, armed={armed}; got {state}, " +
                $"{controller.Phase}, armed={controller.CanReconvert}, strip={Strip?.AccessibleDescription}, " +
                $"history={history.Latest?.Text}/{history.Latest?.Status}, {history.Latest?.Note} {controller.LastNotice}");
        }

        var start = await page.Read(field);
        if (start.Value != "前後" || start.Other != "前後") throw new InvalidDataException(start.ToString());
        bool selectedText = test is "selected" or "selected-before-input";
        if (selectedText) start = await page.Read("selected");
        else if (test is "empty" or "end") start = await page.Read(test);
        string prefix = selectedText ? "前😀" : test switch { "empty" => "", "end" => "前後", _ => "前" };
        string suffix = test is "empty" or "end" ? "" : "後";
        string text = prefix + heard + suffix, edited = prefix + Edited + suffix;
        page.Guard(start, field);
        // Wait for the accessibility tree to reflect the test fixture reset.
        // WebView2 publishes selection updates independently of script results.
        async Task WaitForCaret(string id, string value, string left, string selection = "")
        {
            var ready = Stopwatch.StartNew();
            while (!await Task.Run(() => Ready(id, value, left, selection)))
            {
                if (ready.Elapsed >= Timeout) throw new TimeoutException($"WebView2 did not publish the caret in {id}");
                page.Guard(await page.Read(), id);
                await Task.Delay(25);
            }
        }
        if (test != "cold") await WaitForCaret(field, start.Value, prefix, selectedText ? "旧" : "");
        bool switching = test is "quick-switch" or "busy-switch" or "busy-switch-back" or "busy-replaced";
        bool restore = test is "switch-before-input" or "switch-back" or "reference" or "moved-before-input" or "selected-before-input" or "switch-during-check";
        string initial = switching ? test : test switch { "busy-start" or "short-busy" => "busy", "refuse-first" => "refuse", "locked" => "auto", _ => "read" };
        page.Guard(await page.Read(initial), field, sending: true);
        controller.HandleHotkey();
        if (controller.Phase != DictationPhase.Recording) throw new InvalidOperationException(controller.LastNotice);
        if (test is "busy-stop" or "switch-during-check")
        {
            await Task.Delay(350);
            page.Guard(await page.Read(test == "busy-stop" ? "busy" : "busy-switch"), field, sending: true);
        }
        else if (!switching && test != "short-busy") page.Guard(await page.Read(), field);
        if (switching || restore || test is "changed-before-input" or "replaced" or "unavailable" or "refuse-first" or "locked")
        {
            var offers = new List<DictationResult>();
            controller.InputBlocked += offers.Add;
            var other = field == "plain" ? "rich" : "plain";
            var expected = test is "switch-before-input" or "busy-switch" or "quick-switch" ? other : field;
            if (test != "switch-during-check") await Task.Delay(850);
            if (switching || test is "refuse-first" or "locked")
                page.Guard(await page.Read(), expected);
            else if (test == "reference")
            {
                if ((await page.Read(test)).Active != "") throw new Exception("Original page still focused");
            }
            else if (test == "changed-before-input")
            {
                page.Guard(await page.Read(test), field);
                await WaitForCaret(field, "別後", "別");
            }
            else if (test is "unavailable" or "replaced")
                page.Guard(await page.Read(test), field);
            else if (test is "moved-before-input" or "selected-before-input")
                page.Guard(await page.Read(selectedText ? "moved" : "end"), field);
            else if (test != "switch-during-check")
            {
                page.Guard(await page.Read("switch"), other);
                if (test == "switch-back")
                {
                    await WaitForCaret(other, "前後", "前");
                    page.Guard(await page.Read("end"), field);
                }
            }
            if (restore && test is not ("reference" or "switch-during-check"))
                await WaitForCaret(expected, start.Value, test is "switch-back" or "moved-before-input" ? "前後" : "前");
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.StateChanged += (_, _) => { if (controller.Phase == DictationPhase.Idle) idle.TrySetResult(); };
            controller.HandleHotkey();
            await idle.Task.WaitAsync(Timeout);
            var state = await page.Read();
            page.Guard(state, restore ? field : expected);
            if ((switching && test != "busy-replaced" || test is "switch-before-input" or "switch-back" or "switch-during-check") && !state.VisitedOther)
                throw new Exception($"Focus never left the starting editor: {state}");
            if (restore)
            {
                if (state.Value != text || state.Other != "前後" || state.Changes != 1 || state.Appearances != 1 ||
                    state.Duplicate || state.Pastes > 1 || state.Enters != 0 || state.Arrows != 0 ||
                    history.Items is not [{ Status: ResultStatus.Inserted, Text: Heard }] || offers.Count != 0 ||
                    Strip != null || (state.Active != field && controller.CanReconvert))
                    throw new Exception($"Expected one insertion at the opening range: {state}, {history.Latest?.Status}, {history.Latest?.Note}");
                return;
            }
            if (test == "locked")
            {
                if (state.Value != "前後" || state.Other != "前後" || state.Keys != 0 || state.Pastes != 0 ||
                    state.Changes != 0 || history.Latest is not { Status: ResultStatus.NotInserted, Text: Heard,
                        Note: "クリップボードを他のアプリが使用中のため、入力していません。" })
                    throw new Exception($"Unexpected input with locked clipboard: {state}, {history.Latest?.Status}");
                return;
            }
            if (test == "refuse-first")
            {
                if (state.Value != "前後" || state.Other != "前後" || state.Appearances != 0 || state.Pastes != 1 ||
                    offers.Count != 0 || history.Latest is not { Status: ResultStatus.Unconfirmed, Text: Heard })
                    throw new Exception($"Rejected first paste: {history.Latest?.Status}, attempts={state.Pastes}");
                return;
            }
            string unchanged = test == "changed-before-input" ? "別後" : "前後";
            if (state.Value != unchanged || state.Other != "前後" || state.Appearances != 0 || state.Changes != 0 ||
                state.Pastes != 0 || state.Keys != 0 || controller.CanReconvert || Strip != null ||
                offers is not [{ Status: ResultStatus.NotInserted, Text: Heard }] || offers[0] != history.Latest)
                throw new Exception($"Expected one copy offer and both editors unchanged: {state}, {history.Latest?.Status}");
            if (test == "unavailable" && history.Latest.Note != TargetGuard.UnverifiedField)
                throw new Exception($"Expected a field verification failure: {history.Latest.Note}");
            return;
        }
        controller.HandleHotkey();
        await Expect(field, text, heard, true);
        switch (test)
        {
            case "digit":
                const string kana = "さんから始まる。";
                await page.Press(field, Keys.Right, controller);
                await Expect(field, text, heard, true, "3");
                await page.Press(field, Keys.Space, controller);
                await Expect(field, prefix + kana + suffix, kana, true, "さん");
                await page.Press(field, Keys.Enter, controller);
                await Expect(field, prefix + kana + suffix, kana, false);
                if (dictionary.Entries.Count != 0) throw new Exception("Learned a digit reading");
                break;
            case "end":
            case "empty":
            case "selected":
            case "review":
                await page.Press(field, Keys.Left, controller);
                await Expect(field, text, Heard, true, "橋");
                if (test == "review")
                {
                    await page.Press(field, Keys.Shift | Keys.Left, controller);
                    await Expect(field, text, Heard, true, "と橋");
                    await page.Press(field, Keys.Shift | Keys.Right, controller);
                    await Expect(field, text, Heard, true, "橋");
                }
                await page.Press(field, Keys.Up, controller);
                await Expect(field, edited, Edited, true, "ハシ");
                await page.Press(field, Keys.Enter, controller);
                await Expect(field, edited, Edited, false);
                // Allow a leaked Enter to run its DOM handler before resetting the fixture.
                await Task.Delay(120);
                await Expect(field, edited, Edited, false);
                break;
            case "continue":
                await page.Press(field, Keys.Packet, controller);
                await Expect(field, $"前{Heard}続後", Heard, false);
                break;
            case "switch":
                await page.Read("switch");
                await Expect(field == "plain" ? "rich" : "plain", $"前{Heard}後", Heard, false);
                break;
            case "refuse":
            case "interrupt":
                await page.Press(field, Keys.Left, controller);
                await Expect(field, text, Heard, true, "橋");
                await page.Read("refuse");
                await page.Press(field, Keys.Up, controller);
                if (test == "interrupt")
                {
                    var timer = Stopwatch.StartNew();
                    while (true)
                    {
                        var state = await page.Read();
                        page.Guard(state, field);
                        if (state.Selected == Heard.Length) break;
                        if (timer.Elapsed >= Timeout) throw new TimeoutException("No pending selection");
                        await Task.Delay(1);
                    }
                }
                else await Expect(field, text, Heard, false);
                await page.Press(field, Keys.Packet, controller, armed: test == "interrupt");
                await Expect(field, $"前{Heard}続後", Heard, false);
                if (dictionary.Entries.Count != 0) throw new Exception("Learned a rejected paste");
                break;
            case "changed":
            case "moved":
                await page.Press(field, Keys.Left, controller);
                await Expect(field, text, Heard, true, "橋");
                var modified = await page.Read(test);
                await page.Press(field, Keys.Up, controller);
                await Expect(field, modified.Value, Heard, false);
                if (dictionary.Entries.Count != 0) throw new Exception("Learned an unverified change");
                break;
        }
    }

    private static bool Ready(string field, string value, string prefix, string selection)
    {
        var e = AutomationElement.FocusedElement;
        if (e?.Current.HasKeyboardFocus != true || e.Current.AutomationId != field ||
            !e.TryGetCurrentPattern(TextPattern.Pattern, out var text) ||
            !e.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            ((ValuePattern)pattern).Current.Value != value) return false;
        var provider = (TextPattern)text;
        var ranges = provider.GetSelection();
        if (ranges.Length != 1 || ranges[0].GetText(2) != selection) return false;
        var left = ranges[0].Clone();
        left.MoveEndpointByRange(End, left, Start);
        left.MoveEndpointByRange(Start, provider.DocumentRange, Start);
        return left.GetText(10) == prefix;
    }

    private sealed class Recording(string heard) : IDictationService
    {
        public IReadOnlySet<string> SpeechLanguages { get; } = new HashSet<string> { "ja" };
        public IReadOnlyList<string> Engines => ["cohere"];
        public DictationCapture Start(string? language, bool mute) => new(new Microphone(), (_, _) => heard);
    }

    private sealed class Microphone : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = new(16000, 16, 1);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public void StartRecording()
        {
            var samples = Enumerable.Repeat((byte)32, 32000).ToArray();
            DataAvailable?.Invoke(this, new WaveInEventArgs(samples, samples.Length));
        }
        public void StopRecording() => Task.Run(() => RecordingStopped?.Invoke(this, new StoppedEventArgs()));
        public void Dispose() { }
    }
}
