using System;
using System.Drawing;
using System.Windows.Forms;
using DesktopSnowfallOverlay.Interop;

namespace DesktopSnowfallOverlay.Overlay
{
    internal sealed class OverlayWindow : NativeWindow, IDisposable
    {
        public event Action DisplayChanged;

        public OverlayWindow(Rectangle bounds)
        {
            var cp = new CreateParams
            {
                Caption = "DesktopSnowfallOverlayWindow",
                X = bounds.Left,
                Y = bounds.Top,
                Width = Math.Max(1, bounds.Width),
                Height = Math.Max(1, bounds.Height),
                Style = Win32Native.WS_POPUP,
                ExStyle =
                    Win32Native.WS_EX_LAYERED |
                    Win32Native.WS_EX_TRANSPARENT |
                    Win32Native.WS_EX_TOPMOST |
                    Win32Native.WS_EX_TOOLWINDOW |
                    Win32Native.WS_EX_NOACTIVATE
            };

            CreateHandle(cp);
            Win32Native.ShowWindow(Handle, Win32Native.SW_SHOWNOACTIVATE);
            EnsureTopMost();
        }

        public void EnsureTopMost()
        {
            if (Handle == IntPtr.Zero) return;
            Win32Native.SetWindowPos(
                Handle,
                Win32Native.HWND_TOPMOST,
                0, 0, 0, 0,
                Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOOWNERZORDER);
        }

        public void SetBounds(Rectangle bounds)
        {
            if (Handle == IntPtr.Zero) return;
            Win32Native.SetWindowPos(
                Handle,
                Win32Native.HWND_TOPMOST,
                bounds.Left,
                bounds.Top,
                Math.Max(1, bounds.Width),
                Math.Max(1, bounds.Height),
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOOWNERZORDER);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Win32Native.WM_NCHITTEST:
                    m.Result = new IntPtr(Win32Native.HTTRANSPARENT);
                    return;

                case Win32Native.WM_MOUSEACTIVATE:
                    m.Result = new IntPtr(Win32Native.MA_NOACTIVATE);
                    return;

                case Win32Native.WM_ERASEBKGND:
                    m.Result = new IntPtr(1);
                    return;

                case Win32Native.WM_DISPLAYCHANGE:
                case Win32Native.WM_DPICHANGED:
                    DisplayChanged?.Invoke();
                    break;
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
