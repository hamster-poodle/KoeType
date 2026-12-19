using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>
    /// Settings (with a short "How to use") and History (memory only). Closing hides it; KoeType keeps running in the tray.
    /// Same layout and wording as preview/press-key. Every fixed string comes from MainWindowText and follows UiLanguage at once.
    /// </summary>
    internal sealed partial class MainWindow : Form
    {
        private enum Page
        {
            Settings,
            History,
        }

        // Logical widths (96 dpi) where the layout changes, as in press-key.css.
        private const int ColumnMax = 1040;
        private const int HistoryListMax = 230;
        private const int UsageWidth = 336;
        private const int GridGap = 20;
        private const int SideBySideMin = 760;
        private const int RowStackBelow = 460;
        private const int HeaderInlineMin = 640;


        private readonly DesktopSettings settings;
        private readonly HotkeyManager hotkeys;
        private readonly ResultHistory history;
        private readonly DictationController controller;
        private readonly Action saveSettings;

        private readonly List<Font> fonts = new List<Font>();
        private readonly Dictionary<string, Font> uiFonts = new Dictionary<string, Font>(StringComparer.Ordinal);
        private readonly Font transcriptFont;
        private string uiFontFamily;
        private Font bodyFont;
        private Font smallFont;
        private Font smallBoldFont;
        private Font strongFont;
        private Font rowTitleFont;
        private Font keyCapFont;
        private readonly Font brandFont;
        private readonly Font englishTitleFont;
        private readonly Font japaneseTitleFont;

        // Header and status
        private readonly RuledTable header;
        private readonly FlowLayoutPanel brand;
        private readonly PictureBox brandLogo;
        private readonly FlowLayoutPanel navStrip;
        private readonly NavButton navSettings;
        private readonly NavButton navHistory;
        private readonly FlowLayoutPanel languageBox;
        private readonly GlobeMark languageGlobe;
        private readonly ComboBox languageCombo;
        private readonly TableLayoutPanel bannerHost;
        private readonly Banner statusBanner;

        // Pages
        private readonly Panel settingsPage;
        private readonly Panel historyPage;
        private readonly TableLayoutPanel settingsColumn;

        // Settings
        private readonly Label settingsTitle;
        private readonly TableLayoutPanel settingsGrid;
        private readonly CardPanel prefsCard;
        private readonly RuledTable keyRow;
        private readonly Label keyTitle;
        private readonly RecordingKeyBox recordingKey;
        private readonly MessageLabel keyMessage;
        private readonly RuledTable speechRow;
        private readonly Label speechTitle;
        private readonly ComboBox speechCombo;
        private readonly Label speechHint;
        private readonly RuledTable modeRow;
        private readonly Label modeTitle;
        private readonly ChoiceButton tapHoldChoice;
        private readonly ChoiceButton toggleChoice;
        private readonly RuledTable muteRow;
        private readonly Label muteTitle;
        private readonly ToggleSwitch muteSwitch;
        private readonly Label muteHint;
        private readonly RuledTable startupRow;
        private readonly Label startupTitle;
        private readonly ToggleSwitch startupSwitch;
        private readonly Label startupNote;

        // How to use
        private readonly CardPanel usageCard;
        private readonly Label usageTitle;
        private readonly Label step1;
        private readonly FlowLayoutPanel step2;
        private readonly Label step2Before;
        private readonly KeyCapsPanel step2Keys;
        private readonly Label step2After;
        private readonly UsageMark usageMark;
        private readonly Label step3;

        // History
        private readonly Label historyTitle;
        private readonly TextBox historySearch;
        private readonly CardPanel historyCard;
        private readonly DashedLabel historyEmpty;
        private readonly Panel historyList;
        private readonly TableLayoutPanel historyRows;
        private RichTextBox? selectedRow;
        private readonly FlowLayoutPanel resultButtons;
        private readonly Button copyButton;
        private readonly Button clearButton;

        private readonly System.Windows.Forms.Timer copyFeedbackTimer;
        private readonly System.Windows.Forms.Timer releaseTimer;

        private MainWindowText text;
        private Page page = Page.Settings;
        private bool startupChangeFailed;
        private bool updating;
        private bool allowClose;
        private bool layoutWide = true;
        private bool rowsStacked;
        private bool headerInline = true;
        private bool layoutPending;

        // Recording-key list and key capture: the shortcut that was live before capture, the modifiers held so far,
        // the error under the list, and the accepted key that is still held (reserved, but muted until release).
        private List<string>? speechTags;
        private RecordingKeyItem? captureItem;
        private string keyItemsSignature = string.Empty;
        private bool keySelectionCommitted;
        private HotkeyGesture? keptBeforeCapture;
        private HotkeyModifiers heldModifiers;
        private HotkeyGesture? settling;

        private bool Capturing => recordingKey.CaptureMode != KeyCaptureMode.Idle;

        private bool Listening => recordingKey.CaptureMode == KeyCaptureMode.Listening;

        private bool AcceptedKeyIsDown => settling is HotkeyGesture held &&
            (NativeMethods.IsKeyDown(held.VirtualKey) || (held.IsCopilotKey && hotkeys.IsTriggerDown(held.VirtualKey)));

        public MainWindow(DesktopSettings settings, HotkeyManager hotkeys, ResultHistory history, DictationController controller, Action saveSettings, Icon icon)
        {
            this.settings = settings;
            this.hotkeys = hotkeys;
            this.history = history;
            this.controller = controller;
            this.saveSettings = saveSettings;
            text = MainWindowText.Current;

            SuspendLayout();
            Name = "KoeTypeMainWindow";
            Icon = icon;
            uiFontFamily = UiFonts.FamilyFor(text.Code);
            bodyFont = UiFont(10f, FontStyle.Regular);
            smallFont = UiFont(9f, FontStyle.Regular);
            smallBoldFont = UiFont(9f, FontStyle.Bold);
            strongFont = UiFont(10f, FontStyle.Bold);
            rowTitleFont = UiFont(10.5f, FontStyle.Bold);
            keyCapFont = UiFont(9f, FontStyle.Bold);
            // Recognised text keeps one font whatever the display language.
            transcriptFont = TrackFont(UiFonts.Create(10f));
            brandFont = TrackFont(DisplayFonts.Create(15f, FontStyle.Bold, false));
            englishTitleFont = TrackFont(DisplayFonts.Create(22f, FontStyle.Regular, false));
            japaneseTitleFont = TrackFont(DisplayFonts.Create(22f, FontStyle.Regular, true));
            Font = bodyFont;
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 600);
            MinimumSize = new Size(420, 460);
            BackColor = Palette.Paper;
            ForeColor = Palette.Ink;
            ShowInTaskbar = true;

            // ---- Top bar: name, Settings / History, display language ----
            header = new RuledTable
            {
                Name = "header",
                RuleBottom = true,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 2,
                Padding = new Padding(20, 8, 20, 8),
                Margin = new Padding(0),
                BackColor = Palette.Paper,
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            brand = Flow("brand");
            brand.Anchor = AnchorStyles.Left;
            brand.Margin = new Padding(0, 0, 24, 0);
            brandLogo = new PictureBox { Name = "brandLogo", Size = new Size(32, 32), Margin = new Padding(0, 4, 10, 4), AccessibleRole = AccessibleRole.None };
            brandLogo.Paint += PaintBrandLogo;
            Label brandName = new Label { Name = "brandName", Text = "KoeType", AutoSize = true, Font = brandFont, ForeColor = Palette.Ink, Margin = new Padding(0, 7, 0, 0), UseMnemonic = false };
            brand.Controls.Add(brandLogo);
            brand.Controls.Add(brandName);

            navStrip = Flow("navStrip");
            navStrip.Anchor = AnchorStyles.Left;
            navStrip.AccessibleRole = AccessibleRole.PageTabList;
            Font navFont = UiFont(10f, FontStyle.Bold);
            navSettings = new NavButton { Name = "navSettings", Font = navFont };
            navHistory = new NavButton { Name = "navHistory", Font = navFont };
            navSettings.Click += (_, _) => ShowPage(Page.Settings, navSettings);
            navHistory.Click += (_, _) => ShowPage(Page.History, navHistory);
            navStrip.Controls.Add(navSettings);
            navStrip.Controls.Add(navHistory);

            languageBox = Flow("languageBox");
            languageBox.Anchor = AnchorStyles.Right;
            languageBox.Margin = new Padding(16, 0, 0, 0);
            // A drawn globe instead of a caption, at every width; it opens the list. The list keeps the accessible name.
            languageGlobe = new GlobeMark { Name = "languageGlobe", Margin = new Padding(0, 3, 4, 3) };
            languageCombo = new ComboBox { Name = "languageCombo", DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, Margin = new Padding(0, 3, 0, 3), FlatStyle = FlatStyle.System };
            languageCombo.SelectedIndexChanged += (_, _) => OnLanguageChosen();
            languageGlobe.Click += (_, _) =>
            {
                languageCombo.Focus();
                languageCombo.DroppedDown = true;
            };
            languageBox.Controls.Add(languageGlobe);
            languageBox.Controls.Add(languageCombo);

            header.Controls.Add(brand, 0, 0);
            header.Controls.Add(navStrip, 1, 0);
            header.Controls.Add(languageBox, 2, 0);

            // ---- Status: only while something is happening or has failed ----
            bannerHost = Column("bannerHost");
            bannerHost.Dock = DockStyle.Fill;
            bannerHost.Padding = new Padding(24, 12, 24, 0);
            bannerHost.BackColor = Palette.Paper;
            bannerHost.Visible = false;
            statusBanner = new Banner { Name = "statusBanner", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Padding = new Padding(16, 9, 12, 9), Margin = new Padding(0), Font = bodyFont, UseMnemonic = false };
            AddRow(bannerHost, statusBanner);

            // ---- Pages ----
            Panel content = new Panel { Name = "content", Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Palette.Paper };
            TableLayoutPanel historyColumn;
            settingsPage = PageHost("settingsPage", out settingsColumn);
            historyPage = PageHost("historyPage", out historyColumn);

            // Settings: the settings and the short usage beside them (below them when narrow)
            settingsTitle = PageTitle("settingsTitle");
            AddRow(settingsColumn, settingsTitle);
            settingsGrid = new TableLayoutPanel
            {
                Name = "settingsGrid",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 2,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
            settingsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            settingsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UsageWidth));
            settingsGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            settingsGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            AddRow(settingsColumn, settingsGrid);

            prefsCard = Card("prefsCard");
            prefsCard.Padding = new Padding(24, 4, 24, 4);

            // Recording key: one list with the default, presets, F1–F24 and "press a key to set"
            keyRow = SettingRow("keyRow", false);
            keyTitle = RowTitle("keyTitle");
            recordingKey = new RecordingKeyBox
            {
                Name = "recordingKey",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0),
                Font = strongFont,
                CaptionFont = smallBoldFont,
                SurfaceColor = Palette.SheetBright,
                InkColor = Palette.Ink,
                MutedColor = Palette.InkFaint,
                RuleColor = Palette.Rule,
                FrameColor = Palette.RuleStrong,
                AccentColor = Palette.Accent,
                AccentWashColor = Palette.AccentWash,
                BackColor = Palette.SheetBright,
                ForeColor = Palette.Ink,
                TabIndex = 0,
                // Key names read left to right in every language, as in the preview.
                RightToLeft = RightToLeft.No,
            };
            recordingKey.DropDown += (_, _) =>
            {
                keySelectionCommitted = false;
                CancelCapture(null);
            };
            recordingKey.SelectionChangeCommitted += (_, _) =>
            {
                keySelectionCommitted = true;
                if (!recordingKey.DroppedDown)
                {
                    CommitKeySelectionLater();
                }
            };
            recordingKey.DropDownClosed += (_, _) => CommitKeySelectionLater();
            recordingKey.GestureEntered += (_, gesture) => OnGestureCaptured(gesture);
            recordingKey.ModifiersHeld += (_, modifiers) => OnModifiersHeld(modifiers);
            recordingKey.ProblemKey += (_, problem) => SetKeyError(() => problem == KeyCaptureProblem.Esc ? text.ProblemEsc : text.ProblemImeKey);
            recordingKey.KeyReleased += (_, key) => OnCaptureKeyReleased(key);
            recordingKey.CaptureCancelled += (_, _) => CancelCapture(null);
            recordingKey.TabOut += (_, forward) => CancelCapture(forward);
            recordingKey.ListKeyOut += (_, _) => CancelCapture(null);
            recordingKey.Leave += (_, _) => CancelCapture(null);
            keyMessage = new MessageLabel { Name = "keyMessage", Anchor = AnchorStyles.Left | AnchorStyles.Right, Font = bodyFont, Margin = new Padding(0, 10, 0, 0), Visible = false };
            TableLayoutPanel keyControl = Column("keyControl");
            keyControl.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            AddRow(keyControl, recordingKey);
            AddRow(keyControl, keyMessage);

            // Layouts size a list's row from its font; the closed list is as tall as its item height.
            recordingKey.SizeChanged += (_, _) =>
            {
                if (keyControl.RowStyles[0].SizeType != SizeType.Absolute || (int)keyControl.RowStyles[0].Height != recordingKey.Height)
                {
                    keyControl.RowStyles[0] = new RowStyle(SizeType.Absolute, recordingKey.Height);
                }
            };
            keyRow.Controls.Add(keyTitle, 0, 0);
            keyRow.Controls.Add(keyControl, 1, 0);
            AddRow(prefsCard, keyRow);

            // Speech language: detected for each recording (the default), or one language for every recording
            speechRow = SettingRow("speechRow", true);
            speechTitle = RowTitle("speechTitle");
            speechCombo = new ComboBox
            {
                Name = "speechCombo",
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.System,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0),
                MaxDropDownItems = 14,
                Font = bodyFont,
            };
            speechCombo.SelectedIndexChanged += (_, _) => OnSpeechLanguageChosen();
            speechHint = Wrap("speechHint", smallFont, Palette.InkFaint);
            speechHint.Margin = new Padding(0, 6, 0, 0);
            TableLayoutPanel speechControl = Column("speechControl");
            speechControl.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            AddRow(speechControl, speechCombo);
            AddRow(speechControl, speechHint);
            speechRow.Controls.Add(speechTitle, 0, 0);
            speechRow.Controls.Add(speechControl, 1, 0);
            AddRow(prefsCard, speechRow);

            // Recording mode
            modeRow = SettingRow("modeRow", true);
            modeTitle = RowTitle("modeTitle");
            tapHoldChoice = new ChoiceButton { Name = "tapHoldChoice", Font = strongFont, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 8) };
            toggleChoice = new ChoiceButton { Name = "toggleChoice", Font = strongFont, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0) };
            tapHoldChoice.CheckedChanged += (_, _) => OnModeChanged();
            toggleChoice.CheckedChanged += (_, _) => OnModeChanged();
            TableLayoutPanel choices = Column("modeChoices");
            choices.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            choices.AccessibleRole = AccessibleRole.Grouping;
            AddRow(choices, tapHoldChoice);
            AddRow(choices, toggleChoice);
            modeRow.Controls.Add(modeTitle, 0, 0);
            modeRow.Controls.Add(choices, 1, 0);
            AddRow(prefsCard, modeRow);

            // Mute other sounds while recording: a switch beside its name, like start at sign-in
            muteRow = SettingRow("muteRow", true);
            muteRow.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, 100f);
            muteRow.ColumnStyles[1] = new ColumnStyle(SizeType.AutoSize);
            muteTitle = RowTitle("muteTitle");
            muteTitle.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            muteTitle.Cursor = Cursors.Hand;
            muteTitle.Click += (_, _) =>
            {
                muteSwitch!.Focus();
                muteSwitch.Checked = !muteSwitch.Checked;
            };
            muteSwitch = new ToggleSwitch { Name = "muteSwitch", Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 0, 0) };
            muteSwitch.CheckedChanged += (_, _) => OnMuteChanged();
            muteHint = Wrap("muteHint", smallFont, Palette.InkFaint);
            muteHint.Margin = new Padding(0, 6, 0, 0);
            muteRow.Controls.Add(muteTitle, 0, 0);
            muteRow.Controls.Add(muteSwitch, 1, 0);
            muteRow.Controls.Add(muteHint, 0, 1);
            muteRow.SetColumnSpan(muteHint, 2);
            AddRow(prefsCard, muteRow);

            // Start at sign-in: a switch on the same line as its name, at every width
            startupRow = SettingRow("startupRow", true);
            startupRow.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, 100f);
            startupRow.ColumnStyles[1] = new ColumnStyle(SizeType.AutoSize);
            startupTitle = RowTitle("startupTitle");
            startupTitle.Anchor = AnchorStyles.Left;
            startupTitle.Cursor = Cursors.Hand;
            startupTitle.Click += (_, _) =>
            {
                startupSwitch!.Focus();
                startupSwitch.Checked = !startupSwitch.Checked;
            };
            startupSwitch = new ToggleSwitch { Name = "startupSwitch", Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 0, 0) };
            startupSwitch.CheckedChanged += (_, _) => OnStartupChanged();
            startupNote = Wrap("startupNote", smallFont, Palette.Accent);
            startupNote.Margin = new Padding(0, 6, 0, 0);
            startupNote.Visible = false;
            startupRow.Controls.Add(startupTitle, 0, 0);
            startupRow.Controls.Add(startupSwitch, 1, 0);
            startupRow.Controls.Add(startupNote, 0, 1);
            startupRow.SetColumnSpan(startupNote, 2);
            AddRow(prefsCard, startupRow);

            // How to use: three short steps with the current key and the recording mark
            usageCard = Card("usageCard");
            usageCard.Padding = new Padding(20, 20, 20, 22);
            usageTitle = new Label { Name = "usageTitle", AutoSize = true, Font = rowTitleFont, ForeColor = Palette.Ink, Margin = new Padding(0, 0, 0, 12), UseMnemonic = false };
            AddRow(usageCard, usageTitle);
            TableLayoutPanel steps = new TableLayoutPanel
            {
                Name = "usageSteps",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Margin = new Padding(0),
                AccessibleRole = AccessibleRole.List,
            };
            steps.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            step1 = Wrap("step1", strongFont, Palette.Ink);
            step2Before = new Label { Name = "step2Before", AutoSize = true, Font = strongFont, ForeColor = Palette.Ink, Margin = new Padding(0, 5, 4, 0), UseMnemonic = false };
            step2Keys = new KeyCapsPanel { Name = "step2Keys", KeyFont = keyCapFont, Margin = new Padding(0, 0, 4, 0) };
            step2After = new Label { Name = "step2After", AutoSize = true, Font = strongFont, ForeColor = Palette.Ink, Margin = new Padding(0, 5, 8, 0), UseMnemonic = false };
            usageMark = new UsageMark { Name = "usageMark", Margin = new Padding(0, 1, 0, 0) };
            step2 = Flow("step2");
            step2.WrapContents = true;
            step2.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            step2.AccessibleRole = AccessibleRole.StaticText;
            step2.Controls.AddRange(new Control[] { step2Before, step2Keys, step2After, usageMark });
            step3 = Wrap("step3", strongFont, Palette.Ink);
            AddStep(steps, 0, step1);
            AddStep(steps, 1, step2);
            AddStep(steps, 2, step3);
            AddRow(usageCard, steps);

            settingsGrid.Controls.Add(prefsCard, 0, 0);
            settingsGrid.Controls.Add(usageCard, 1, 0);

            // History: one selectable transcript per result.
            historyTitle = PageTitle("historyTitle");
            AddRow(historyColumn, historyTitle);
            historyCard = Card("historyCard");
            historyCard.Padding = new Padding(20, 20, 20, 20);
            historySearch = new TextBox
            {
                Name = "historySearch", Font = bodyFont, Visible = false,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 10),
            };
            historySearch.TextChanged += (_, _) =>
            {
                historySearch.Modified = false;
                FilterHistory(selectFirst: true);
            };
            AddRow(historyCard, historySearch);
            historyEmpty = new DashedLabel { Name = "historyEmpty", Anchor = AnchorStyles.Left | AnchorStyles.Right, Font = bodyFont, ForeColor = Palette.InkFaint, Margin = new Padding(0) };
            AddRow(historyCard, historyEmpty);
            historyList = new HistoryScroller
            {
                Name = "historyList", AutoScroll = true, Height = 230,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0),
            };
            historyRows = Column("historyRows");
            historyRows.Dock = DockStyle.Top;
            historyRows.SizeChanged += (_, _) => FitHistoryList();
            historyList.Controls.Add(historyRows);
            AddRow(historyCard, historyList);
            copyButton = MakeButton("copyButton", true);
            copyButton.Click += (_, _) => CopyResult();
            clearButton = MakeButton("clearButton", false);
            clearButton.Click += (_, _) => history.Clear();
            resultButtons = new WrapFlow { Name = "resultButtons", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0) };
            resultButtons.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            resultButtons.Margin = new Padding(0, 6, 0, 0);
            resultButtons.Controls.Add(copyButton);
            resultButtons.Controls.Add(clearButton);
            AddRow(historyCard, resultButtons);
            AddRow(historyColumn, historyCard);
            BuildCorrectionControls(historyColumn);

            content.Controls.Add(settingsPage);
            content.Controls.Add(historyPage);

            // Measure the complete header before allocating the page, including its second row on small windows.
            TableLayoutPanel windowLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
            windowLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            windowLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            windowLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            windowLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            windowLayout.Controls.Add(header, 0, 0);
            windowLayout.Controls.Add(bannerHost, 0, 1);
            windowLayout.Controls.Add(content, 0, 2);
            Controls.Add(windowLayout);
            header.TabIndex = 0;
            bannerHost.TabIndex = 1;
            content.TabIndex = 2;
            brand.TabIndex = 0;
            navStrip.TabIndex = 1;
            languageBox.TabIndex = 2;
            keyRow.TabIndex = 0;
            speechRow.TabIndex = 1;
            modeRow.TabIndex = 2;
            muteRow.TabIndex = 3;
            startupRow.TabIndex = 4;
            prefsCard.TabIndex = 0;
            usageCard.TabIndex = 1;

            copyFeedbackTimer = new System.Windows.Forms.Timer { Interval = 1600 };
            copyFeedbackTimer.Tick += (_, _) =>
            {
                copyFeedbackTimer.Stop();
                copyButton.Text = text.Copy;
            };

            // Key-up normally reaches the list. If it goes elsewhere, enable the shortcut once the key is up.
            releaseTimer = new System.Windows.Forms.Timer { Interval = 750 };
            releaseTimer.Tick += (_, _) =>
            {
                if (settling.HasValue && !AcceptedKeyIsDown)
                {
                    FinishCapture();
                }
            };

            history.Changed += OnHistoryChanged;
            controller.StateChanged += OnControllerStateChanged;
            hotkeys.RegistrationChanged += OnRegistrationChanged;
            hotkeys.CaptureCopilotPressed += OnCaptureCopilotPressed;
            hotkeys.CaptureCopilotReleased += OnCaptureCopilotReleased;
            UiLanguage.Changed += OnUiLanguageChanged;
            settingsPage.Resize += QueueResponsiveLayout;
            Resize += QueueResponsiveLayout;

            ApplyTexts();
            ShowPage(Page.Settings, null);
            RefreshAll();
            ResumeLayout(false);
            PerformLayout();
            ApplyResponsiveLayout();
        }

        public void ShowFront()
        {
            if (!hotkeys.IsRegistered)
            {
                hotkeys.RetryRegistration();
            }

            bool wasVisible = Visible;
            RefreshAll();
            if (!wasVisible)
            {
                ShowPage(Page.Settings, null);
                Show();
            }

            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }

            Activate();
            NativeMethods.SetForegroundWindow(Handle);
        }

        public void CloseForExit()
        {
            allowClose = true;
            Close();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle area = Screen.FromControl(this).WorkingArea;
            if (Width > area.Width || Height > area.Height)
            {
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Location = new Point(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2));
            }

            SizeLanguageList();
            ApplyResponsiveLayout();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            FinishCapture();
            base.OnFormClosing(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                CancelCapture(null);
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            CancelCapture(null);
            base.OnDeactivate(e);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyResponsiveLayout();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!Capturing && keyData == (Keys.Control | Keys.F) && correctingResult == null && !editingGroup)
            {
                if (page != Page.History) ShowPage(Page.History, null);
                historySearch.Visible = true;
                historySearch.Focus();
                historySearch.SelectAll();
                return true;
            }
            if (historySearch.Focused && keyData is Keys.Down or Keys.Up or Keys.Enter)
            {
                if (keyData == Keys.Enter) selectedRow?.Focus();
                else MoveSearchResult(keyData == Keys.Down ? 1 : -1);
                return true;
            }
            if (!Capturing && (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab) ||
                keyData == (Keys.Control | Keys.Next) || keyData == (Keys.Control | Keys.Prior)))
            {
                Page next = page == Page.Settings ? Page.History : Page.Settings;
                ShowPage(next, navSettings.Focused || navHistory.Focused ? (next == Page.Settings ? navSettings : navHistory) : null);
                return true;
            }

            // Esc closes the window (it keeps running in the tray), unless an open list, a key capture, a correction or a
            // group being edited takes it.
            if (keyData == Keys.Escape && !Capturing && !(ActiveControl is ComboBox { DroppedDown: true }))
            {
                if (CloseOpenEditing()) return true;
                if (historySearch.Visible && correctingResult == null && !editingGroup)
                {
                    historySearch.Clear();
                    historySearch.ClearUndo();
                    historySearch.Visible = false;
                    if (selectedRow != null) selectedRow.Focus();
                    else navHistory.Focus();
                    return true;
                }
                Hide();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                FinishCapture();
                history.Changed -= OnHistoryChanged;
                controller.StateChanged -= OnControllerStateChanged;
                hotkeys.RegistrationChanged -= OnRegistrationChanged;
                hotkeys.CaptureCopilotPressed -= OnCaptureCopilotPressed;
                hotkeys.CaptureCopilotReleased -= OnCaptureCopilotReleased;
                UiLanguage.Changed -= OnUiLanguageChanged;
                copyFeedbackTimer.Dispose();
                releaseTimer.Dispose();
            }

            base.Dispose(disposing);
            if (disposing)
            {
                foreach (Font font in fonts)
                {
                    font.Dispose();
                }

                fonts.Clear();
            }
        }

        // ------------------------------------------------------------------ layout helpers

        private Font TrackFont(Font font)
        {
            fonts.Add(font);
            return font;
        }

        /// <summary>The UI font of that size and style in the display language's family, created once per window.</summary>
        private Font UiFont(float points, FontStyle style)
        {
            string key = uiFontFamily + "|" + points.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (int)style;
            if (!uiFonts.TryGetValue(key, out Font? font))
            {
                font = TrackFont(new Font(uiFontFamily, points, style, GraphicsUnit.Point));
                uiFonts[key] = font;
            }

            return font;
        }

        /// <summary>
        /// Moves every UI font to the family of the display language (Hangul, Chinese, Thai, Arabic, … each have their own).
        /// Recognised text keeps its font. Earlier fonts stay alive until the window is disposed, so nothing paints with a disposed font.
        /// </summary>
        private void ApplyFontFamily()
        {
            string family = UiFonts.FamilyFor(text.Code);
            if (family == uiFontFamily)
            {
                return;
            }

            HashSet<Font> ours = new HashSet<Font>(uiFonts.Values);
            uiFontFamily = family;
            Font Refont(Font font) => ours.Contains(font) ? UiFont(font.SizeInPoints, font.Style) : font;

            bodyFont = Refont(bodyFont);
            smallFont = Refont(smallFont);
            smallBoldFont = Refont(smallBoldFont);
            strongFont = Refont(strongFont);
            rowTitleFont = Refont(rowTitleFont);
            keyCapFont = Refont(keyCapFont);
            recordingKey.CaptionFont = smallBoldFont;
            step2Keys.KeyFont = keyCapFont;

            void Walk(Control control)
            {
                if (ours.Contains(control.Font))
                {
                    control.Font = Refont(control.Font);
                }

                foreach (Control child in control.Controls)
                {
                    Walk(child);
                }
            }

            Walk(this);
        }

        // The 32-unit brand mark in preview/assets/icon.svg, drawn at the monitor's native scale.
        private static void PaintBrandLogo(object? sender, PaintEventArgs e)
        {
            if (sender is not Control box) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(box.ClientSize.Width / 32f, box.ClientSize.Height / 32f);
            using SolidBrush ink = new SolidBrush(Palette.Ink);
            using SolidBrush paper = new SolidBrush(Palette.Sheet);
            using SolidBrush lamp = new SolidBrush(Palette.Accent);
            using GraphicsPath outer = Rounded(new RectangleF(2, 3, 28, 26), 7);
            using GraphicsPath inner = Rounded(new RectangleF(4.5f, 5, 23, 19.5f), 5);
            using GraphicsPath mic = Rounded(new RectangleF(13, 8.5f, 6, 9), 3);
            using Pen stand = new Pen(Palette.Ink, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.FillPath(ink, outer);
            g.FillPath(paper, inner);
            g.FillPath(ink, mic);
            g.DrawArc(stand, 10.5f, 9, 11, 11, 0, 180);
            g.DrawLine(stand, 16, 20, 16, 22.2f);
            g.FillEllipse(lamp, 21.3f, 7.3f, 4.4f, 4.4f);
        }

        private static void AddRow(TableLayoutPanel table, Control control)
        {
            table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(control, 0, table.RowCount - 1);
        }

        private void AddStep(TableLayoutPanel steps, int index, Control body)
        {
            steps.RowCount = index + 1;
            steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            StepNumber number = new StepNumber { Number = index + 1, Font = smallBoldFont, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, 0, 12, index == 2 ? 0 : 14) };
            body.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            body.Margin = new Padding(0, body is FlowLayoutPanel ? 0 : 4, 0, index == 2 ? 0 : 14);
            steps.Controls.Add(number, 0, index);
            steps.Controls.Add(body, 1, index);
        }

        private static TableLayoutPanel Column(string name)
        {
            TableLayoutPanel table = new TableLayoutPanel
            {
                Name = name,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 0,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            return table;
        }

        private static FlowLayoutPanel Flow(string name)
        {
            return new FlowLayoutPanel
            {
                Name = name,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
        }

        private Panel PageHost(string name, out TableLayoutPanel column)
        {
            Panel host = new Panel { Name = name, Dock = DockStyle.Fill, AutoScroll = true, BackColor = Palette.Paper, Visible = false };
            TableLayoutPanel inner = Column(name + "Column");
            inner.Dock = DockStyle.Top;
            inner.Padding = new Padding(24, 20, 24, 28);
            host.Controls.Add(inner);
            host.Resize += (_, _) => CenterColumn(host, inner);
            column = inner;
            return host;
        }

        private void CenterColumn(Panel host, TableLayoutPanel column)
        {
            int max = Scale(ColumnMax);
            int min = Scale(24);
            int side = Math.Max(min, (host.ClientSize.Width - max) / 2);
            if (column.Padding.Left != side)
            {
                column.Padding = new Padding(side, column.Padding.Top, side, column.Padding.Bottom);
            }
        }

        private static CardPanel Card(string name)
        {
            CardPanel card = new CardPanel
            {
                Name = name,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Margin = new Padding(0),
                BackColor = Palette.Sheet,
            };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            return card;
        }

        private static RuledTable SettingRow(string name, bool ruleTop)
        {
            RuledTable row = new RuledTable
            {
                Name = name,
                RuleTop = ruleTop,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 2,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Margin = new Padding(0),
                Padding = new Padding(0, 20, 0, 20),
                BackColor = Palette.Sheet,
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return row;
        }

        private Label RowTitle(string name)
        {
            return new Label { Name = name, AutoSize = true, Font = rowTitleFont, ForeColor = Palette.Ink, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, 9, 16, 0), UseMnemonic = false };
        }

        private Label PageTitle(string name)
        {
            return new Label { Name = name, AutoSize = true, ForeColor = Palette.Ink, Margin = new Padding(0, 4, 0, 18), UseMnemonic = false };
        }

        private static Label Wrap(string name, Font font, Color color)
        {
            return new Label
            {
                Name = name,
                AutoSize = true,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 2, 0, 4),
                Font = font,
                ForeColor = color,
                UseMnemonic = false,
            };
        }

        private static Button MakeButton(string name, bool primary)
        {
            return new InkButton(primary)
            {
                Name = name,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(96, 36),
                Padding = new Padding(12, 2, 12, 2),
                Margin = new Padding(0, 4, 8, 4),
                FlatStyle = FlatStyle.Flat,
                UseMnemonic = false,
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand,
            };
        }

        private int Scale(int logical) => (int)Math.Round(logical * DeviceDpi / 96f);

        private void QueueResponsiveLayout(object? sender, EventArgs e)
        {
            if (!IsHandleCreated || IsDisposed || Disposing || layoutPending) return;
            layoutPending = true;
            // A page resize can arrive halfway through measuring the parent table. Change rows after that pass.
            BeginInvoke(new Action(() =>
            {
                layoutPending = false;
                if (!IsDisposed && !Disposing) ApplyResponsiveLayout();
            }));
        }

        /// <summary>Side by side or stacked, as press-key.css does at its breakpoints.</summary>
        private void ApplyResponsiveLayout()
        {
            if (IsDisposed || settingsGrid == null)
            {
                return;
            }

            float scale = DeviceDpi / 96f;
            int clientLogical = (int)(ClientSize.Width / scale);
            int pageWidth = settingsPage.Parent?.ClientSize.Width ?? ClientSize.Width;
            if (settingsPage.VerticalScroll.Visible)
            {
                pageWidth -= SystemInformation.VerticalScrollBarWidth;
            }

            int columnLogical = Math.Min(ColumnMax, (int)(pageWidth / scale)) - 48;

            bool inline = clientLogical >= HeaderInlineMin;
            if (inline != headerInline)
            {
                headerInline = inline;
                header.SuspendLayout();
                if (inline)
                {
                    header.SetColumnSpan(navStrip, 1);
                    header.SetCellPosition(navStrip, new TableLayoutPanelCellPosition(1, 0));
                    navStrip.Margin = new Padding(0);
                }
                else
                {
                    header.SetCellPosition(navStrip, new TableLayoutPanelCellPosition(0, 1));
                    header.SetColumnSpan(navStrip, 3);
                    navStrip.Margin = new Padding(0, 6, 0, 0);
                }

                header.ResumeLayout(true);
            }

            SizeLanguageList();

            int topRow = Math.Max(brand.PreferredSize.Height + brand.Margin.Vertical,
                languageBox.PreferredSize.Height + languageBox.Margin.Vertical);
            int navHeight = navStrip.PreferredSize.Height + navStrip.Margin.Vertical;
            int headerHeight = header.Padding.Vertical + (inline ? Math.Max(topRow, navHeight) : topRow + navHeight);
            if (header.MinimumSize.Height != headerHeight)
            {
                header.MinimumSize = new Size(0, headerHeight);
            }

            bool wide = columnLogical >= SideBySideMin;
            if (wide != layoutWide || settingsGrid.ColumnStyles[1].Width != (wide ? Scale(UsageWidth) : 0))
            {
                layoutWide = wide;
                settingsGrid.SuspendLayout();
                if (wide)
                {
                    settingsGrid.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, Scale(UsageWidth));
                    settingsGrid.SetCellPosition(usageCard, new TableLayoutPanelCellPosition(1, 0));
                    prefsCard.Margin = new Padding(0, 0, Scale(GridGap), 0);
                    usageCard.Margin = new Padding(0);
                }
                else
                {
                    settingsGrid.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, 0);
                    settingsGrid.SetCellPosition(usageCard, new TableLayoutPanelCellPosition(0, 1));
                    prefsCard.Margin = new Padding(0);
                    usageCard.Margin = new Padding(0, Scale(GridGap), 0, 0);
                }

                settingsGrid.ResumeLayout(true);
            }

            int prefsLogical = wide ? columnLogical - UsageWidth - GridGap : columnLogical;
            bool stacked = prefsLogical < RowStackBelow;
            if (stacked != rowsStacked || keyRow.ColumnStyles[0].Width != (stacked ? 0 : Scale(184)))
            {
                rowsStacked = stacked;
                foreach (RuledTable row in new[] { keyRow, speechRow, modeRow })
                {
                    row.SuspendLayout();
                    Control body = row.Controls[1];
                    if (stacked)
                    {
                        row.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, 100f);
                        row.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, 0);
                        row.SetCellPosition(body, new TableLayoutPanelCellPosition(0, 1));
                        body.Margin = new Padding(0, Scale(10), 0, 0);
                    }
                    else
                    {
                        row.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, Scale(184));
                        row.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100f);
                        row.SetCellPosition(body, new TableLayoutPanelCellPosition(1, 0));
                        body.Margin = new Padding(0);
                    }

                    row.ResumeLayout(true);
                }
            }
        }

        private void ShowPage(Page target, Control? focus)
        {
            CancelCapture(null);
            page = target;
            if (page == Page.History) ReloadWords();
            settingsPage.Visible = target == Page.Settings;
            historyPage.Visible = target == Page.History;
            navSettings.Selected = target == Page.Settings;
            navHistory.Selected = target == Page.History;
            Text = target == Page.History ? text.TitleHistory : text.TitleSettings;
            Panel shown = target == Page.History ? historyPage : settingsPage;
            shown.AutoScrollPosition = new Point(0, 0);
            RefreshStatus();
            if (focus != null && focus.CanSelect)
            {
                focus.Select();
            }

            ApplyResponsiveLayout();
        }

        // ------------------------------------------------------------------ language

        private void ApplyTexts()
        {
            text = MainWindowText.Current;
            updating = true;
            try
            {
                ApplyFontFamily();
                RightToLeft direction = UiLanguage.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
                if (RightToLeft != direction)
                {
                    RightToLeft = direction;
                }

                Text = page == Page.History ? text.TitleHistory : text.TitleSettings;
                Font titleFont = text.IsJapanese ? japaneseTitleFont : UiFonts.HasLatinTitles(text.Code) ? englishTitleFont : UiFont(22f, FontStyle.Regular);
                settingsTitle.Font = titleFont;
                historyTitle.Font = titleFont;

                // Each language by its own name, as in the preview; "Auto" names the language Windows shows.
                languageGlobe.AccessibleName = text.LanguageLabel;
                languageCombo.AccessibleName = text.LanguageLabel;
                languageCombo.Items.Clear();
                string systemName = LocaleCatalog.Endonym(UiLanguage.SystemCode);
                languageCombo.Items.Add(new LanguageChoice(UiLanguage.SystemPreference, text.Format(text.LanguageSystemFormat, systemName)));
                foreach (string code in SpeechLanguageChoice.SupportedTags)
                {
                    languageCombo.Items.Add(new LanguageChoice(code, SpeechLanguageChoice.Endonym(code)));
                }

                string preference = UiLanguage.Normalize(settings.UiLanguage);
                int selected = 0;
                for (int i = 0; i < languageCombo.Items.Count; i++)
                {
                    if (languageCombo.Items[i] is LanguageChoice choice && choice.Value == preference)
                    {
                        selected = i;
                    }
                }

                languageCombo.SelectedIndex = selected;
                SizeLanguageList();

                navStrip.AccessibleName = text.NavLabel;
                navSettings.Text = text.NavSettings;
                navHistory.Text = text.NavHistory;
                statusBanner.AccessibleDescription = text.StatusDescription;

                settingsTitle.Text = text.SettingsTitle;
                keyTitle.Text = text.RecordingKey;
                recordingKey.AccessibleName = text.RecordingKey;
                speechTitle.Text = text.SpeechLabel;
                speechCombo.AccessibleName = text.SpeechLabel;
                speechHint.Text = text.SpeechHint;
                FillSpeechList();
                modeTitle.Text = text.ModeLegend;
                tapHoldChoice.Parent!.AccessibleName = text.ModeLegend;
                tapHoldChoice.Text = text.ModeTapOrHold;
                toggleChoice.Text = text.ModeToggle;
                muteTitle.Text = text.MuteLabel;
                muteSwitch.AccessibleName = text.MuteLabel;
                muteSwitch.AccessibleDescription = text.MuteHint;
                muteHint.Text = text.MuteHint;
                startupTitle.Text = text.StartupCheck;
                startupSwitch.AccessibleName = text.StartupCheck;

                usageTitle.Text = text.UsageTitle;
                usageCard.AccessibleName = text.UsageTitle;
                step1.Text = text.Step1;
                step3.Text = text.Step3;

                historyTitle.Text = text.HistoryTitle;
                historySearch.AccessibleName = text.HistoryTitle + " (Ctrl+F)";
                historySearch.PlaceholderText = "⌕  " + text.HistoryTitle + "   Ctrl+F";
                historyEmpty.Text = text.HistoryEmpty;
                historyList.AccessibleName = text.RecentResults;
                copyButton.Text = text.Copy;
                clearButton.Text = text.ClearHistory;
                ApplyCorrectionTexts();
            }
            finally
            {
                updating = false;
            }

            SyncKeyItems(true);
        }

        /// <summary>
        /// Wide enough for the chosen name ("System language (English)" included) as far as the header has room beside
        /// the name and, when on one line, the sections; the open list fits the longest one.
        /// </summary>
        private void SizeLanguageList()
        {
            if (!IsHandleCreated || languageCombo.SelectedItem is not LanguageChoice chosen)
            {
                return;
            }

            int arrow = SystemInformation.VerticalScrollBarWidth + Scale(16);
            int room = header.ClientSize.Width - header.Padding.Horizontal - brand.PreferredSize.Width - brand.Margin.Horizontal
                - languageBox.Margin.Horizontal - languageGlobe.Width - languageGlobe.Margin.Horizontal - languageCombo.Margin.Horizontal
                - (headerInline ? navStrip.PreferredSize.Width + navStrip.Margin.Horizontal : 0);
            int needed = TextRenderer.MeasureText(chosen.Label, languageCombo.Font).Width + arrow;
            int width = Math.Max(Scale(120), Math.Min(Math.Min(Scale(360), Math.Max(Scale(170), needed)), room));
            if (languageCombo.Width != width)
            {
                languageCombo.Width = width;
            }

            int widest = 0;
            foreach (LanguageChoice choice in languageCombo.Items)
            {
                widest = Math.Max(widest, TextRenderer.MeasureText(choice.Label, languageCombo.Font).Width);
            }

            languageCombo.DropDownWidth = Math.Max(width, widest + arrow);
        }

        private void OnLanguageChosen()
        {
            if (updating || languageCombo.SelectedItem is not LanguageChoice choice)
            {
                return;
            }

            if (string.Equals(settings.UiLanguage, choice.Value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            CancelCapture(null);
            settings.UiLanguage = choice.Value;
            UiLanguage.Apply(choice.Value);
            PersistSettings();
        }

        /// <summary>"Auto-detect", then every language the speech models accept by its own name. Called while updating.</summary>
        private void FillSpeechList()
        {
            speechTags ??= SpeechLanguageChoice.Offered(controller.SpeechLanguages);
            string stored = SpeechLanguageChoice.Normalize(settings.SpeechLanguage);
            speechCombo.BeginUpdate();
            speechCombo.Items.Clear();
            speechCombo.Items.Add(new LanguageChoice(SpeechLanguageChoice.Auto, text.SpeechAuto));
            foreach (string tag in speechTags)
            {
                speechCombo.Items.Add(new LanguageChoice(tag, SpeechLanguageChoice.Endonym(tag)));
            }

            // A saved language the models don't list stays visible; recording then explains it instead of switching.
            if (stored != SpeechLanguageChoice.Auto && !speechTags.Contains(stored))
            {
                speechCombo.Items.Add(new LanguageChoice(stored, SpeechLanguageChoice.Endonym(stored)));
            }

            int selected = 0;
            for (int i = 0; i < speechCombo.Items.Count; i++)
            {
                if (speechCombo.Items[i] is LanguageChoice choice && choice.Value == stored)
                {
                    selected = i;
                }
            }

            speechCombo.SelectedIndex = selected;
            speechCombo.EndUpdate();
            UpdateSpeechHint();
        }

        private void UpdateSpeechHint()
        {
            bool fixedLanguage = speechCombo.SelectedItem is LanguageChoice item && item.Value != SpeechLanguageChoice.Auto;
            speechHint.Visible = fixedLanguage;
            speechCombo.AccessibleDescription = fixedLanguage ? speechHint.Text : null;
        }

        private void OnSpeechLanguageChosen()
        {
            UpdateSpeechHint();
            if (updating || speechCombo.SelectedItem is not LanguageChoice choice || choice.Value == settings.SpeechLanguage)
            {
                return;
            }

            // The next recording uses it; one already running keeps its language.
            settings.SpeechLanguage = choice.Value;
            PersistSettings();
        }

        private void OnUiLanguageChanged(object? sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            if (IsHandleCreated)
            {
                BeginInvoke(new Action(Relocalize));
            }
            else
            {
                Relocalize();
            }
        }

        private void Relocalize()
        {
            if (IsDisposed)
            {
                return;
            }

            CancelCapture(null);
            SuspendLayout();
            try
            {
                // Re-render only: keep the selected/edited result, page and focus as they are.
                copyFeedbackTimer.Stop();
                ApplyTexts();
                RenderKeyError();
                RefreshStatus();
                RefreshUsage();
                RefreshStartup();
                RefreshHistory();
            }
            finally
            {
                ResumeLayout(true);
            }

            ApplyResponsiveLayout();
        }

        // ------------------------------------------------------------------ refresh

        private void RefreshAll()
        {
            RefreshStatus();
            SyncKeyItems(false);
            RefreshUsage();
            RefreshMode();
            RefreshStartup();
            RefreshKeyEnabled();
            RefreshHistory();
        }

        private HotkeyGesture CurrentGesture => hotkeys.Gesture ?? settings.Hotkey;

        private void RefreshStatus()
        {
            string message = string.Empty;
            if (Capturing)
            {
                // The list itself shows that it is waiting for a key.
            }
            else if (!hotkeys.IsRegistered)
            {
                message = text.Format(text.StatusUnavailableFormat, text.Gesture(CurrentGesture));
            }
            else if (page == Page.Settings)
            {
                // Settings shows only its own problems; the indicator, tray and History report dictation.
                message = settings.SaveFailed ? text.SettingsSaveFailed : string.Empty;
            }
            else
            {
                // Problems only, e.g. muting while recording; the indicator and tray show the dictation itself.
                message = settings.SaveFailed ? text.SettingsSaveFailed : UiLanguage.Message(controller.LastNotice);
            }

            if (statusBanner.Text != message)
            {
                statusBanner.Text = message;
            }

            bannerHost.Visible = message.Length > 0;
        }

        /// <summary>The key caps in step 2, from the live shortcut.</summary>
        private void RefreshUsage()
        {
            HotkeyGesture current = CurrentGesture;
            step2Keys.SetKeys(KeyCaps(current));
            step2Before.Text = text.Step2Before.TrimEnd();
            step2Before.Visible = step2Before.Text.Length > 0;
            step2After.Text = text.Step2After.TrimStart();
            string spoken = text.Step2Format.Replace("{key}", text.Gesture(current));
            step2.AccessibleName = spoken;
            step2Keys.AccessibleName = text.Gesture(current);
        }

        private static string[] KeyCaps(HotkeyGesture gesture)
        {
            if (gesture.IsCopilotKey)
            {
                return new[] { "Copilot" };
            }

            List<string> parts = MainWindowText.ModifierNames(gesture.Modifiers);
            parts.Add(gesture.Key switch
            {
                Keys.Up => "↑",
                Keys.Down => "↓",
                Keys.Left => "←",
                Keys.Right => "→",
                _ => HotkeyGesture.FormatKey(gesture.Key),
            });
            return parts.ToArray();
        }

        private void RefreshMode()
        {
            updating = true;
            tapHoldChoice.Checked = settings.Mode == RecordingMode.TapOrHold;
            toggleChoice.Checked = settings.Mode == RecordingMode.ToggleOnly;
            muteSwitch.Checked = settings.MuteWhileRecording;
            updating = false;
        }

        private void RefreshStartup()
        {
            updating = true;
            string note = string.Empty;
            try
            {
                StartupState state = StartupRegistration.GetState();
                startupSwitch.Checked = state != StartupState.Off;
                if (state == StartupState.OnOtherLocation)
                {
                    note = text.StartupOther;
                }
                else if (state == StartupState.DisabledInTaskManager)
                {
                    note = text.StartupDisabled;
                }

                if (startupChangeFailed)
                {
                    note = (text.StartupChangeFailed + " " + note).Trim();
                }
            }
            catch (Exception ex)
            {
                DesktopLog.Error("自動起動の確認", ex);
                note = text.StartupCheckFailed;
            }
            finally
            {
                updating = false;
            }

            startupNote.Text = note;
            startupNote.Visible = note.Length > 0;
            startupSwitch.AccessibleDescription = note;
        }

        private void RefreshKeyEnabled()
        {
            // The key cannot change while a dictation is running; the dictation needs it to finish.
            bool enabled = controller.Phase == DictationPhase.Idle || Capturing;
            if (recordingKey.Enabled != enabled)
            {
                recordingKey.Enabled = enabled;
            }
        }

        // ------------------------------------------------------------------ recording-key list

        private static bool IsListed(HotkeyGesture gesture)
        {
            if (HotkeyGesture.Presets.Contains(gesture))
            {
                return true;
            }

            return gesture.Modifiers == HotkeyModifiers.None && gesture.Key >= Keys.F1 && gesture.Key <= Keys.F24;
        }

        private string CaptureLabel()
        {
            if (!Listening)
            {
                return text.OptionCapture;
            }

            return heldModifiers == HotkeyModifiers.None ? text.OptionListening : text.HeldModifiers(heldModifiers);
        }

        /// <summary>
        /// The list: Copilot key (default), the current key if it is not listed, "Press a key to set…", then the common
        /// keys and F1–F24. Rebuilt only when its entries change; otherwise only the selection and capture label follow.
        /// </summary>
        private void SyncKeyItems(bool force)
        {
            HotkeyGesture current = CurrentGesture;
            string signature = text.Code + "|" + (IsListed(current) ? string.Empty : current.ToString());
            bool wasUpdating = updating;
            updating = true;
            try
            {
                if (force || captureItem == null || signature != keyItemsSignature)
                {
                    keyItemsSignature = signature;
                    recordingKey.BeginUpdate();
                    try
                    {
                        recordingKey.Items.Clear();
                        recordingKey.Items.Add(RecordingKeyItem.ForGesture(HotkeyGesture.CopilotKey, text.OptionCopilot));
                        if (!IsListed(current))
                        {
                            recordingKey.Items.Add(RecordingKeyItem.ForGesture(current, text.Gesture(current)));
                        }

                        captureItem = RecordingKeyItem.Capture(CaptureLabel());
                        recordingKey.Items.Add(captureItem);
                        for (int i = 1; i < HotkeyGesture.Presets.Count; i++)
                        {
                            HotkeyGesture preset = HotkeyGesture.Presets[i];
                            RecordingKeyItem item = RecordingKeyItem.ForGesture(preset, text.Gesture(preset));
                            item.GroupCaption = i == 1 ? text.GroupCommon : null;
                            recordingKey.Items.Add(item);
                        }

                        bool first = true;
                        for (Keys key = Keys.F1; key <= Keys.F24; key++)
                        {
                            HotkeyGesture gesture = new HotkeyGesture(HotkeyModifiers.None, key);
                            if (HotkeyGesture.Presets.Contains(gesture))
                            {
                                continue;
                            }

                            RecordingKeyItem item = RecordingKeyItem.ForGesture(gesture, text.Gesture(gesture));
                            item.GroupCaption = first ? text.GroupFunction : null;
                            first = false;
                            recordingKey.Items.Add(item);
                        }
                    }
                    finally
                    {
                        recordingKey.EndUpdate();
                    }
                }
                else
                {
                    string label = CaptureLabel();
                    if (captureItem.Label != label)
                    {
                        captureItem.Label = label;
                        // The native list holds its own string, also used for keyboard search and accessibility.
                        recordingKey.Items[recordingKey.Items.IndexOf(captureItem)] = captureItem;
                    }
                }

                int index = -1;
                for (int i = 0; i < recordingKey.Items.Count; i++)
                {
                    if (recordingKey.Items[i] is RecordingKeyItem item &&
                        (Listening ? item.IsCapture : item.Gesture is HotkeyGesture g && g == current))
                    {
                        index = i;
                        break;
                    }
                }

                if (recordingKey.SelectedIndex != index)
                {
                    recordingKey.SelectedIndex = index;
                }

                recordingKey.Invalidate();
                recordingKey.NotifyValueChanged();
            }
            finally
            {
                updating = wasUpdating;
            }
        }

        private void CommitKeySelectionLater()
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(new Action(CommitKeySelection));
            }
        }

        private void CommitKeySelection()
        {
            if (IsDisposed || updating || recordingKey.DroppedDown || recordingKey.SelectedItem is not RecordingKeyItem item)
            {
                return;
            }

            // Closing with Escape can leave the highlighted native row selected, without a selection commit.
            if (!keySelectionCommitted)
            {
                SyncKeyItems(false);
                return;
            }

            keySelectionCommitted = false;
            if (item.IsCapture)
            {
                if (!Capturing)
                {
                    BeginCapture();
                }

                return;
            }

            HotkeyGesture gesture = item.Gesture!.Value;
            if (Capturing || (gesture == CurrentGesture && hotkeys.IsRegistered && !settings.SaveFailed))
            {
                SyncKeyItems(false);
                return;
            }

            ApplyHotkey(gesture);
        }

        private void ApplyHotkey(HotkeyGesture gesture)
        {
            if (controller.Phase != DictationPhase.Idle)
            {
                SyncKeyItems(false);
                return;
            }

            HotkeyGesture? kept = hotkeys.IsRegistered ? hotkeys.Gesture : null;
            bool ok = hotkeys.TrySetDictationHotkey(gesture);
            if (ok)
            {
                settings.Hotkey = gesture;
                PersistSettings();
                SetKeyError(null);
            }
            else
            {
                SetTakenError(gesture, kept);
            }

            SyncKeyItems(false);
            RefreshStatus();
            RefreshUsage();
        }

        // ---- errors under the list (only real problems; nothing for success or cancel)

        private Func<string>? keyErrorRender;

        private void SetKeyError(Func<string>? render)
        {
            keyErrorRender = render;
            RenderKeyError();
        }

        private void SetTakenError(HotkeyGesture gesture, HotkeyGesture? kept)
        {
            SetKeyError(() => kept is HotkeyGesture previous && previous != gesture
                ? text.Format(text.TakenKeepingFormat, text.Gesture(gesture), text.Gesture(previous))
                : text.Format(text.TakenFormat, text.Gesture(gesture)));
        }

        private void RenderKeyError()
        {
            string message = keyErrorRender?.Invoke() ?? string.Empty;
            if (keyMessage.Text != message)
            {
                keyMessage.Text = message;
            }

            keyMessage.Visible = message.Length > 0;
            recordingKey.AccessibleDescription = message;
        }

        // ---- press a key
        //
        // The list keeps keyboard focus and swallows every key event while capturing (WM_KEYDOWN/SYSKEYDOWN in
        // ProcessCmdKey, key-ups in WndProc), so nothing reaches the list, the dialog keys or menu mode.
        // The global shortcut stays off until the accepted key is released, including if focus moves in the meantime.

        private void BeginCapture()
        {
            if (Capturing)
            {
                return;
            }

            if (controller.Phase != DictationPhase.Idle)
            {
                SyncKeyItems(false);
                return;
            }

            // A queued selection must not take focus back after the user has left the field.
            if (!recordingKey.Focused || !Visible)
            {
                SyncKeyItems(false);
                return;
            }

            keptBeforeCapture = hotkeys.IsRegistered ? hotkeys.Gesture : null;
            heldModifiers = HotkeyModifiers.None;
            settling = null;
            SetKeyError(null);
            recordingKey.CaptureMode = KeyCaptureMode.Listening;
            hotkeys.BeginCapture();
            SyncKeyItems(false);
            RefreshStatus();
        }

        private void OnModifiersHeld(HotkeyModifiers modifiers)
        {
            if (!Listening)
            {
                return;
            }

            heldModifiers = modifiers;
            SetKeyError(null);
            SyncKeyItems(false);
        }

        private void OnGestureCaptured(HotkeyGesture gesture)
        {
            if (!Listening)
            {
                return;
            }

            if (!gesture.IsValid)
            {
                Keys key = gesture.Key;
                bool shiftOnly = gesture.Modifiers == HotkeyModifiers.Shift;
                SetKeyError(() => text.Format(shiftOnly ? text.ProblemShiftOnlyFormat : text.ProblemNeedModifierFormat, text.KeyName(key)));
                return;
            }

            // Reserve the key before saving. Another app cannot claim it between the press and release.
            if (!hotkeys.TrySetDictationHotkey(gesture))
            {
                SetTakenError(gesture, keptBeforeCapture);
                FinishCapture();
                return;
            }

            if (settings.Hotkey != gesture || settings.SaveFailed)
            {
                settings.Hotkey = gesture;
                PersistSettings();
            }

            SetKeyError(null);
            heldModifiers = HotkeyModifiers.None;
            settling = gesture;
            recordingKey.CaptureMode = KeyCaptureMode.Settling;
            releaseTimer.Stop();
            releaseTimer.Interval = 750;
            releaseTimer.Start();
            SyncKeyItems(false);
            RefreshUsage();
        }

        // The shell takes Win+Shift+F23 before this window sees it, so the Copilot key arrives from the hotkey manager.
        private void OnCaptureCopilotPressed(object? sender, EventArgs e)
        {
            if (Listening && recordingKey.Focused && NativeMethods.GetForegroundWindow() == Handle)
            {
                OnGestureCaptured(HotkeyGesture.CopilotKey);
            }
        }

        private void OnCaptureCopilotReleased(object? sender, EventArgs e)
        {
            if (settling is { IsCopilotKey: true })
            {
                FinishCapture();
            }
        }

        private void OnCaptureKeyReleased(Keys key)
        {
            key &= Keys.KeyCode;
            if (settling is HotkeyGesture accepted)
            {
                if (key == accepted.Key)
                {
                    FinishCapture();
                }

                return;
            }

            if (Listening && HotkeyGesture.IsModifierKey(key))
            {
                HotkeyModifiers modifiers = HotkeyModifiers.None;
                if (NativeMethods.GetKeyState((int)Keys.ControlKey) < 0) modifiers |= HotkeyModifiers.Control;
                if (NativeMethods.GetKeyState((int)Keys.Menu) < 0) modifiers |= HotkeyModifiers.Alt;
                if (NativeMethods.GetKeyState((int)Keys.ShiftKey) < 0) modifiers |= HotkeyModifiers.Shift;
                if (NativeMethods.GetKeyState(NativeMethods.VK_LWIN) < 0 || NativeMethods.GetKeyState(NativeMethods.VK_RWIN) < 0) modifiers |= HotkeyModifiers.Win;
                heldModifiers = modifiers;
                SyncKeyItems(false);
            }
        }

        /// <summary>Ends capture and enables the chosen (or the kept) shortcut.</summary>
        private void FinishCapture()
        {
            if (!Capturing)
            {
                return;
            }

            settling = null;
            heldModifiers = HotkeyModifiers.None;
            keptBeforeCapture = null;
            releaseTimer.Stop();
            recordingKey.CaptureMode = KeyCaptureMode.Idle;
            hotkeys.EndCapture();
            SyncKeyItems(false);
            RefreshStatus();
            RefreshUsage();
            RefreshKeyEnabled();
        }

        /// <summary>Esc, focus loss, Tab or a list key: back to the shortcut that was set, nothing else said.</summary>
        private void CancelCapture(bool? tabForward)
        {
            if (!Capturing)
            {
                return;
            }

            if (AcceptedKeyIsDown)
            {
                // After focus leaves, key-up may go to a different application. Do not arm on a repeat.
                releaseTimer.Interval = 32;
            }
            else
            {
                if (!settling.HasValue)
                {
                    SetKeyError(null);
                }

                FinishCapture();
            }

            if (tabForward.HasValue)
            {
                SelectNextControl(recordingKey, tabForward.Value, true, true, true);
            }
        }

        // ------------------------------------------------------------------ other settings

        private void PersistSettings()
        {
            bool previouslyFailed = settings.SaveFailed;
            saveSettings();
            if (previouslyFailed != settings.SaveFailed)
            {
                RefreshStatus();
            }
        }

        private void OnModeChanged()
        {
            if (updating)
            {
                return;
            }

            RecordingMode mode = toggleChoice.Checked ? RecordingMode.ToggleOnly : RecordingMode.TapOrHold;
            if (mode != settings.Mode)
            {
                settings.Mode = mode;
                PersistSettings();
            }
        }

        private void OnMuteChanged()
        {
            // The next recording uses it; one already running keeps what it started with.
            if (!updating && muteSwitch.Checked != settings.MuteWhileRecording)
            {
                settings.MuteWhileRecording = muteSwitch.Checked;
                PersistSettings();
            }
        }

        private void OnStartupChanged()
        {
            if (updating)
            {
                return;
            }

            try
            {
                if (startupSwitch.Checked)
                {
                    StartupRegistration.Enable();
                }
                else
                {
                    StartupRegistration.Disable();
                }

                startupChangeFailed = false;
            }
            catch (Exception ex)
            {
                DesktopLog.Error("自動起動の変更", ex);
                startupChangeFailed = true;
            }

            RefreshStartup();
        }

        // ------------------------------------------------------------------ history

        private void RefreshHistory(bool selectLatest = false)
        {
            bool keepSelection = selectedRow != null &&
                (selectedRow.Focused || selectedRow.SelectionLength > 0 || correctingResult != null);
            historyRows.SuspendLayout();
            try
            {
                foreach (HistoryEntry row in historyRows.Controls.Cast<HistoryEntry>().ToArray())
                {
                    if (history.Items.Contains((DictationResult)row.Body.Tag!)) continue;
                    if (selectedRow == row.Body) SelectHistoryRow(null);
                    row.Dispose();
                }

                historyRows.RowCount = history.Items.Count;
                for (int i = 0; i < history.Items.Count; i++)
                {
                    DictationResult item = history.Items[i];
                    var row = historyRows.Controls.Cast<HistoryEntry>().FirstOrDefault(r => r.Body.Tag == item);
                    if (row == null)
                    {
                        row = CreateHistoryRow(item);
                        historyRows.Controls.Add(row, 0, i);
                    }
                    historyRows.SetRow(row, i);
                    row.TabIndex = i;
                    string display = item.Text.Replace("\r\n", "\n").Replace('\r', '\n');
                    if (row.Body.Text != display)
                    {
                        if (selectedRow == row.Body) CloseCorrection();
                        row.Body.Text = display;
                    }
                }
            }
            finally { historyRows.ResumeLayout(true); }

            FilterHistory(selectLatest && !keepSelection);
        }

        private IEnumerable<HistoryEntry> MatchingRows()
        {
            string query = historySearch.Text.Trim();
            return historyRows.Controls.Cast<HistoryEntry>()
                .Where(row => row.Body.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(row => row.TabIndex);
        }

        private void FilterHistory(bool selectFirst)
        {
            bool filtering = !string.IsNullOrWhiteSpace(historySearch.Text);
            var matches = MatchingRows().ToList();
            historyRows.SuspendLayout();
            try
            {
                foreach (HistoryEntry row in historyRows.Controls) row.Visible = matches.Contains(row);
            }
            finally { historyRows.ResumeLayout(true); }
            historyTitle.Text = filtering ? $"{text.HistoryTitle}   {matches.Count}/{history.Items.Count}" : text.HistoryTitle;
            historyEmpty.Visible = history.Items.Count == 0;
            historyList.Visible = resultButtons.Visible = matches.Count > 0;
            clearButton.Visible = !filtering;
            FitHistoryList();
            if (selectFirst || !matches.Any(row => row.Body == selectedRow))
                SelectHistoryRow(matches.FirstOrDefault()?.Body);
            if (filtering && selectedRow?.Parent is HistoryEntry selected)
                historyList.ScrollControlIntoView(selected);
        }

        private void MoveSearchResult(int step)
        {
            var matches = MatchingRows().ToList();
            if (matches.Count == 0) return;
            int index = matches.FindIndex(row => row.Body == selectedRow);
            var next = matches[(index + step + matches.Count) % matches.Count];
            SelectHistoryRow(next.Body);
            historyList.ScrollControlIntoView(next);
        }

        /// <summary>The list is as tall as its results, up to a limit, so the actions sit right under the last one.</summary>
        private void FitHistoryList()
        {
            int height = Math.Clamp(historyRows.Height, 1, Scale(HistoryListMax));
            if (historyList.Height != height) historyList.Height = height;
        }

        private sealed class HistoryEntry : Panel
        {
            public RichTextBox Body { get; } = new HistoryText();
            private readonly Label time;

            public HistoryEntry(MainWindow window, DictationResult item)
            {
                DoubleBuffered = true;
                Margin = Padding.Empty;
                Anchor = AnchorStyles.Left | AnchorStyles.Right;
                time = new Label { Name = "historyTime", Text = item.Time.ToString("HH:mm"),
                    Font = window.smallFont, AutoSize = true };
                Body.Name = "historyText";
                Body.Tag = item;
                Body.AccessibleName = time.Text;
                Body.ReadOnly = true;
                Body.WordWrap = true;
                Body.DetectUrls = false;
                Body.ScrollBars = RichTextBoxScrollBars.Vertical;
                Body.BorderStyle = BorderStyle.None;
                Body.Font = window.transcriptFont;
                Body.ForeColor = Palette.Ink;
                Controls.Add(Body);
                Controls.Add(time);
                Layout += (_, _) =>
                {
                    int inset = LogicalToDeviceUnits(12);
                    int gap = LogicalToDeviceUnits(10);
                    time.Location = new Point(inset, inset);
                    int left = inset + time.PreferredWidth + gap;
                    Body.SetBounds(left, inset, Math.Max(1, ClientSize.Width - left - inset), Body.Height);
                    Height = Body.Height + inset * 2;
                };
                Body.Height = Body.Font.Height + LogicalToDeviceUnits(4);
                Body.ContentsResized += (_, e) => Body.Height = Math.Clamp(
                    e.NewRectangle.Height + LogicalToDeviceUnits(3), Body.Font.Height + LogicalToDeviceUnits(4), LogicalToDeviceUnits(120));
                Click += (_, _) => Body.Focus();
                time.Click += (_, _) => Body.Focus();
                SetSelected(false);
            }

            public void SetSelected(bool active)
            {
                Body.HideSelection = !active;
                BackColor = Body.BackColor = active ? Palette.AccentWash : Palette.Sheet;
                time.ForeColor = active ? Palette.Accent : Palette.InkFaint;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using var rule = new Pen(Palette.Rule);
                e.Graphics.DrawLine(rule, 0, Height - 1, Width, Height - 1);
                if (!Body.HideSelection)
                {
                    using var accent = new SolidBrush(Palette.Accent);
                    e.Graphics.FillRectangle(accent, 0, 0, LogicalToDeviceUnits(3), Height - 1);
                }
            }
        }

        /// <summary>Scrolls the list by the system wheel lines and passes the wheel on to the page at either end.</summary>
        private sealed class HistoryScroller : Panel
        {
            // Fraction of a pixel left over from high-resolution wheel messages.
            private long wheelRemainder;

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                int lines = SystemInformation.MouseWheelScrollLines;
                if (lines == 0)
                {
                    wheelRemainder = 0;
                    if (e is HandledMouseEventArgs disabled) disabled.Handled = true;
                    return;
                }

                int max = Math.Max(0, DisplayRectangle.Height - ClientSize.Height);
                int position = -AutoScrollPosition.Y;
                if (!VScroll || e.Delta == 0 || (e.Delta > 0 ? position <= 0 : position >= max))
                {
                    // Leave this message unhandled so Windows sends it to the outer page.
                    wheelRemainder = 0;
                    return;
                }

                long pixelsPerNotch = lines < 0 ? ClientSize.Height : Math.Min(ClientSize.Height, (long)lines * Font.Height);
                long distance = wheelRemainder - e.Delta * pixelsPerNotch;
                long step = distance / SystemInformation.MouseWheelScrollDelta;
                int next = (int)Math.Clamp(position + step, 0L, max);
                wheelRemainder = next == position + step ? distance % SystemInformation.MouseWheelScrollDelta : 0;
                if (next != position)
                    AutoScrollPosition = new Point(-AutoScrollPosition.X, next);
                if (e is HandledMouseEventArgs handled) handled.Handled = true;
            }
        }

        /// <summary>A result's text; the wheel scrolls it only while it has more to show in that direction.</summary>
        private sealed class HistoryText : RichTextBox
        {
            private const int WM_MOUSEWHEEL = 0x020A;
            private const int MK_CONTROL = 0x0008;
            private const int SB_VERT = 1;
            private const int SIF_RANGE = 0x1, SIF_PAGE = 0x2, SIF_POS = 0x4;

            [StructLayout(LayoutKind.Sequential)]
            private struct SCROLLINFO
            {
                public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
            }

            [DllImport("user32.dll")]
            private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

            protected override void WndProc(ref Message m)
            {
                long wParam = m.WParam.ToInt64();
                if (m.Msg == WM_MOUSEWHEEL && (wParam & MK_CONTROL) == 0 && !CanScroll((short)(wParam >> 16)))
                {
                    // Like the time and padding beside it: the parents scroll the list, then the page.
                    m.Result = DefWindowProc(m.HWnd, m.Msg, m.WParam, m.LParam);
                    return;
                }

                base.WndProc(ref m);
            }

            private bool CanScroll(int delta)
            {
                var info = new SCROLLINFO { cbSize = Marshal.SizeOf<SCROLLINFO>(), fMask = SIF_RANGE | SIF_PAGE | SIF_POS };
                if (delta == 0 || !GetScrollInfo(Handle, SB_VERT, ref info) || info.nPage <= 0) return false;
                // RichEdit's last rendered pixel is already visible when position + page reaches its range end.
                return delta > 0 ? info.nPos > info.nMin : (long)info.nPos + info.nPage < info.nMax;
            }
        }

        private HistoryEntry CreateHistoryRow(DictationResult item)
        {
            var entry = new HistoryEntry(this, item);
            entry.Body.Enter += (_, _) => SelectHistoryRow(entry.Body);
            entry.Body.SelectionChanged += (_, _) => { if (selectedRow == entry.Body) UpdateSelectionAction(); };
            return entry;
        }

        private void SelectHistoryRow(RichTextBox? row)
        {
            if (row == selectedRow) return;
            CloseCorrection();
            if (selectedRow != null)
            {
                ((HistoryEntry)selectedRow.Parent!).SetSelected(false);
            }
            selectedRow = row;
            if (row != null)
            {
                ((HistoryEntry)row.Parent!).SetSelected(true);
            }
            UpdateSelectionAction();
        }

        private void CopyResult()
        {
            if (selectedRow?.Tag is not DictationResult item) return;
            string value = selectedRow.SelectionLength > 0 ? selectedRow.SelectedText : item.Text;
            if (value.Length == 0)
            {
                return;
            }

            copyFeedbackTimer.Stop();
            copyButton.Text = ClipboardHelper.TrySetText(value) ? text.Copied : text.CopyFailed;
            copyFeedbackTimer.Start();
        }

        // ------------------------------------------------------------------ events from the app

        private void OnHistoryChanged(object? sender, EventArgs e)
        {
            RefreshHistory(selectLatest: true);
        }

        private void OnControllerStateChanged(object? sender, EventArgs e)
        {
            RefreshStatus();
            RefreshKeyEnabled();
        }

        private void OnRegistrationChanged(object? sender, EventArgs e)
        {
            RefreshStatus();
            if (!updating)
            {
                SyncKeyItems(false);
            }

            RefreshUsage();
        }

        // ------------------------------------------------------------------ small types

        private sealed class LanguageChoice
        {
            public LanguageChoice(string value, string label)
            {
                Value = value;
                Label = label;
            }

            public string Value { get; }

            public string Label { get; }

            public override string ToString() => Label;
        }

        /// <summary>Warm paper, ink and one accent (preview/assets/koetype.css). System colors in high contrast.</summary>
        private static class Palette
        {
            private static readonly bool Contrast = SystemInformation.HighContrast;

            public static readonly Color Paper = Contrast ? SystemColors.Control : Color.FromArgb(0xF4, 0xEF, 0xE5);
            public static readonly Color PaperDeep = Contrast ? SystemColors.Control : Color.FromArgb(0xEB, 0xE4, 0xD6);
            public static readonly Color Sheet = Contrast ? SystemColors.Window : Color.FromArgb(0xFB, 0xF9, 0xF4);
            public static readonly Color SheetBright = Contrast ? SystemColors.Window : Color.FromArgb(0xFF, 0xFE, 0xFB);
            public static readonly Color Ink = Contrast ? SystemColors.WindowText : Color.FromArgb(0x1E, 0x1A, 0x16);
            public static readonly Color InkSoft = Contrast ? SystemColors.WindowText : Color.FromArgb(0x4B, 0x44, 0x3B);
            public static readonly Color InkFaint = Contrast ? SystemColors.GrayText : Color.FromArgb(0x6B, 0x62, 0x56);
            public static readonly Color Rule = Contrast ? SystemColors.WindowText : Color.FromArgb(0xD9, 0xCF, 0xBE);
            public static readonly Color RuleStrong = Contrast ? SystemColors.WindowText : Color.FromArgb(0xB6, 0xA9, 0x91);
            public static readonly Color Accent = Contrast ? SystemColors.Highlight : Color.FromArgb(0xA8, 0x32, 0x1F);
            public static readonly Color AccentWash = Contrast ? SystemColors.Window : Color.FromArgb(0xF5, 0xE2, 0xDA);
            public static readonly Color WarmWash = Contrast ? SystemColors.Window : Color.FromArgb(0xF6, 0xEC, 0xD9);
            public static readonly Color WarmRule = Contrast ? SystemColors.WindowText : Color.FromArgb(0xE2, 0xCF, 0xA8);
            public static readonly Color WarmInk = Contrast ? SystemColors.WindowText : Color.FromArgb(0x7A, 0x4F, 0x0D);
            public static readonly Color Ok = Contrast ? SystemColors.WindowText : Color.FromArgb(46, 110, 62);
        }

        /// <summary>Serif display faces of the preview, with the UI font as fallback.</summary>
        private static class DisplayFonts
        {
            private static readonly Dictionary<bool, string> Families = new Dictionary<bool, string>();

            public static Font Create(float points, FontStyle style, bool japanese)
            {
                if (!Families.TryGetValue(japanese, out string? family))
                {
                    family = UiFonts.FamilyName;
                    string[] candidates = japanese
                        ? new[] { "Yu Mincho", "BIZ UDPMincho", "MS PMincho" }
                        : new[] { "Palatino Linotype", "Book Antiqua", "Georgia" };
                    foreach (string candidate in candidates)
                    {
                        using Font probe = new Font(candidate, 10f);
                        if (string.Equals(probe.Name, candidate, StringComparison.OrdinalIgnoreCase))
                        {
                            family = candidate;
                            break;
                        }
                    }

                    Families[japanese] = family;
                }

                return new Font(family, points, style, GraphicsUnit.Point);
            }

        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            GraphicsPath path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Warning line with a tinted background and a stripe on the left.</summary>
        private sealed class Banner : Label
        {
            public Banner()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                AccessibleRole = AccessibleRole.StatusBar;
                ForeColor = Palette.Ink;
                BackColor = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(250, 236, 214);
            }

            protected override void OnTextChanged(EventArgs e)
            {
                base.OnTextChanged(e);
                if (IsHandleCreated)
                {
                    AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int width = Math.Max(3, (int)(4 * DeviceDpi / 96f));
                using SolidBrush brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(150, 78, 0));
                e.Graphics.FillRectangle(brush, RightToLeft == RightToLeft.Yes ? Width - width : 0, 0, width, Height);
            }
        }

        /// <summary>An error under the recording-key list: accent wash with an accent bar, read out when it changes.</summary>
        private sealed class MessageLabel : Label
        {
            public MessageLabel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                AutoSize = true;
                UseMnemonic = false;
                AccessibleRole = AccessibleRole.StatusBar;
                BackColor = Palette.AccentWash;
                ForeColor = Palette.Ink;
                Padding = new Padding(14, 8, 10, 8);
            }

            protected override void OnTextChanged(EventArgs e)
            {
                base.OnTextChanged(e);
                if (IsHandleCreated)
                {
                    AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using SolidBrush bar = new SolidBrush(Palette.Accent);
                int width = Math.Max(2, (int)(3 * DeviceDpi / 96f));
                e.Graphics.FillRectangle(bar, RightToLeft == RightToLeft.Yes ? Width - width : 0, 0, width, Height);
            }
        }

        /// <summary>"No history yet" in a dashed box.</summary>
        private sealed class DashedLabel : Label
        {
            public DashedLabel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                AutoSize = true;
                UseMnemonic = false;
                TextAlign = ContentAlignment.MiddleCenter;
                Padding = new Padding(20, 36, 20, 36);
                BackColor = Palette.Sheet;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                using (GraphicsPath path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 14 * scale))
                using (Pen pen = new Pen(Palette.RuleStrong, Math.Max(1f, scale)) { DashStyle = DashStyle.Dash })
                {
                    e.Graphics.DrawPath(pen, path);
                }

                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }

        /// <summary>Rounded sheet with a 1px rule, on the paper background.</summary>
        private sealed class CardPanel : TableLayoutPanel
        {
            public CardPanel()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint, true);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(Parent?.BackColor ?? Palette.Paper);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                using GraphicsPath path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 16 * scale);
                using (SolidBrush fill = new SolidBrush(BackColor))
                {
                    e.Graphics.FillPath(fill, path);
                }

                using Pen pen = new Pen(Palette.Rule, Math.Max(1f, scale));
                e.Graphics.DrawPath(pen, path);
            }
        }

        private sealed class RuledTable : TableLayoutPanel
        {
            public RuledTable()
            {
                SetStyle(ControlStyles.ResizeRedraw, true);
            }

            [System.ComponentModel.DefaultValue(false)]
            public bool RuleTop { get; set; }

            [System.ComponentModel.DefaultValue(false)]
            public bool RuleBottom { get; set; }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using Pen pen = new Pen(Palette.Rule);
                if (RuleTop)
                {
                    e.Graphics.DrawLine(pen, 0, 0, Width, 0);
                }

                if (RuleBottom)
                {
                    e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
                }
            }
        }

        /// <summary>Settings / History: a pill, outlined when it is the current page.</summary>
        private sealed class NavButton : Button
        {
            private bool selected;
            private bool hover;

            public NavButton()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                UseVisualStyleBackColor = false;
                UseMnemonic = false;
                Padding = new Padding(12, 6, 12, 6);
                Margin = new Padding(0, 0, 4, 0);
                MinimumSize = new Size(0, 40);
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PageTab;
                BackColor = Palette.Paper;
            }

            [System.ComponentModel.DefaultValue(false)]
            public bool Selected
            {
                get => selected;
                set
                {
                    selected = value;
                    Invalidate();
                    if (IsHandleCreated)
                    {
                        AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
                    }
                }
            }

            protected override AccessibleObject CreateAccessibilityInstance() => new NavAccessible(this);

            protected override void OnMouseEnter(EventArgs e)
            {
                hover = true;
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hover = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnPaint(PaintEventArgs pevent)
            {
                Graphics g = pevent.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Paper);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                RectangleF pill = new RectangleF(0.5f, Math.Max(0.5f, (Height - 36 * scale) / 2), Width - 1.5f, Math.Min(Height - 1.5f, 36 * scale));
                using (GraphicsPath path = Rounded(pill, pill.Height / 2))
                {
                    if (selected || hover)
                    {
                        using SolidBrush fill = new SolidBrush(selected ? Palette.Sheet : Palette.PaperDeep);
                        g.FillPath(fill, path);
                    }

                    if (selected)
                    {
                        using Pen pen = new Pen(Palette.RuleStrong, Math.Max(1f, scale));
                        g.DrawPath(pen, path);
                    }

                    if (Focused && ShowFocusCues)
                    {
                        using Pen focus = new Pen(Palette.Accent, Math.Max(2f, 2f * scale));
                        g.DrawPath(focus, path);
                    }
                }

                TextRenderer.DrawText(g, Text, Font, ClientRectangle, selected || hover ? Palette.Ink : Palette.InkSoft,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }

            private sealed class NavAccessible : ButtonBaseAccessibleObject
            {
                private readonly NavButton owner;

                public NavAccessible(NavButton owner)
                    : base(owner)
                {
                    this.owner = owner;
                }

                public override AccessibleRole Role => AccessibleRole.PageTab;

                public override AccessibleStates State => owner.selected ? base.State | AccessibleStates.Selected : base.State;
            }
        }

        /// <summary>Flat button painted with the palette in every state, including disabled.</summary>
        private sealed class InkButton : Button
        {
            private readonly bool primary;
            private bool hover;
            private bool pressed;

            public InkButton(bool primary)
            {
                this.primary = primary;
                SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hover = true;
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hover = false;
                pressed = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs mevent)
            {
                pressed = mevent.Button == MouseButtons.Left;
                Invalidate();
                base.OnMouseDown(mevent);
            }

            protected override void OnMouseUp(MouseEventArgs mevent)
            {
                pressed = false;
                Invalidate();
                base.OnMouseUp(mevent);
            }

            protected override void OnPaint(PaintEventArgs pevent)
            {
                Color back;
                Color fore;
                Color border;
                if (!Enabled)
                {
                    back = Palette.PaperDeep;
                    fore = Palette.InkFaint;
                    border = Palette.Rule;
                }
                else if (primary)
                {
                    back = pressed ? Palette.Accent : hover ? Palette.InkSoft : Palette.Ink;
                    fore = Palette.SheetBright;
                    border = back;
                }
                else
                {
                    back = pressed ? Palette.Rule : hover ? Palette.PaperDeep : Palette.SheetBright;
                    fore = Palette.Ink;
                    border = hover ? Palette.Ink : Palette.RuleStrong;
                }

                Graphics g = pevent.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                using (GraphicsPath path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10 * scale))
                {
                    using (SolidBrush brush = new SolidBrush(back))
                    {
                        g.FillPath(brush, path);
                    }

                    using (Pen pen = new Pen(border, Math.Max(1f, scale)))
                    {
                        g.DrawPath(pen, path);
                    }
                }

                TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                if (Focused && ShowFocusCues)
                {
                    int inset = Math.Max(3, (int)(4 * scale));
                    using Pen focus = new Pen(primary && Enabled ? Palette.SheetBright : Palette.Accent, Math.Max(1f, scale)) { DashStyle = DashStyle.Dot };
                    g.DrawRectangle(focus, inset, inset, Width - inset * 2 - 1, Height - inset * 2 - 1);
                }
            }
        }

        /// <summary>A radio choice drawn as an outlined box; the chosen one has an ink outline.</summary>
        private sealed class ChoiceButton : RadioButton
        {
            public ChoiceButton()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
                AutoSize = true;
                UseMnemonic = false;
                Cursor = Cursors.Hand;
            }

            private int Pad => (int)(14 * DeviceDpi / 96f);

            public override Size GetPreferredSize(Size proposedSize)
            {
                Size textSize = TextRenderer.MeasureText(Text, Font);
                int dot = (int)(18 * DeviceDpi / 96f);
                return new Size(textSize.Width + dot + Pad * 3 + 6, textSize.Height + Pad * 2 + 6);
            }

            protected override void OnCheckedChanged(EventArgs e)
            {
                base.OnCheckedChanged(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs pevent)
            {
                Graphics g = pevent.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                RectangleF box = new RectangleF(3.5f, 3.5f, Width - 7.5f, Height - 7.5f);
                using (GraphicsPath path = Rounded(box, 12 * scale))
                {
                    using (SolidBrush fill = new SolidBrush(Checked ? Palette.SheetBright : Palette.Sheet))
                    {
                        g.FillPath(fill, path);
                    }

                    using (Pen pen = new Pen(Checked ? Palette.Ink : Palette.RuleStrong, Checked ? Math.Max(2f, 2f * scale) : Math.Max(1f, scale)))
                    {
                        g.DrawPath(pen, path);
                    }
                }

                if (Focused && ShowFocusCues)
                {
                    using GraphicsPath outline = Rounded(new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f), 14 * scale);
                    using Pen focus = new Pen(Palette.Accent, Math.Max(2f, 2.5f * scale));
                    g.DrawPath(focus, outline);
                }

                float dot = 18 * scale;
                bool rtl = RightToLeft == RightToLeft.Yes;
                float x = rtl ? Width - 3 - Pad - dot : 3 + Pad;
                float y = (Height - dot) / 2f;
                using (Pen ring = new Pen(Palette.Ink, Math.Max(1.5f, 1.5f * scale)))
                {
                    g.DrawEllipse(ring, x, y, dot, dot);
                }

                if (Checked)
                {
                    float inner = dot * 0.5f;
                    using SolidBrush ink = new SolidBrush(Palette.Ink);
                    g.FillEllipse(ink, x + (dot - inner) / 2, y + (dot - inner) / 2, inner, inner);
                }

                int textWidth = Width - (int)(3 + Pad + dot + Pad * 1.8f);
                Rectangle textArea = rtl
                    ? new Rectangle((int)(Pad * 1.0f), 0, textWidth, Height)
                    : new Rectangle((int)(x + dot + Pad * 0.8f), 0, textWidth, Height);
                TextFormatFlags align = rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left;
                TextRenderer.DrawText(g, Text, Font, textArea, Palette.Ink, align | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }

        /// <summary>An on/off switch with check-box semantics for screen readers and Space.</summary>
        private sealed class ToggleSwitch : CheckBox
        {
            public ToggleSwitch()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
                AutoSize = false;
                Size = new Size(52, 32);
                Cursor = Cursors.Hand;
            }

            protected override void OnCheckedChanged(EventArgs e)
            {
                base.OnCheckedChanged(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs pevent)
            {
                Graphics g = pevent.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                float trackWidth = 42 * scale;
                float trackHeight = 23 * scale;
                RectangleF track = new RectangleF((Width - trackWidth) / 2f, (Height - trackHeight) / 2f, trackWidth, trackHeight);
                using (GraphicsPath path = Rounded(track, trackHeight / 2))
                {
                    using (SolidBrush fill = new SolidBrush(Checked ? Palette.Ink : Palette.PaperDeep))
                    {
                        g.FillPath(fill, path);
                    }

                    using (Pen pen = new Pen(Checked ? Palette.Ink : Palette.RuleStrong, Math.Max(1f, scale)))
                    {
                        g.DrawPath(pen, path);
                    }
                }

                float knob = trackHeight - 6 * scale;
                bool on = Checked != (RightToLeft == RightToLeft.Yes);
                float knobX = on ? track.Right - 3 * scale - knob : track.Left + 3 * scale;
                using (SolidBrush shadow = new SolidBrush(Color.FromArgb(70, 30, 26, 22)))
                {
                    g.FillEllipse(shadow, knobX, track.Top + 3 * scale + scale, knob, knob);
                }

                using (SolidBrush thumb = new SolidBrush(Palette.SheetBright))
                {
                    g.FillEllipse(thumb, knobX, track.Top + 3 * scale, knob, knob);
                }

                if (Focused && ShowFocusCues)
                {
                    RectangleF ring = RectangleF.Inflate(track, 3 * scale, 3 * scale);
                    using GraphicsPath outline = Rounded(ring, ring.Height / 2);
                    using Pen focus = new Pen(Palette.Accent, Math.Max(2f, 2.5f * scale));
                    g.DrawPath(focus, outline);
                }
            }
        }

        /// <summary>The ink circle with a step number.</summary>
        private sealed class StepNumber : Control
        {
            public StepNumber()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
                SetStyle(ControlStyles.Selectable, false);
                Size = new Size(27, 27);
                TabStop = false;
                AccessibleRole = AccessibleRole.None;
            }

            [System.ComponentModel.DefaultValue(0)]
            public int Number { get; set; }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Parent?.BackColor ?? Palette.Sheet);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush circle = new SolidBrush(Palette.Ink))
                {
                    e.Graphics.FillEllipse(circle, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                }

                TextRenderer.DrawText(e.Graphics, Number.ToString(System.Globalization.CultureInfo.InvariantCulture), Font, ClientRectangle, Palette.SheetBright,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        /// <summary>The display-language mark: a line globe beside the list. Clicking it opens the list; it is not a tab stop.</summary>
        private sealed class GlobeMark : Control
        {
            private bool hover;

            public GlobeMark()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                Size = new Size(30, 30);
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.Graphic;
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hover = true;
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hover = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Paper);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = DeviceDpi / 96f;
                if (hover)
                {
                    using SolidBrush wash = new SolidBrush(Palette.PaperDeep);
                    g.FillEllipse(wash, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                }

                float size = Math.Min(Width, Height) * 0.6f;
                RectangleF globe = new RectangleF((Width - size) / 2f, (Height - size) / 2f, size, size);
                using Pen pen = new Pen(hover ? Palette.Ink : Palette.InkSoft, Math.Max(1.2f, 1.5f * scale));
                float cx = globe.Left + globe.Width / 2f;
                float cy = globe.Top + globe.Height / 2f;
                g.DrawEllipse(pen, globe);
                g.DrawEllipse(pen, cx - globe.Width * 0.22f, globe.Top, globe.Width * 0.44f, globe.Height);
                g.DrawLine(pen, globe.Left, cy, globe.Right, cy);
                float lat = globe.Height * 0.27f;
                float half = (float)Math.Sqrt(Math.Max(0, (globe.Width / 2f) * (globe.Width / 2f) - lat * lat)) * 0.92f;
                g.DrawLine(pen, cx - half, cy - lat, cx + half, cy - lat);
                g.DrawLine(pen, cx - half, cy + lat, cx + half, cy + lat);
            }
        }

        /// <summary>Shows a shortcut as a row of key caps.</summary>
        private sealed class KeyCapsPanel : FlowLayoutPanel
        {
            public KeyCapsPanel()
            {
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                WrapContents = false;
                AccessibleRole = AccessibleRole.StaticText;
            }

            [System.ComponentModel.DefaultValue(null)]
            public Font? KeyFont { get; set; }

            public void SetKeys(IReadOnlyList<string> parts)
            {
                SuspendLayout();
                try
                {
                    while (Controls.Count > 0)
                    {
                        Control old = Controls[0];
                        Controls.RemoveAt(0);
                        old.Dispose();
                    }

                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (i > 0)
                        {
                            Controls.Add(new Label { Text = "+", AutoSize = true, Font = KeyFont, ForeColor = Palette.InkFaint, Margin = new Padding(1, 5, 1, 0), AccessibleRole = AccessibleRole.None });
                        }

                        Controls.Add(new KeyCap { Text = parts[i], Font = KeyFont, AccessibleRole = AccessibleRole.None });
                    }
                }
                finally
                {
                    ResumeLayout(true);
                }
            }
        }

        private sealed class KeyCap : Label
        {
            public KeyCap()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                AutoSize = true;
                UseMnemonic = false;
                Padding = new Padding(8, 3, 8, 6);
                Margin = new Padding(0);
                TextAlign = ContentAlignment.MiddleCenter;
                ForeColor = Palette.Ink;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                float scale = DeviceDpi / 96f;
                e.Graphics.Clear(Parent?.BackColor ?? Palette.Sheet);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float shadow = Math.Max(2f, 2.5f * scale);
                float radius = Math.Max(4f, 6f * scale);
                RectangleF face = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f - shadow);
                using (GraphicsPath under = Rounded(new RectangleF(0.5f, shadow + 0.5f, Width - 1.5f, Height - 1.5f - shadow), radius))
                using (SolidBrush underBrush = new SolidBrush(Palette.RuleStrong))
                {
                    e.Graphics.FillPath(underBrush, under);
                }

                using (GraphicsPath path = Rounded(face, radius))
                using (SolidBrush faceBrush = new SolidBrush(Palette.SheetBright))
                using (Pen pen = new Pen(Palette.Ink, Math.Max(1f, 1.2f * scale)))
                {
                    e.Graphics.FillPath(faceBrush, path);
                    e.Graphics.DrawPath(pen, path);
                }

                TextRenderer.DrawText(e.Graphics, Text, Font, Rectangle.Round(face), Palette.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        /// <summary>
        /// The recording mark from <see cref="RecordingIndicator"/> (same 46×26 drawing and motion), shown in step 2.
        /// The page never opens the microphone: a fixed loop of speech and pauses stands in for the input level, as in
        /// preview/press-key/indicator.js. It moves only while visible and Windows animations are on.
        /// </summary>
        private sealed class UsageMark : Control
        {
            private const float MarkWidth = RecordingIndicator.MarkWidth, MarkHeight = RecordingIndicator.MarkHeight;
            private const double LoopMs = 4400;
            private const int WM_SETTINGCHANGE = 0x001A;

            private static readonly double[,] Syllables =
            {
                { 1000, 260, .8 }, { 1300, 200, .55 }, { 1540, 320, .95 }, { 1900, 180, .6 }, { 2120, 280, .85 },
                { 2440, 300, .7 }, { 3300, 240, .9 }, { 3580, 300, .65 },
            };

            private readonly System.Windows.Forms.Timer frameTimer = new System.Windows.Forms.Timer { Interval = 33 };
            private readonly Stopwatch clock = new Stopwatch();
            private bool animate = RecordingIndicator.AnimationsEnabled();
            private float level;
            private double swingPhase;
            private double lastFrameMs;

            public UsageMark()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                Size = new Size(46, 26);
                AccessibleRole = AccessibleRole.Graphic;
                frameTimer.Tick += (_, _) => OnFrame();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                UpdateClock();
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                UpdateClock();
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == WM_SETTINGCHANGE)
                {
                    bool now = RecordingIndicator.AnimationsEnabled();
                    if (now != animate)
                    {
                        animate = now;
                        UpdateClock();
                        Invalidate();
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    frameTimer.Stop();
                    frameTimer.Dispose();
                    clock.Stop();
                }

                base.Dispose(disposing);
            }

            private void UpdateClock()
            {
                bool run = animate && Visible && IsHandleCreated && !IsDisposed;
                if (run && !frameTimer.Enabled)
                {
                    // Each start begins with a pause, so the quiet sway shows before the voice does.
                    clock.Restart();
                    lastFrameMs = 0;
                    level = 0f;
                    swingPhase = 0;
                    frameTimer.Start();
                }
                else if (!run && frameTimer.Enabled)
                {
                    frameTimer.Stop();
                    clock.Stop();
                    level = 0f;
                    swingPhase = 0;
                }
            }

            private void OnFrame()
            {
                if (!animate || !Visible || IsDisposed)
                {
                    UpdateClock();
                    return;
                }

                if (FindForm() is Form { WindowState: FormWindowState.Minimized })
                {
                    return;
                }

                double now = clock.Elapsed.TotalMilliseconds;
                double elapsed = Math.Clamp(now - lastFrameMs, 0, 100);
                lastFrameMs = now;
                RecordingIndicator.AdvanceSwing(SimulatedLevel(now), elapsed, ref level, ref swingPhase);
                Invalidate();
            }

            private static float SimulatedLevel(double ms)
            {
                double t = ms % LoopMs;
                for (int i = 0; i < Syllables.GetLength(0); i++)
                {
                    double start = Syllables[i, 0];
                    double length = Syllables[i, 1];
                    if (t >= start && t < start + length)
                    {
                        return (float)(Syllables[i, 2] * Math.Sin(Math.PI * (t - start) / length));
                    }
                }

                return 0f;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Palette.Sheet);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Min(Width / MarkWidth, Height / MarkHeight);
                g.TranslateTransform((Width - MarkWidth * scale) / 2f, (Height - MarkHeight * scale) / 2f);
                g.ScaleTransform(scale, scale);

                // The indicator's dark plate at 94% over the sheet.
                Color back = Parent?.BackColor ?? Palette.Sheet;
                Color plate = Color.FromArgb(
                    (int)(40 * 0.94 + back.R * 0.06),
                    (int)(45 * 0.94 + back.G * 0.06),
                    (int)(52 * 0.94 + back.B * 0.06));
                using (GraphicsPath path = Rounded(new RectangleF(0, 0, MarkWidth, MarkHeight), 7f))
                using (SolidBrush brush = new SolidBrush(plate))
                {
                    g.FillPath(brush, path);
                }

                RecordingIndicator.PaintRecording(g, clock.Elapsed.TotalMilliseconds, level, swingPhase, animate);
            }
        }
    }
}
