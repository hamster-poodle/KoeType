using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>
    /// Fixed strings of the Settings / History window. English and Japanese are here (same wording as
    /// preview/press-key/strings.js); other languages come from <see cref="LocaleCatalog"/> under the preview's keys
    /// (desktop-only ones under "desktop."), with English for anything missing.
    /// Runtime notices from other parts go through UiLanguage.Message; dictated text is never translated.
    /// </summary>
    internal sealed class MainWindowText
    {
        private static readonly Dictionary<string, MainWindowText> Localized = new Dictionary<string, MainWindowText>(System.StringComparer.Ordinal);

        private MainWindowText()
        {
        }

        public static MainWindowText Current
        {
            get
            {
                string code = UiLanguage.Code;
                if (code == UiLanguage.Japanese) return Japanese;
                if (code == UiLanguage.English) return English;
                lock (Localized)
                {
                    if (!Localized.TryGetValue(code, out MainWindowText? text))
                    {
                        text = For(code);
                        Localized[code] = text;
                    }

                    return text;
                }
            }
        }

        /// <summary>The display language these strings are in ("en", "ja", "ko", …).</summary>
        public string Code { get; private init; } = UiLanguage.English;

        public bool IsJapanese { get; private init; }

        // Window, header, navigation
        public string TitleSettings { get; private init; } = string.Empty;
        public string TitleHistory { get; private init; } = string.Empty;
        public string NavLabel { get; private init; } = string.Empty;
        public string NavSettings { get; private init; } = string.Empty;
        public string NavHistory { get; private init; } = string.Empty;
        public string LanguageLabel { get; private init; } = string.Empty;
        public string LanguageSystemFormat { get; private init; } = string.Empty;
        public string StatusDescription { get; private init; } = string.Empty;

        // Status banner: only while something is happening or has failed
        public string StatusUnavailableFormat { get; private init; } = string.Empty;
        public string StatusRecording { get; private init; } = string.Empty;
        public string StatusTranscribing { get; private init; } = string.Empty;
        public string StatusInserting { get; private init; } = string.Empty;
        public string SettingsSaveFailed { get; private init; } = string.Empty;

        // Settings
        public string SettingsTitle { get; private init; } = string.Empty;
        public string RecordingKey { get; private init; } = string.Empty;
        public string SpeechLabel { get; private init; } = string.Empty;
        public string SpeechAuto { get; private init; } = string.Empty;
        public string SpeechHint { get; private init; } = string.Empty;
        public string GroupCommon { get; private init; } = string.Empty;
        public string GroupFunction { get; private init; } = string.Empty;
        public string OptionCopilot { get; private init; } = string.Empty;
        public string OptionCapture { get; private init; } = string.Empty;
        public string OptionListening { get; private init; } = string.Empty;
        public string ProblemNeedModifierFormat { get; private init; } = string.Empty;
        public string ProblemShiftOnlyFormat { get; private init; } = string.Empty;
        public string ProblemEsc { get; private init; } = string.Empty;
        public string ProblemImeKey { get; private init; } = string.Empty;
        public string ProblemUnknown { get; private init; } = string.Empty;
        public string TakenKeepingFormat { get; private init; } = string.Empty;
        public string TakenFormat { get; private init; } = string.Empty;
        public string ModeLegend { get; private init; } = string.Empty;
        public string ModeTapOrHold { get; private init; } = string.Empty;
        public string ModeToggle { get; private init; } = string.Empty;
        public string MuteLabel { get; private init; } = string.Empty;
        public string MuteHint { get; private init; } = string.Empty;
        public string StartupCheck { get; private init; } = string.Empty;
        public string StartupOther { get; private init; } = string.Empty;
        public string StartupDisabled { get; private init; } = string.Empty;
        public string StartupCheckFailed { get; private init; } = string.Empty;
        public string StartupChangeFailed { get; private init; } = string.Empty;

        // How to use
        public string UsageTitle { get; private init; } = string.Empty;
        public string Step1 { get; private init; } = string.Empty;
        public string Step2Format { get; private init; } = string.Empty;
        public string Step3 { get; private init; } = string.Empty;

        // History
        public string HistoryTitle { get; private init; } = string.Empty;
        public string HistoryEmpty { get; private init; } = string.Empty;
        public string RecentResults { get; private init; } = string.Empty;
        public string SelectedResult { get; private init; } = string.Empty;
        public string Copy { get; private init; } = string.Empty;
        public string Copied { get; private init; } = string.Empty;
        public string CopyFailed { get; private init; } = string.Empty;
        public string ClearHistory { get; private init; } = string.Empty;
        public string NoteSeparator { get; private init; } = string.Empty;

        // Key names
        public string CopilotKey { get; private init; } = string.Empty;
        public string KeyUp { get; private init; } = string.Empty;
        public string KeyDown { get; private init; } = string.Empty;
        public string KeyLeft { get; private init; } = string.Empty;
        public string KeyRight { get; private init; } = string.Empty;

        private static MainWindowText? english;
        private static MainWindowText? japanese;

        /// <summary>The shared catalog's English and Japanese, with the source wording below where it has none.</summary>
        public static MainWindowText English => english ??= For(UiLanguage.English, EnglishSource);

        public static MainWindowText Japanese => japanese ??= For(UiLanguage.Japanese, JapaneseSource);

        private static readonly MainWindowText EnglishSource = new MainWindowText
        {
            IsJapanese = false,
            TitleSettings = "KoeType — Settings",
            TitleHistory = "KoeType — History",
            NavLabel = "Sections",
            NavSettings = "Settings",
            NavHistory = "History",
            LanguageLabel = "Display language",
            LanguageSystemFormat = "System language ({0})",
            StatusDescription = "Status",

            StatusUnavailableFormat = "Another app is using {0}. Choose another key.",
            StatusRecording = "Recording — press Esc to cancel.",
            StatusTranscribing = "Turning speech into text…",
            StatusInserting = "Inserting the text…",
            SettingsSaveFailed = "Couldn't save your settings. Changes apply until KoeType exits.",

            SettingsTitle = "Settings",
            RecordingKey = "Recording key",
            SpeechLabel = "Speech language",
            SpeechAuto = "Auto-detect",
            SpeechHint = "One language per recording",
            GroupCommon = "Common",
            GroupFunction = "Function keys",
            OptionCopilot = "Copilot key (default)",
            OptionCapture = "Press a key to set…",
            OptionListening = "Press a key…",
            ProblemNeedModifierFormat = "{0} alone can’t be used. Add Ctrl, Alt or Win.",
            ProblemShiftOnlyFormat = "Shift + {0} can’t be used. Add Ctrl, Alt or Win.",
            ProblemEsc = "Esc is for cancelling.",
            ProblemImeKey = "Input-method keys can’t be used.",
            ProblemUnknown = "That key can’t be used. Try another.",
            TakenKeepingFormat = "{0} is in use by another app. Keeping {1}.",
            TakenFormat = "{0} is in use by another app.",
            ModeLegend = "Recording mode",
            ModeTapOrHold = "Tap or hold to talk",
            ModeToggle = "Tap only",
            MuteLabel = "Mute other sounds while recording",
            MuteHint = "Sound returns to how it was when recording stops.",
            StartupCheck = "Start at sign-in",
            StartupOther = "A KoeType in another folder is registered. Turn this off and on again to switch to this one.",
            StartupDisabled = "Disabled in Task Manager. Turn this off and on again to enable it.",
            StartupCheckFailed = "Couldn't check the startup setting.",
            StartupChangeFailed = "Couldn't change the startup setting.",

            UsageTitle = "How to use",
            Step1 = "Click where you want to type",
            Step2Format = "Press {key} and speak",
            Step3 = "Press again to stop. If choices appear, confirm with Enter.",

            HistoryTitle = "History",
            HistoryEmpty = "No history yet",
            RecentResults = "History items",
            SelectedResult = "Selected text",
            Copy = "Copy",
            Copied = "Copied",
            CopyFailed = "Couldn't copy",
            ClearHistory = "Clear history",
            NoteSeparator = ": ",

            CopilotKey = "Copilot key",
            KeyUp = "Up arrow",
            KeyDown = "Down arrow",
            KeyLeft = "Left arrow",
            KeyRight = "Right arrow",
        };

        private static readonly MainWindowText JapaneseSource = new MainWindowText
        {
            Code = UiLanguage.Japanese,
            IsJapanese = true,
            TitleSettings = "KoeType — 設定",
            TitleHistory = "KoeType — 履歴",
            NavLabel = "セクション",
            NavSettings = "設定",
            NavHistory = "履歴",
            LanguageLabel = "表示言語",
            LanguageSystemFormat = "システム設定に従う（{0}）",
            StatusDescription = "状態",

            StatusUnavailableFormat = "{0} は他のアプリが使用中です。別のキーを指定してください。",
            StatusRecording = "録音中 — Esc でキャンセルできます。",
            StatusTranscribing = "文字にしています…",
            StatusInserting = "文字を入力しています…",
            SettingsSaveFailed = "設定を保存できませんでした。変更は KoeType を終了するまで有効です。",

            SettingsTitle = "設定",
            RecordingKey = "録音キー",
            SpeechLabel = "話す言語",
            SpeechAuto = "自動判別",
            SpeechHint = "1回の録音につき1言語",
            GroupCommon = "よく使うキー",
            GroupFunction = "ファンクションキー",
            OptionCopilot = "Copilot キー（既定）",
            OptionCapture = "キーを押して指定…",
            OptionListening = "キーを押してください…",
            ProblemNeedModifierFormat = "{0} には Ctrl・Alt・Win のどれかを足してください。",
            ProblemShiftOnlyFormat = "Shift + {0} には Ctrl・Alt・Win のどれかを足してください。",
            ProblemEsc = "Esc はキャンセル用です。",
            ProblemImeKey = "IME 切り替えのキーは使えません。",
            ProblemUnknown = "そのキーは使えません。別のキーを押してください。",
            TakenKeepingFormat = "{0} は他のアプリが使用中です。{1} のままです。",
            TakenFormat = "{0} は他のアプリが使用中です。",
            ModeLegend = "録音モード",
            ModeTapOrHold = "押す・押したまま話す",
            ModeToggle = "押すだけ",
            MuteLabel = "録音中はほかの音をミュート",
            MuteHint = "録音を止めると、元の状態に戻します。",
            StartupCheck = "サインイン時に自動起動",
            StartupOther = "別の場所の KoeType が登録されています。いったん外して付け直すと、この KoeType に切り替わります。",
            StartupDisabled = "タスクマネージャーで無効にされています。外して付け直すと有効になります。",
            StartupCheckFailed = "自動起動の設定を確認できませんでした。",
            StartupChangeFailed = "自動起動の設定を変更できませんでした。",

            UsageTitle = "使い方",
            Step1 = "入力したい場所をクリック",
            Step2Format = "{key} を押して話す",
            Step3 = "もう一度押して停止。候補が出たら Enter で確定",

            HistoryTitle = "履歴",
            HistoryEmpty = "履歴はまだありません",
            RecentResults = "履歴の一覧",
            SelectedResult = "選んだ文章",
            Copy = "コピー",
            Copied = "コピーしました",
            CopyFailed = "コピーできませんでした",
            ClearHistory = "履歴を消す",
            NoteSeparator = "：",

            CopilotKey = "Copilot キー",
            KeyUp = "上矢印",
            KeyDown = "下矢印",
            KeyLeft = "左矢印",
            KeyRight = "右矢印",
        };

        /// <summary>
        /// The strings for a language: each key from the catalog, the source wording where it has none or where a
        /// translation lost a placeholder (English for languages other than English and Japanese). The catalog's {key},
        /// {name} and {previous} become {0}/{1} here.
        /// </summary>
        private static MainWindowText For(string code, MainWindowText? source = null)
        {
            MainWindowText en = source ?? English;
            // English and Japanese have no desktop-only catalog entries; their source wording is expected there.
            string? Lookup(string key) => source != null ? LocaleCatalog.Get(code, key) : UiLanguage.Localized(code, key);
            string S(string key, string fallback) => Lookup(key) ?? fallback;
            string F(string key, string fallback, params string[] names)
            {
                string? text = Lookup(key);
                if (text == null)
                {
                    return fallback;
                }

                for (int i = 0; i < names.Length; i++)
                {
                    string placeholder = "{" + names[i] + "}";
                    if (!text.Contains(placeholder, System.StringComparison.Ordinal))
                    {
                        DesktopLog.Info("表示言語の訳に {" + names[i] + "} がない項目: " + code + " " + key);
                        return fallback;
                    }

                    text = text.Replace(placeholder, "{" + i.ToString(CultureInfo.InvariantCulture) + "}", System.StringComparison.Ordinal);
                }

                return text;
            }

            string step2 = S("step2", en.Step2Format);
            if (!step2.Contains("{key}", System.StringComparison.Ordinal))
            {
                step2 = en.Step2Format;
            }

            return new MainWindowText
            {
                Code = code,
                IsJapanese = code == UiLanguage.Japanese,
                TitleSettings = S("page.title", en.TitleSettings),
                TitleHistory = S("page.title.history", en.TitleHistory),
                NavLabel = S("nav.label", en.NavLabel),
                NavSettings = S("nav.settings", en.NavSettings),
                NavHistory = S("nav.history", en.NavHistory),
                LanguageLabel = S("lang.label", en.LanguageLabel),
                LanguageSystemFormat = F("lang.system", en.LanguageSystemFormat, "name"),
                StatusDescription = S("desktop.status.label", en.StatusDescription),

                StatusUnavailableFormat = F("desktop.status.unavailable", en.StatusUnavailableFormat, "key"),
                StatusRecording = S("desktop.status.recording", en.StatusRecording),
                StatusTranscribing = S("desktop.status.transcribing", en.StatusTranscribing),
                StatusInserting = S("desktop.status.inserting", en.StatusInserting),
                SettingsSaveFailed = S("desktop.settings.saveFailed", en.SettingsSaveFailed),

                SettingsTitle = S("settings.title", en.SettingsTitle),
                RecordingKey = S("settings.key", en.RecordingKey),
                SpeechLabel = S("speech.label", en.SpeechLabel),
                SpeechAuto = S("speech.auto", en.SpeechAuto),
                SpeechHint = S("speech.hint", en.SpeechHint),
                GroupCommon = S("opt.group.common", en.GroupCommon),
                GroupFunction = S("opt.group.function", en.GroupFunction),
                OptionCopilot = S("opt.copilot", en.OptionCopilot),
                OptionCapture = S("opt.capture", en.OptionCapture),
                OptionListening = S("opt.listening", en.OptionListening),
                ProblemNeedModifierFormat = F("problem.needMod", en.ProblemNeedModifierFormat, "key"),
                ProblemShiftOnlyFormat = F("problem.shiftOnly", en.ProblemShiftOnlyFormat, "key"),
                ProblemEsc = S("problem.esc", en.ProblemEsc),
                ProblemImeKey = S("problem.imeKey", en.ProblemImeKey),
                ProblemUnknown = S("problem.unknown", en.ProblemUnknown),
                TakenKeepingFormat = F("desktop.key.takenKeeping", en.TakenKeepingFormat, "key", "previous"),
                TakenFormat = F("desktop.key.taken", en.TakenFormat, "key"),
                ModeLegend = S("mode.legend", en.ModeLegend),
                ModeTapOrHold = S("mode.tapOrHold", en.ModeTapOrHold),
                ModeToggle = S("mode.toggle", en.ModeToggle),
                MuteLabel = S("mute.label", en.MuteLabel),
                MuteHint = S("mute.hint", en.MuteHint),
                StartupCheck = S("startup.check", en.StartupCheck),
                StartupOther = S("desktop.startup.other", en.StartupOther),
                StartupDisabled = S("desktop.startup.disabled", en.StartupDisabled),
                StartupCheckFailed = S("desktop.startup.checkFailed", en.StartupCheckFailed),
                StartupChangeFailed = S("desktop.startup.changeFailed", en.StartupChangeFailed),

                UsageTitle = S("usage.title", en.UsageTitle),
                Step1 = S("step1", en.Step1),
                Step2Format = step2,
                Step3 = S("step3", en.Step3),

                HistoryTitle = S("history.title", en.HistoryTitle),
                HistoryEmpty = S("history.empty", en.HistoryEmpty),
                RecentResults = S("desktop.history.list", en.RecentResults),
                SelectedResult = S("desktop.history.selected", en.SelectedResult),
                Copy = S("desktop.history.copy", en.Copy),
                Copied = S("desktop.history.copied", en.Copied),
                CopyFailed = S("desktop.history.copyFailed", en.CopyFailed),
                ClearHistory = S("desktop.history.clear", en.ClearHistory),
                NoteSeparator = S("desktop.history.noteSeparator", en.NoteSeparator),

                CopilotKey = S("copilotKey", en.CopilotKey),
                KeyUp = S("key.Up", en.KeyUp),
                KeyDown = S("key.Down", en.KeyDown),
                KeyLeft = S("key.Left", en.KeyLeft),
                KeyRight = S("key.Right", en.KeyRight),
            };
        }

        // Plain replacement, so braces in a translation never break the text.
        public string Format(string format, string value)
        {
            return format.Replace("{0}", value, System.StringComparison.Ordinal);
        }

        public string Format(string format, string first, string second)
        {
            return format.Replace("{0}", first, System.StringComparison.Ordinal).Replace("{1}", second, System.StringComparison.Ordinal);
        }

        /// <summary>A key on its own, as people read it ("Up arrow", "Space", "F9").</summary>
        public string KeyName(Keys key)
        {
            switch (key & Keys.KeyCode)
            {
                case Keys.Up: return KeyUp;
                case Keys.Down: return KeyDown;
                case Keys.Left: return KeyLeft;
                case Keys.Right: return KeyRight;
                default: return HotkeyGesture.FormatKey(key);
            }
        }

        /// <summary>"Ctrl + Alt + Space", or the Copilot key's name.</summary>
        public string Gesture(HotkeyGesture gesture)
        {
            if (gesture.IsCopilotKey)
            {
                return CopilotKey;
            }

            List<string> parts = ModifierNames(gesture.Modifiers);
            parts.Add(KeyName(gesture.Key));
            return string.Join(" + ", parts);
        }

        /// <summary>The modifiers held so far while a key is being pressed: "Ctrl + Alt + …".</summary>
        public string HeldModifiers(HotkeyModifiers modifiers)
        {
            List<string> parts = ModifierNames(modifiers);
            parts.Add("…");
            return string.Join(" + ", parts);
        }

        public string Step2Before => Step2Format.Substring(0, Step2Format.IndexOf("{key}", System.StringComparison.Ordinal));

        public string Step2After => Step2Format.Substring(Step2Format.IndexOf("{key}", System.StringComparison.Ordinal) + "{key}".Length);

        public static List<string> ModifierNames(HotkeyModifiers modifiers)
        {
            List<string> parts = new List<string>();
            if ((modifiers & HotkeyModifiers.Control) != 0) parts.Add("Ctrl");
            if ((modifiers & HotkeyModifiers.Alt) != 0) parts.Add("Alt");
            if ((modifiers & HotkeyModifiers.Shift) != 0) parts.Add("Shift");
            if ((modifiers & HotkeyModifiers.Win) != 0) parts.Add("Win");
            return parts;
        }
    }
}
