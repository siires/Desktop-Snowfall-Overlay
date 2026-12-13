using System;
using System.Drawing;

namespace DesktopSnowfallOverlay.Desktop
{
    public sealed class MonitorSurfaceInfo
    {
        public IntPtr Handle { get; set; }
        public string DeviceName { get; set; }
        public Rectangle Bounds { get; set; }
        public Rectangle WorkingArea { get; set; }
        public bool IsPrimary { get; set; }

        /// <summary>
        /// Y coordinate in monitor-local pixels where bottom snow accumulates.
        /// Sits along the top edge of the bottom taskbar (or bottom of screen if taskbar is auto-hide/elsewhere).
        /// </summary>
        public int SnowFloorLocalY
        {
            get
            {
                int localFloor = WorkingArea.Bottom - Bounds.Top;
                if (localFloor <= 0 || localFloor > Bounds.Height)
                    return Bounds.Height;
                return localFloor;
            }
        }
    }

    public struct DesktopIconInfo
    {
        public int Index;
        /// <summary>
        /// Virtual-screen rectangle of the icon image (LVIR_ICON).
        /// </summary>
        public Rectangle ScreenBounds;
        /// <summary>
        /// True when the top edge of the icon is not covered by another visible application window.
        /// </summary>
        public bool IsVisibleOnDesktop;
    }

    public sealed class RunningAppWindowInfo
    {
        public string ProcessName { get; set; }
        public string SampleTitle { get; set; }
    }
}
