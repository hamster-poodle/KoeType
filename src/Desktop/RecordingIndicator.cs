using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KoeType.Desktop;

/// <summary>What the indicator is telling the user.</summary>
internal enum IndicatorMode
{
    /// <summary>A recording is open: a glowing red lamp and a microphone with sound waves.</summary>
    Recording,
    /// <summary>The recording is confirmed but the text is not handed to the input yet: a small spinner.</summary>
    Processing,
}

/// <summary>
/// A click-through, never-activated status mark. Shows a recording lamp while a recording is open and,
/// only when the caller decides the hand-off is noticeably slow, a spinner at the same place.
/// </summary>
internal sealed class RecordingIndicator : Form
{
    // One frame clock for both modes. It only runs while visible and Windows animations are on.
    private const int FrameInterval = 33;
    private const double PulsePeriodMs = 1500, SpinPeriodMs = 900;

    // The microphone head sways left and right on its stand: gently when quiet, wider and quicker with voice.
    // Same values as the web preview's indicator.js.
    private const double SwingQuietPeriodMs = 1300, SwingLoudPeriodMs = 760;
    private const float SwingQuietDegrees = 12f, SwingLoudDegrees = 22f;
    private const double LevelAttackMs = 50, LevelReleaseMs = 260;

    private readonly Timer frameTimer = new Timer { Interval = FrameInterval };
    private readonly Stopwatch clock = new Stopwatch();
    private float scale = 1f;
    private bool animate = true;
    private Rectangle placement;
    private Func<float>? readLevel;
    private float level;
    private double swingPhase;
    private double lastFrameMs;

    public RecordingIndicator()
    {
        Mode = IndicatorMode.Recording;
        Text = "KoeType — " + ModeName(Mode);
        AccessibleName = Text;
        AccessibleRole = AccessibleRole.Graphic;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(40, 45, 52);
        // Together with WS_EX_TRANSPARENT, a layered window passes clicks to other apps too.
        Opacity = 0.94;
        DoubleBuffered = true;
        frameTimer.Tick += (_, _) => OnFrame();
        UiLanguage.Changed += OnUiLanguageChanged;
    }

