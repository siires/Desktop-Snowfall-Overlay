using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace DesktopSnowfallOverlay.UI
{
    internal static class TrayIconFactory
    {
        public static Icon CreateSnowflakeIcon(int size = 32)
        {
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                float cx = size * 0.5f;
                float cy = size * 0.5f;
                float r = size * 0.39f;

                using (var bgBrush = new SolidBrush(Color.FromArgb(225, 28, 42, 62)))
                {
                    g.FillEllipse(bgBrush, 1, 1, size - 2, size - 2);
                }

                using (var pen = new Pen(Color.FromArgb(245, 250, 255), Math.Max(1.6f, size * 0.075f)))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;

                    for (int k = 0; k < 6; k++)
                    {
                        double a = k * (Math.PI / 3.0) - Math.PI / 2.0;
                        float x2 = cx + (float)(Math.Cos(a) * r);
                        float y2 = cy + (float)(Math.Sin(a) * r);
                        g.DrawLine(pen, cx, cy, x2, y2);

                        // Small side branches
                        float bx = cx + (float)(Math.Cos(a) * r * 0.58f);
                        float by = cy + (float)(Math.Sin(a) * r * 0.58f);
                        float br = r * 0.28f;
                        double aLeft = a - 0.62;
                        double aRight = a + 0.62;
                        g.DrawLine(pen, bx, by, bx + (float)(Math.Cos(aLeft) * br), by + (float)(Math.Sin(aLeft) * br));
                        g.DrawLine(pen, bx, by, bx + (float)(Math.Cos(aRight) * br), by + (float)(Math.Sin(aRight) * br));
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
    }
}
