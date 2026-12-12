using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace KoeType.Desktop
{
    /// <summary>
    /// KoeType's own display language: "system" or a code from <see cref="LocaleCatalog"/> ("en", "ja", "ko", "zh-Hant", …).
    /// Only KoeType's UI text follows it: thread cultures, speech recognition, recognised text, file names and OS names
    /// are never changed or translated. Because CurrentUICulture is left alone, "system" is always re-read from Windows
    /// and never sticks to an earlier choice.
    /// </summary>
    /// <remarks>
    /// Notices (status lines, result notes, guard reasons) are produced once in their Japanese source form and kept that
    /// way in memory; <see cref="Message"/> renders them for the current language each time they are shown, so text that
    /// is already on screen or stored in the history can be shown again after switching. English and Japanese wording
    /// stays in the code; other languages come from <see cref="LocaleCatalog"/>, keyed by the English wording for
    /// notices. Low-level diagnostics (engine status, library versions and paths) stay in English when untranslated.
    /// </remarks>
    internal static class UiLanguage
    {
        public const string SystemPreference = "system";
        public const string English = "en";
        public const string Japanese = "ja";

        private static readonly CultureInfo StartupUiCulture = CultureInfo.CurrentUICulture;
        private static readonly HashSet<string> LoggedMissingKeys = new HashSet<string>(StringComparer.Ordinal);

        private static volatile string code = Resolve(SystemPreference);
        private static string preference = SystemPreference;

        /// <summary>Raised on the thread that called <see cref="Apply"/> (the UI thread) when the preference or language changes.</summary>
        public static event EventHandler? Changed;

        /// <summary>The resolved display language, one of <see cref="LocaleCatalog.Codes"/>.</summary>
        public static string Code => code;

        /// <summary>The normalized preference last applied: "system" or a catalog code.</summary>
        public static string Preference => preference;

        public static bool IsJapanese => code == Japanese;

        public static bool IsEnglish => code == English;

        public static bool IsRightToLeft => LocaleCatalog.IsRightToLeft(code);

        /// <summary>The language Windows shows (what "system" resolves to right now).</summary>
        public static string SystemCode => Resolve(SystemPreference);

        /// <summary>
        /// Manual choices follow the speech languages. System selection can use the full translation catalog.
        /// </summary>
        public static string Normalize(string? value)
        {
            string trimmed = (value ?? string.Empty).Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, SystemPreference, StringComparison.OrdinalIgnoreCase))
            {
                return SystemPreference;
            }

            string tag = SpeechLanguageChoice.Normalize(LocaleCatalog.Match(trimmed));
            foreach (string supported in SpeechLanguageChoice.SupportedTags)
                if (tag == supported) return tag;
            return SystemPreference;
        }

        public static void Apply(string? value)
        {
            string normalized = Normalize(value);
            string resolved = Resolve(normalized);
            bool changed = resolved != code || normalized != preference;
            preference = normalized;
            code = resolved;
            if (changed)
            {
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Picks KoeType's own UI literal for the current language: Japanese and English from the code, other languages
        /// from the catalog by key (English if it has none). Never use it for user text.
        /// </summary>
        public static string Text(string key, string ja, string en)
        {
            string current = code;
            // A key shared with the preview uses the catalog's wording in English and Japanese too.
            if (current == Japanese) return LocaleCatalog.Get(Japanese, key) ?? ja;
            if (current == English) return LocaleCatalog.Get(English, key) ?? en;
            return Localized(current, key) ?? en;
        }

        /// <summary>The catalog text for a key in a language other than English and Japanese; logs a missing key once.</summary>
        internal static string? Localized(string language, string key)
        {
            string? text = LocaleCatalog.Get(language, key);
            if (text == null)
            {
                LogMissingOnce(language + " " + key);
            }

            return text;
        }

        /// <summary>
        /// Renders a KoeType-generated notice (kept in its Japanese source form) in the UI language. Null is empty.
        /// Not for recognised text: that is shown exactly as recognised.
        /// </summary>
        public static string Message(string? notice)
        {
            if (string.IsNullOrEmpty(notice))
            {
                return string.Empty;
            }

            return IsJapanese ? notice : NoticeCatalog.Render(notice, code, out _, logMissing: true);
        }

        /// <summary>True when the notice is KoeType's own wording: every Japanese sentence has a translation, whatever the current language.</summary>
        public static bool IsKnownMessage(string? notice)
        {
            if (string.IsNullOrWhiteSpace(notice))
            {
                return false;
            }

            NoticeCatalog.Render(notice, English, out bool complete, logMissing: false);
            return complete;
        }

        /// <summary>
        /// The notice of an unconfirmed insertion without the sentences that only say it couldn't be confirmed (its status
        /// says that); other problems, e.g. the clipboard not restored, stay. Source form in and out.
        /// </summary>
        public static string WithoutUnconfirmedNote(string? notice)
        {
            return NoticeCatalog.WithoutUnconfirmed(notice);
        }

        private static string Resolve(string normalized)
        {
            if (normalized != SystemPreference)
            {
                if (normalized == "zh" && SystemCode == "zh-Hant") return "zh-Hant";
                return LocaleCatalog.Match(normalized) ?? English;
            }

            // Windows' display languages for this user in preference order, read fresh so nothing KoeType sets can feed
            // back into them. The first one KoeType offers wins; with none of them, English.
            foreach (string language in WindowsLanguages())
            {
                string? match = LocaleCatalog.Match(language);
                if (match != null)
                {
                    return match;
                }
            }

            return English;
        }

        private static IEnumerable<string> WindowsLanguages()
        {
            List<string> languages = new List<string>();
            try
            {
                uint count = 0;
                uint length = 0;
                if (GetUserPreferredUILanguages(MUI_LANGUAGE_NAME, out count, null, ref length) && length > 0)
                {
                    char[] buffer = new char[length];
                    if (GetUserPreferredUILanguages(MUI_LANGUAGE_NAME, out count, buffer, ref length))
                    {
                        languages.AddRange(new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries));
                    }
                }
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException || ex is DllNotFoundException)
            {
            }

            try
            {
                languages.Add(CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()).Name);
            }
            catch (Exception ex) when (ex is CultureNotFoundException || ex is EntryPointNotFoundException || ex is DllNotFoundException)
            {
            }

            languages.Add(StartupUiCulture.Name);
            return languages;
        }

        private static void LogMissingOnce(string what)
        {
            lock (LoggedMissingKeys)
            {
                if (LoggedMissingKeys.Count >= 40 || !LoggedMissingKeys.Add(what))
                {
                    return;
                }
            }

            DesktopLog.Info("表示言語の訳がない項目: " + what);
        }

        private const uint MUI_LANGUAGE_NAME = 0x8;

        [DllImport("kernel32.dll")]
        private static extern ushort GetUserDefaultUILanguage();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetUserPreferredUILanguages(uint flags, out uint count, [Out] char[]? buffer, ref uint length);

        /// <summary>Japanese source notice → other languages. Exact sentences first, then patterns that carry numbers/paths.</summary>
        private static class NoticeCatalog
        {
            private const string LogNote = "Details were written to the log.";
            private const int MaxMissingLogs = 20;

            private static readonly Dictionary<string, string> Sentences = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // Recording, recognition and the speech engine.
                ["音声認識を準備できませんでした。"] = "Couldn't prepare speech recognition.",
                ["録音を開始できませんでした。"] = "Couldn't start recording.",
                ["マイクの接続とプライバシー設定を確認してください。"] = "Check the microphone connection and privacy settings.",
                ["音声入力を完了できませんでした。"] = "Couldn't finish voice input.",
                ["音声を聞き取れませんでした。"] = "No speech was recognized.",
                ["話した言語は音声入力に対応していません。"] = "The spoken language is not supported for dictation.",
                ["音声入力でエラーが起きました。"] = "An error occurred during voice input.",
                ["最後の結果を確認してください。"] = "Please check the last result.",
                ["録音を続けられませんでした。"] = "Recording couldn't continue.",
                ["マイクの接続を確認してください。"] = "Check the microphone connection.",
                ["詳細はログに記録しました。"] = LogNote,
                ["前の音声入力を処理しています。"] = "The previous voice input is still being processed.",
                ["音声認識に必要なファイルが見つかりません。"] = "Files needed for speech recognition are missing.",
                ["KoeType の build.ps1 で復元できます。"] = "Run KoeType's build.ps1 to restore them.",
                ["マイクを開けません。"] = "Can't open the microphone.",
                ["Windows の「サウンド」で既定の入力を、プライバシー設定でマイクへのアクセスを確認してください。"] =
                    "Check the default input in Windows Sound settings and microphone access in Privacy settings.",
                ["録音中に入力デバイスが切断されました。"] = "The input device was disconnected during recording.",
                ["マイクの音声データが途中で途切れました。"] = "The microphone audio stopped partway.",
                ["録音は終了しています。"] = "Recording has already ended.",
                ["一部の区間を最後まで文字にできませんでした。"] = "Part of the recording couldn't be fully transcribed.",
                ["録音データの読み出しが中断されました。"] = "Reading the recorded audio was interrupted.",
                ["音声入力が一部だけ完了しました。"] = "Voice input finished only partly.",
                ["直前の結果を確認してコピーできます。"] = "You can review and copy the last result.",
                ["音声認識が中断されました。"] = "Speech recognition was interrupted.",
                ["このモデルは言語の自動判定に対応していません。"] = "This model doesn't support automatic language detection.",
                ["このモデルはクリーン文体または中断に対応していません。"] = "This model doesn't support clean transcripts or cancellation.",
                ["音声認識に失敗しました"] = "Speech recognition failed",
                ["音声認識モデルの機能情報を取得できませんでした"] = "Couldn't read the speech model's capabilities",
                ["音声認識セッションを作成できませんでした"] = "Couldn't create a speech recognition session",
                ["文字起こしが最後まで完了しませんでした"] = "Transcription didn't finish",
                ["設定で話す言語を選び直してください。"] = "Choose another speech language in Settings.",

                // Muting other sounds while recording.
                ["ミュートできなかった音声出力があります。"] = "Some audio outputs couldn't be muted.",
                ["ミュートを元に戻せなかった音声出力があります。"] = "Some audio outputs couldn't be unmuted.",
                ["Windows のサウンド設定を確認してください。"] = "Check the sound settings in Windows.",

                // Engine status reasons (TranscribeNative.StatusText).
                ["引数が不正です"] = "invalid argument",
                ["未実装の機能です"] = "not implemented",
                ["ファイルが見つかりません"] = "file not found",
                ["GGUF モデルファイルが壊れているか形式が違います"] = "the GGUF model file is damaged or in the wrong format",
                ["対応していないモデル構造です"] = "unsupported model architecture",
                ["対応していないモデルの種類です"] = "unsupported model type",
                ["メモリが不足しています"] = "not enough memory",
                ["計算バックエンドでエラーが発生しました"] = "the compute backend reported an error",
                ["対応していない言語です"] = "unsupported language",
                ["対応していないタスクです"] = "unsupported task",
                ["対応していないタイムスタンプ指定です"] = "unsupported timestamp option",
                ["中断されました"] = "interrupted",
                ["構造体サイズが不正です（ABI 不整合）"] = "invalid structure size (ABI mismatch)",
                ["音声が長すぎます"] = "the audio is too long",
                ["出力が上限に達し、文字起こしが途中で切れました"] = "the output limit was reached and the transcript was cut off",
                ["同じ出力の繰り返しを検出したため、文字起こしを途中で止めました"] = "transcription stopped because the output kept repeating",
                ["このモデルは音声認識に対応していません"] = "this model doesn't support speech recognition",
                ["音声が短すぎます"] = "the audio is too short",
                ["不明なエラーです"] = "unknown error",

                // Insertion and its guards.
                ["開始したときの入力先を確認できませんでした。"] = "Couldn't identify the field that was active when recording started.",
                ["KoeType の画面が選ばれていたため、入力していません。"] = "Not typed because a KoeType window was selected.",
                ["入力する文字がありません。"] = "There is no text to type.",
                ["取り消したため、入力していません。"] = "Not typed because it was canceled.",
                ["キーが押されたままだったため、入力していません。"] = "Not typed because keys were still held down.",
                ["前の入力を処理中のため、入力していません。"] = "Not typed because the previous input is still in progress.",
                ["入力先を確認してください。"] = "Please check the target field.",
                ["入力欄を再確認できなかったため、入力していません。"] = "Not typed because the text field couldn't be checked again.",
                ["元のクリップボードを完全には戻せませんでした。"] = "The original clipboard couldn't be fully restored.",
                ["入力していません。"] = "Not typed.",
                ["入力先が変わったため、入力していません。"] = "Not typed because the target changed.",
                ["キーが押されたため、入力していません。"] = "Not typed because a key was pressed.",
                ["入力されたか確認できませんでした。"] = "Couldn't confirm whether the text was typed.",
                ["入力欄を確認してください。"] = "Please check the text field.",
                ["入力先のウィンドウが閉じられました。"] = "The target window was closed.",
                ["話し始めたときと別のウィンドウが前面にあるため、入力していません。"] = "Not typed because a different window is in front than when you started speaking.",
                ["入力先のウィンドウが最小化されています。"] = "The target window is minimized.",
                ["メニューが開いているため、入力していません。"] = "Not typed because a menu is open.",
                ["入力欄の選択が変わったため、入力していません。"] = "Not typed because the selected field changed.",
                ["デスクトップやタスクバーには入力できません。"] = "Can't type into the desktop or taskbar.",
                ["パスワード欄には入力しません。"] = "KoeType doesn't type into password fields.",
                ["選ばれている欄は入力できない状態です。"] = "The selected field is disabled.",
                ["選ばれている欄は読み取り専用です。"] = "The selected field is read-only.",
                ["文字を入力できる欄が選ばれていません。"] = "No text field is selected.",
                ["管理者として実行中のアプリには入力できません。"] = "Can't type into apps running as administrator.",
                ["入力先の応答がなかったため、入力されたか確認できませんでした。"] = "The target didn't respond, so it couldn't be confirmed whether the text was typed.",
                ["入力欄の文字数の上限などで、一部だけ入力しました。"] = "Only part was typed, possibly because of the field's length limit.",

                // Clipboard route.
                ["クリップボードを他のアプリが使用中のため、入力していません。"] = "Not typed because another app is using the clipboard.",
                ["クリップボードを使えなかったため、入力していません。"] = "Not typed because the clipboard was unavailable.",
                ["クリップボードが別の内容に変わったため、入力していません。"] = "Not typed because the clipboard content changed.",
                ["入力先がキー操作を受け付けませんでした。"] = "The target didn't accept keyboard input.",
                ["貼り付けの前にクリップボードが別の内容に変わったため、入力されたか確認できませんでした。"] =
                    "The clipboard changed before pasting, so it couldn't be confirmed whether the text was typed.",
                ["入力先が貼り付けを受け付けたか確認できませんでした。"] = "Couldn't confirm whether the target accepted the paste.",
                ["入力の準備中にエラーが起きたため、入力していません。"] = "Not typed because an error occurred while preparing input.",
                ["クリップボードに元へ戻せない形式のデータがあるため、入力していません。"] = "Not typed because the clipboard holds data that couldn't be restored afterwards.",
                ["クリップボードの内容を確認できなかったため、入力していません。"] = "Not typed because the clipboard contents couldn't be checked.",
                ["クリップボードのデータが大きいため、入力していません。"] = "Not typed because the clipboard data is too large.",

                // Settings.
                ["実行ファイルの場所を確認できませんでした。"] = "Couldn't determine where the KoeType executable is.",
            };

            /// <summary>Whole-notice or sentence patterns. Numbers, codes and paths are carried over unchanged.</summary>
            private static readonly (Regex Pattern, Func<Match, Wording, string?> Render)[] Patterns =
            {
                (new Regex(@"^入力済み (\d+) / (\d+) 文字。$"), (m, w) => w.Format("Typed {0} of {1} characters.", m.Groups[1].Value, m.Groups[2].Value)),
                (new Regex(@"^エラーコード: (0x[0-9A-Fa-f]{8})。$"), (m, w) => w.Format("Error code: {0}.", m.Groups[1].Value)),
                (new Regex(@"^(?:話し言葉|話す言語)「([^」]+)」には対応していません。$"), (m, w) => w.Format("The speech language {0} isn't supported.", m.Groups[1].Value)),
                (new Regex(@"^録音を続けられませんでした: (.+)$", RegexOptions.Singleline), (m, w) => Nested(w, "Recording couldn't continue: {0}", m.Groups[1].Value)),
                (new Regex(@"^音声認識モデルが見つかりません: (.+)$"), (m, w) => w.Format("Speech recognition model not found: {0}", m.Groups[1].Value)),
                (new Regex(@"^音声認識ライブラリの契約ファイルが見つかりません: (.+)$"), (m, w) => w.Format("The speech library manifest is missing: {0}", m.Groups[1].Value)),
                (new Regex(@"^音声認識ライブラリの契約ファイルを読み取れません: (.+)$"), (m, w) => w.Format("Couldn't read the speech library manifest: {0}", m.Groups[1].Value)),
                (new Regex(@"^音声認識ライブラリのファイルが見つかりません: (.+)$"), (m, w) => w.Format("Speech recognition library file not found: {0}", m.Groups[1].Value)),
                (new Regex(@"^音声認識ライブラリを読み込めませんでした: (.+)（x64 版か、Visual C\+\+ ランタイムが入っているか確認してください）$"),
                    (m, w) => w.Format("Couldn't load the speech recognition library: {0} (check that it is the x64 build and that the Visual C++ runtime is installed).", m.Groups[1].Value)),
                (new Regex(@"^CPU 計算バックエンドが登録されていません。(.+) に ggml-cpu-\*\.dll があるか確認してください。$"),
                    (m, w) => w.Format("No CPU backend is available. Check that {0} contains ggml-cpu-*.dll.", m.Groups[1].Value)),
                (new Regex(@"^CPU 計算バックエンド（ggml-cpu-\*\.dll）を (.+) から登録できませんでした$"),
                    (m, w) => w.Format("Couldn't register the ggml CPU backend from {0}", m.Groups[1].Value)),
                (new Regex(@"^読み込んだ transcribe\.dll の版が (.+) です。(.+) が必要です。$"),
                    (m, w) => w.Format("Loaded transcribe.dll version {0}; KoeType needs {1}.", m.Groups[1].Value, m.Groups[2].Value)),
                (new Regex(@"^音声認識ライブラリの版が対応外です（version=(.*), header_hash=(.*)）。transcribe\.cpp (.+)（header_hash=(.+)）の公式配布物を (.+) に置いてください。$"),
                    (m, w) => w.Format("Unsupported speech library (version={0}, header_hash={1}). Use the official transcribe.cpp {2} release (header_hash={3}) in {4}.",
                        m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value)),
                (new Regex(@"^モデルの入力サンプリング周波数が 16000 Hz ではありません（(\d+) Hz）。$"),
                    (m, w) => w.Format("The model expects {0} Hz; KoeType requires 16000 Hz.", m.Groups[1].Value)),
                (new Regex(@"^Cohere Transcribe 2\.0 の音声認識モデルではありません（arch=([^）]*)）: (.+)$"),
                    (m, w) => w.Format("This isn't a Cohere Transcribe 2.0 speech model (arch={0}): {1}", m.Groups[1].Value, m.Groups[2].Value)),

                // TranscribeException: "{context}: {reason}（status={n}: {native}）". The native text is diagnostic only.
                (new Regex(@"^(.+?): (.+?)（status=(-?\d+): [^）]*）$", RegexOptions.Singleline), (m, w) =>
                {
                    string? context = Exact(m.Groups[1].Value, w) ?? PatternOnly(m.Groups[1].Value, w);
                    string? reason = Exact(m.Groups[2].Value, w);
                    return context == null || reason == null ? null : w.Format("{0}: {1} (status={2}).", context, reason, m.Groups[3].Value);
                }),
                (new Regex(@"^音声認識モデルを読み込めませんでした（(.+)）$"), (m, w) => w.Format("Couldn't load the speech recognition model ({0})", m.Groups[1].Value)),
            };

            private static readonly Regex SentenceEnd = new Regex(@"(?<=。)");
            private static readonly HashSet<string> LoggedMissing = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>The reasons TextInsertion, EditControlInsertion and ClipboardPaste give for an unconfirmed insertion.</summary>
            private static readonly HashSet<string> UnconfirmedOnly = new HashSet<string>(StringComparer.Ordinal)
            {
                "入力されたか確認できませんでした。",
                "入力欄を確認してください。",
                "入力先を確認してください。",
                "入力先の応答がなかったため、入力されたか確認できませんでした。",
                "貼り付けの前にクリップボードが別の内容に変わったため、入力されたか確認できませんでした。",
                "入力先が貼り付けを受け付けたか確認できませんでした。",
            };

            public static string WithoutUnconfirmed(string? notice)
            {
                if (string.IsNullOrEmpty(notice))
                {
                    return string.Empty;
                }

                StringBuilder kept = new StringBuilder();
                foreach (string piece in SentenceEnd.Split(notice))
                {
                    if (!UnconfirmedOnly.Contains(piece.Trim()))
                    {
                        kept.Append(piece);
                    }
                }

                return kept.ToString().Trim();
            }

            /// <summary>
            /// The notice in a language: English from <see cref="Sentences"/> and <see cref="Patterns"/>, then the
            /// catalog's wording of that English for other languages (English where the catalog has none).
            /// <paramref name="complete"/> is true when every Japanese sentence was KoeType's own wording.
            /// </summary>
            public static string Render(string notice, string language, out bool complete, bool logMissing)
            {
                Wording wording = new Wording(language, logMissing);
                string trimmed = notice.Trim();
                string? whole = Exact(trimmed, wording) ?? PatternOnly(trimmed, wording);
                if (whole != null)
                {
                    complete = true;
                    return whole;
                }

                StringBuilder builder = new StringBuilder();
                bool missing = false;
                bool matched = false;
                foreach (string piece in SentenceEnd.Split(trimmed))
                {
                    string sentence = piece.Trim();
                    if (sentence.Length == 0)
                    {
                        continue;
                    }

                    string? rendered = Exact(sentence, wording) ?? PatternOnly(sentence, wording);
                    if (rendered == null)
                    {
                        if (ContainsJapanese(sentence))
                        {
                            missing = true;
                            if (logMissing)
                            {
                                LogMissing("英語表示の訳がない通知: " + sentence);
                            }

                            continue;
                        }

                        // OS or library text that is already not Japanese (an English message, a path, a code).
                        rendered = sentence;
                    }
                    else
                    {
                        matched = true;
                    }

                    if (builder.Length > 0)
                    {
                        builder.Append(wording.SentenceSeparator);
                    }

                    builder.Append(rendered);
                }

                complete = matched && !missing;
                if (builder.Length == 0)
                {
                    return wording.Say("Something went wrong in KoeType.") + wording.SentenceSeparator + wording.Say(LogNote);
                }

                return builder.ToString();
            }

            private static string? Exact(string sentence, Wording wording)
            {
                return Sentences.TryGetValue(sentence.Trim(), out string? english) ? wording.Say(english) : null;
            }

            private static string? PatternOnly(string text, Wording wording)
            {
                foreach ((Regex pattern, Func<Match, Wording, string?> render) in Patterns)
                {
                    Match match = pattern.Match(text);
                    if (match.Success)
                    {
                        string? result = render(match, wording);
                        if (result != null)
                        {
                            return result;
                        }
                    }
                }

                return null;
            }

            private static string? Nested(Wording wording, string template, string inner)
            {
                string rendered = Render(inner, wording.Language, out bool complete, logMissing: false);
                return complete ? wording.Format(template, rendered) : null;
            }

            private static bool ContainsJapanese(string text)
            {
                foreach (char c in text)
                {
                    if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\u3400' && c <= '\u9FFF') || (c >= '\uFF01' && c <= '\uFF9F') || (c >= '\u3000' && c <= '\u303F'))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static void LogMissing(string line)
            {
                lock (LoggedMissing)
                {
                    if (LoggedMissing.Count >= MaxMissingLogs || !LoggedMissing.Add(line))
                    {
                        return;
                    }
                }

                DesktopLog.Info(line);
            }

            /// <summary>KoeType's English notice wording → the display language. Values ({0}, …) are inserted as they are.</summary>
            private sealed class Wording
            {
                private static readonly Regex Placeholder = new Regex(@"\{(\d)\}");

                private readonly bool logMissing;

                public Wording(string language, bool logMissing)
                {
                    Language = language;
                    this.logMissing = logMissing;
                }

                public string Language { get; }

                /// <summary>Chinese runs sentences together like Japanese; the other offered languages use a space.</summary>
                public string SentenceSeparator => Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? string.Empty : " ";

                public string Say(string english)
                {
                    if (Language == English)
                    {
                        return english;
                    }

                    string? text = LocaleCatalog.Notice(Language, english);
                    if (text == null && logMissing)
                    {
                        LogMissing("表示言語の訳がない通知: " + Language + " " + english);
                    }

                    return text ?? english;
                }

                public string Format(string template, params string[] values)
                {
                    return Placeholder.Replace(Say(template), m =>
                    {
                        int index = m.Groups[1].Value[0] - '0';
                        return index < values.Length ? values[index] : m.Value;
                    });
                }
            }
        }
    }
}