    /// <summary>The state the mark currently shows, or would show when made visible again.</summary>
    public IndicatorMode Mode { get; private set; }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW
                | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT;
            return parameters;
        }
    }

    /// <summary>
    /// Shows the mark at bounds computed by <see cref="IndicatorPlacement"/> for the given monitor scale.
    /// Calling it again with another mode switches the drawing in place; <see cref="Control.Hide"/> ends it.
    /// </summary>
    /// <param name="readInputLevel">
    /// Recording only: called on the UI thread once per animation frame for the current input level, 0 (silence)
    /// to 1 (loud speech). Each call replaces the previous reader; Processing, <see cref="Control.Hide"/> and
    /// disposal release it. Without a reader, or with animations off, the mark never calls anything.
    /// </param>
    public void ShowAt(Rectangle bounds, float monitorScale, IndicatorMode mode = IndicatorMode.Recording, Func<float>? readInputLevel = null)
    {
        if (IsDisposed) return;
        scale = monitorScale;
        placement = bounds;
        if (mode != Mode || !Visible)
        {
            clock.Restart();
            lastFrameMs = 0;
            level = 0f;
            swingPhase = 0;
        }
        readLevel = mode == IndicatorMode.Recording ? readInputLevel : null;
        SetMode(mode);
        animate = AnimationsEnabled();
        if (Bounds != bounds)
            Bounds = bounds;
        Show();
        if (Bounds != placement)
            Bounds = placement;
        UpdateClock();
        Invalidate();
    }

    private void SetMode(IndicatorMode mode)
    {
        if (mode == Mode) return;
        Mode = mode;
        // Screen readers only hear about it when the state actually changes.
        Text = "KoeType — " + ModeName(mode);
        AccessibleName = Text;
        if (IsHandleCreated)
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
    }

    private void UpdateClock()
    {
        bool run = animate && Visible && !IsDisposed;
        if (run && !frameTimer.Enabled)
        {
            if (!clock.IsRunning) clock.Start();
            frameTimer.Start();
        }
        else if (!run && frameTimer.Enabled)
        {
            frameTimer.Stop();
        }
        if (!run) clock.Stop();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
        {
            readLevel = null;
            level = 0f;
        }
        UpdateClock();
    }

    private void OnFrame()
    {
        if (!animate || !Visible || IsDisposed) return;
        double now = clock.Elapsed.TotalMilliseconds;
        double elapsed = Math.Clamp(now - lastFrameMs, 0, 100);
        lastFrameMs = now;
        if (Mode == IndicatorMode.Recording)
        {
            AdvanceSwing(ReadInputLevel(), elapsed, ref level, ref swingPhase);
        }
        Invalidate();
    }

    private float ReadInputLevel()
    {
        var reader = readLevel;
        if (reader == null) return 0f;
        try
        {
            float value = reader();
            return float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
        }
        catch (Exception)
        {
            // A failing source must not break the mark; it keeps the quiet sway instead.
            readLevel = null;
            return 0f;
        }
    }

    internal static void AdvanceSwing(float target, double elapsed, ref float level, ref double phase)
    {
        double settle = target > level ? LevelAttackMs : LevelReleaseMs;
        level += (float)((target - level) * (1 - Math.Exp(-elapsed / settle)));
        double period = SwingQuietPeriodMs + (SwingLoudPeriodMs - SwingQuietPeriodMs) * level;
        phase = (phase + Math.Tau * elapsed / period) % Math.Tau;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // "Show animations in Windows" can be switched while the mark is on screen.
        if (m.Msg == WM_SETTINGCHANGE && Visible)
        {
            bool now = AnimationsEnabled();
            if (now != animate)
            {
                animate = now;
                UpdateClock();
                Invalidate();
            }
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // Size is already chosen for the target monitor; Windows' suggested rectangle would scale it twice.
        e.Cancel = true;
        base.OnDpiChanged(e);
        if (!placement.IsEmpty && Bounds != placement)
            Bounds = placement;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.TryRoundCorners(Handle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UiLanguage.Changed -= OnUiLanguageChanged;
            readLevel = null;
            frameTimer.Stop();
            frameTimer.Dispose();
            clock.Stop();
        }
        base.Dispose(disposing);
    }

    // Drawn without text so the mark reads the same in every language. Coordinates are in a
    // 46×26 logical box and match the same mark in the interactive guide.
    internal const float MarkWidth = 46f, MarkHeight = 26f;
    private const float LampX = 10.5f, LampY = 13f;
    private const float SpinX = 23f, SpinY = 13f, SpinRadius = 6.5f, SpinSweep = 100f;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform((ClientSize.Width - MarkWidth * scale) / 2f, (ClientSize.Height - MarkHeight * scale) / 2f);
        g.ScaleTransform(scale, scale);

        if (Mode == IndicatorMode.Processing)
            PaintProcessing(g);
        else
            PaintRecording(g, clock.Elapsed.TotalMilliseconds, level, swingPhase, animate);
    }

    /// <summary>The active overlay and the settings illustration use the same microphone, lamp and sound waves.</summary>
    internal static void PaintRecording(Graphics g, double milliseconds, float level, double phase, bool animate)
    {
        // Start halfway up the pulse: the light and the waves are visible even on a quick tap.
        float pulse = (float)((1 + Math.Sin(Math.Tau * (milliseconds % PulsePeriodMs) / PulsePeriodMs)) / 2);
        float halo = animate ? 6f + 3f * pulse : 6f;
        float core = animate ? 3.5f + 1.5f * pulse : 4f;
        int glowAlpha = animate ? 55 + (int)(53 * pulse) : 55;
        using (var glow = new SolidBrush(Color.FromArgb(glowAlpha, 255, 83, 99)))
            g.FillEllipse(glow, LampX - halo, LampY - halo, halo * 2, halo * 2);
        float swing = animate ? (SwingQuietDegrees + (SwingLoudDegrees - SwingQuietDegrees) * level) * (float)Math.Sin(phase) : 0f;
        if (animate)
        {
            using var rim = new Pen(Color.FromArgb(95 + (int)(112 * pulse), 255, 143, 154), 1.15f);
            g.DrawEllipse(rim, LampX - halo, LampY - halo, halo * 2, halo * 2);
            DrawSoundWaves(g, pulse, level, swing);
        }

        Color coreColor = animate
            ? Color.FromArgb(255, 87 + (int)(38 * pulse), 96 + (int)(28 * pulse))
            : Color.FromArgb(255, 108, 108);
        using (var lamp = new SolidBrush(coreColor))
            g.FillEllipse(lamp, LampX - core, LampY - core, core * 2, core * 2);

        GraphicsState saved = g.Save();
        g.TranslateTransform(-0.75f, 0f);
        using var pen = new Pen(Color.White, 1.75f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        // The stand stays put; the head turns where the cradle meets it.
        g.DrawLine(pen, PivotX, PivotY, PivotX, 21f);
        g.DrawLine(pen, 27f, 21f, 33f, 21f);
        g.TranslateTransform(PivotX, PivotY);
        g.RotateTransform(swing);
        g.TranslateTransform(-PivotX, -PivotY);
        DrawMicrophoneHead(g, pen);
        g.Restore(saved);
    }

    private const float PivotX = 30f, PivotY = 18f;

    private static void DrawSoundWaves(Graphics g, float pulse, float level, float swingDegrees)
    {
        double radians = swingDegrees * Math.PI / 180;
        // Right tip of the cradle is (5, -7.5) relative to the hinge; leave room when it tilts.
        float lean = (float)Math.Max(0, 5 * (Math.Cos(radians) - 1) + 7.5 * Math.Sin(radians));
        float offset = lean + 0.6f * pulse + 1.1f * level;
        int inner = (int)(255 * Math.Min(1f, 0.25f + 0.2f * pulse + 0.55f * level));
        int outer = (int)(255 * Math.Min(1f, 0.06f + 0.1f * pulse + 0.84f * level));
        using var wave = new Pen(Color.FromArgb(inner, 255, 246, 235), 1.5f + 0.35f * level)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawBezier(wave, 35.4f + offset, 8.4f, 37.3f + offset, 10.2f, 37.3f + offset, 13.8f, 35.4f + offset, 15.6f);
        wave.Color = Color.FromArgb(outer, 255, 246, 235);
        g.DrawBezier(wave, 38.1f + offset, 6.5f, 41.5f + offset, 9.3f, 41.5f + offset, 14.7f, 38.1f + offset, 17.5f);
    }

    private static void DrawMicrophoneHead(Graphics g, Pen pen)
    {
        using var white = new SolidBrush(Color.White);
        using (var body = new GraphicsPath())
        {
            body.AddArc(26.5f, 4f, 7f, 7f, 180f, 180f);
            body.AddArc(26.5f, 8f, 7f, 7f, 0f, 180f);
            body.CloseFigure();
            g.FillPath(white, body);
        }

        using var grille = new Pen(Color.FromArgb(55, 61, 69), 1.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(grille, 28.6f, 7.7f, 31.4f, 7.7f);
        g.DrawLine(grille, 28.6f, 10.2f, 31.4f, 10.2f);

        using var cradle = new GraphicsPath();
        cradle.AddLine(35f, 10.5f, 35f, 13f);
        cradle.AddArc(25f, 8f, 10f, 10f, 0f, 180f);
        cradle.AddLine(25f, 13f, 25f, 10.5f);
        g.DrawPath(pen, cradle);
    }

    private void PaintProcessing(Graphics g)
    {
        if (!animate)
        {
            // Still form: three dots, clearly unlike the microphone and lamp.
            using var dot = new SolidBrush(Color.White);
            foreach (float x in new[] { 17f, 23f, 29f })
                g.FillEllipse(dot, x - 1.75f, SpinY - 1.75f, 3.5f, 3.5f);
            return;
        }

        var box = new RectangleF(SpinX - SpinRadius, SpinY - SpinRadius, SpinRadius * 2, SpinRadius * 2);
        using (var track = new Pen(Color.FromArgb(56, 255, 255, 255), 2f))
            g.DrawEllipse(track, box);
        float start = (float)(360 * (clock.Elapsed.TotalMilliseconds % SpinPeriodMs) / SpinPeriodMs) - 90f;
        using var arc = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(arc, box, start, SpinSweep);
    }

    private static string ModeName(IndicatorMode mode)
    {
        // Only the window name and screen-reader label are localized; the visible mark has no text.
        return mode == IndicatorMode.Processing
            ? UiLanguage.Text("desktop.indicator.processing", "処理中", "Processing")
            : UiLanguage.Text("desktop.indicator.recording", "録音中", "Recording");
    }

    private void OnUiLanguageChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnUiLanguageChanged(sender, e)));
            return;
        }

        Text = "KoeType — " + ModeName(Mode);
        AccessibleName = Text;
        if (IsHandleCreated && Visible)
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
    }

    private const int WM_SETTINGCHANGE = 0x001A;
    private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);

    /// <summary>Follows "Show animations in Windows"; when off, both modes use a still drawing.</summary>
    internal static bool AnimationsEnabled()
    {
        try
        {
            return !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool enabled, 0) || enabled;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
