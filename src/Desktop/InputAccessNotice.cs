using System;
using System.Drawing;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    // Keep the target active for a manual paste. The transcript itself stays
    // out of the notification and is copied only by an explicit click.
    internal sealed class InputAccessNotice : Form
    {
        private readonly Timer expiry = new Timer { Interval = 15000 };

        internal static string CopyLabel => UiLanguage.Text("desktop.tray.copyLast", "最後の結果をコピー", "Copy last result");

        public InputAccessNotice(DictationResult result, Func<string, bool> copy)
        {
            Text = "KoeType";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = SystemColors.Window;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            RightToLeft = UiLanguage.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
            RightToLeftLayout = UiLanguage.IsRightToLeft;
            Rectangle screen = Screen.FromHandle(NativeMethods.GetForegroundWindow()).WorkingArea;
            Location = screen.Location;

            var layout = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
                Padding = new Padding(14, 10, 14, 12), Margin = Padding.Empty
            };
            var reason = new Label
            {
                Text = result.DisplayNote, UseMnemonic = false, AutoSize = true,
                Margin = new Padding(0, 0, 0, 10)
            };
            var button = new Button
            {
                Text = CopyLabel, UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Right,
                Padding = new Padding(8, 3, 8, 3), Margin = Padding.Empty, UseVisualStyleBackColor = true
            };
            button.Click += (_, _) =>
            {
                if (copy(result.Text)) Close();
                else button.Text = MainWindowText.Current.CopyFailed;
            };
            layout.Controls.Add(reason);
            layout.Controls.Add(button);
            Controls.Add(layout);
            Load += (_, _) =>
            {
                int inset = LogicalToDeviceUnits(16);
                reason.MaximumSize = new Size(Math.Min(LogicalToDeviceUnits(320), screen.Width - 5 * inset), 0);
                Location = new Point(screen.Right - Width - inset, screen.Bottom - Height - inset);
            };
            expiry.Tick += (_, _) => Close();
            expiry.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= NativeMethods.WS_EX_NOACTIVATE;
                return parameters;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) expiry.Dispose();
            base.Dispose(disposing);
        }
    }
}
