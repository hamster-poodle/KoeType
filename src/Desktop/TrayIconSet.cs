using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace KoeType.Desktop
{
    /// <summary>Microphone icons drawn at runtime: colour shows the state.</summary>
    internal sealed class TrayIconSet : IDisposable
    {
        public static readonly Color IdleColor = Color.FromArgb(58, 74, 92);
        public static readonly Color RecordingColor = Color.FromArgb(206, 62, 62);
        public static readonly Color WarningColor = Color.FromArgb(120, 128, 136);

        public TrayIconSet()
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            Idle = Create(size, IdleColor, false);
            Recording = Create(size, RecordingColor, false);
            Warning = Create(size, WarningColor, true);
            AppIcon = Create(Math.Max(32, SystemInformation.IconSize.Width), IdleColor, false);
        }

        public Icon Idle { get; }

        public Icon Recording { get; }


        public Icon Warning { get; }

        public Icon AppIcon { get; }

        public void Dispose()
        {
            Idle.Dispose();
            Recording.Dispose();
            Warning.Dispose();
            AppIcon.Dispose();
        }

        private static Icon Create(int size, Color background, bool badge)
        {
            using Bitmap bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float s = size / 32f;

                using (SolidBrush fill = new SolidBrush(background))
                {
                    g.FillEllipse(fill, 0.5f * s, 0.5f * s, 31f * s, 31f * s);
                }

                using (SolidBrush white = new SolidBrush(Color.White))
                using (GraphicsPath capsule = RoundedRect(new RectangleF(12.5f * s, 5.5f * s, 7f * s, 13f * s), 3.5f * s))
                {
                    g.FillPath(white, capsule);
                }

                using (Pen pen = new Pen(Color.White, Math.Max(1.5f, 2f * s)))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, 9f * s, 8f * s, 14f * s, 13.5f * s, 0f, 180f);
                    g.DrawLine(pen, 16f * s, 21.5f * s, 16f * s, 25.5f * s);
                    g.DrawLine(pen, 12f * s, 25.5f * s, 20f * s, 25.5f * s);
                }

                if (badge)
                {
                    using SolidBrush orange = new SolidBrush(Color.FromArgb(232, 140, 30));
                    g.FillEllipse(orange, 20f * s, 0f, 12f * s, 12f * s);
                }
            }

            IntPtr handle = bitmap.GetHicon();
            try
            {
                using Icon temporary = Icon.FromHandle(handle);
                return (Icon)temporary.Clone();
            }
            finally
            {
                NativeMethods.DestroyIcon(handle);
            }
        }

        internal static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
