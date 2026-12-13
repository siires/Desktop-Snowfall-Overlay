using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Interop;

namespace DesktopSnowfallOverlay.Desktop
{
    public sealed class DesktopMonitorService : IDisposable
    {
        private struct TopWindowEntry
        {
            public Rectangle Bounds;
            public string ProcessName;
            public bool IsShellSystemWindow;
        }

        private IntPtr _listViewHwnd = IntPtr.Zero;
        private IntPtr _defViewHwnd = IntPtr.Zero;
        private IntPtr _desktopRootHwnd = IntPtr.Zero;

        private IntPtr _explorerProcess = IntPtr.Zero;
        private uint _explorerPid = 0;
        private IntPtr _remoteRectPtr = IntPtr.Zero;
        private IntPtr _localRectPtr = IntPtr.Zero;

        private readonly List<TopWindowEntry> _zOrderWindows = new List<TopWindowEntry>(32);
        private readonly List<Rectangle> _occludingWindows = new List<Rectangle>(32);
        private readonly HashSet<IntPtr> _ignoredHandles = new HashSet<IntPtr>();
        private readonly StringBuilder _classNameBuffer = new StringBuilder(128);
        private readonly StringBuilder _titleBuffer = new StringBuilder(256);
        private readonly Dictionary<uint, string> _pidNameCache = new Dictionary<uint, string>();
        private readonly uint _currentPid = (uint)Process.GetCurrentProcess().Id;

        private static readonly HashSet<string> ShellWindowClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Progman",
            "WorkerW",
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland",
            "Windows.UI.Core.CoreWindow",
            "EdgeUiInputTopWndClass",
            "EdgeUiInputWndClass",
            "ForegroundStaging",
            "Shell_InputSwitchTopLevelWindow"
        };

        public int LastDetectedIconCount { get; private set; }
        public int LastVisibleIconCount { get; private set; }
        public string LastIconDiagnostics { get; private set; } = "Initializing...";

        public DesktopMonitorService()
        {
            _localRectPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Win32Native.RECT)));
        }

        public void SetOverlayWindowHandles(IEnumerable<IntPtr> handles)
        {
            _ignoredHandles.Clear();
            if (handles == null) return;
            foreach (var h in handles)
            {
                if (h != IntPtr.Zero)
                    _ignoredHandles.Add(h);
            }
        }

        public List<MonitorSurfaceInfo> GetMonitors()
        {
            var monitors = new List<MonitorSurfaceInfo>();
            try
            {
                Win32Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                    (IntPtr hMonitor, IntPtr hdcMonitor, ref Win32Native.RECT lprcMonitor, IntPtr dwData) =>
                    {
                        var info = new Win32Native.MONITORINFOEX();
                        info.cbSize = (uint)Marshal.SizeOf(typeof(Win32Native.MONITORINFOEX));
                        if (Win32Native.GetMonitorInfo(hMonitor, ref info))
                        {
                            monitors.Add(new MonitorSurfaceInfo
                            {
                                Handle = hMonitor,
                                DeviceName = info.szDevice,
                                Bounds = Rectangle.FromLTRB(
                                    info.rcMonitor.Left,
                                    info.rcMonitor.Top,
                                    info.rcMonitor.Right,
                                    info.rcMonitor.Bottom),
                                WorkingArea = Rectangle.FromLTRB(
                                    info.rcWork.Left,
                                    info.rcWork.Top,
                                    info.rcWork.Right,
                                    info.rcWork.Bottom),
                                IsPrimary = (info.dwFlags & Win32Native.MONITORINFOF_PRIMARY) != 0
                            });
                        }
                        return true;
                    },
                    IntPtr.Zero);
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Failed to enumerate monitors.", ex);
            }

            monitors.Sort((a, b) =>
            {
                if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
                int cmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
                return cmp != 0 ? cmp : a.Bounds.Top.CompareTo(b.Bounds.Top);
            });

            return monitors;
        }

        public void PollWindowCutouts(AppSettings settings, List<Rectangle> cutoutRects)
        {
            cutoutRects.Clear();
            try
            {
                CollectZOrderWindows();
                BuildCutoutRects(settings, _zOrderWindows, cutoutRects);
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Error polling window cutouts.", ex);
            }
        }

        public void PollDesktopIcons(List<DesktopIconInfo> target)
        {
            target.Clear();

            try
            {
                if (!EnsureDesktopListView())
                {
                    LastDetectedIconCount = 0;
                    LastVisibleIconCount = 0;
                    LastIconDiagnostics = "Desktop ListView not found";
                    return;
                }

                if (!Win32Native.IsWindowVisible(_defViewHwnd) || !Win32Native.IsWindowVisible(_listViewHwnd))
                {
                    LastDetectedIconCount = 0;
                    LastVisibleIconCount = 0;
                    LastIconDiagnostics = "Desktop icons hidden";
                    return;
                }

                int count = Win32Native.SendMessage(_listViewHwnd, Win32Native.LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
                if (count <= 0)
                {
                    LastDetectedIconCount = 0;
                    LastVisibleIconCount = 0;
                    LastIconDiagnostics = "0 icons on desktop";
                    return;
                }

                if (count > 512)
                    count = 512;

                if (!EnsureRemoteBuffer())
                {
                    LastDetectedIconCount = count;
                    LastVisibleIconCount = 0;
                    LastIconDiagnostics = "Cannot access explorer process";
                    return;
                }

                CollectZOrderWindows();

                var origin = new Win32Native.POINT(0, 0);
                Win32Native.ClientToScreen(_listViewHwnd, ref origin);

                int rectSize = Marshal.SizeOf(typeof(Win32Native.RECT));
                UIntPtr bytesWritten;
                UIntPtr bytesRead;
                int visibleCount = 0;

                for (int i = 0; i < count; i++)
                {
                    var queryRect = new Win32Native.RECT
                    {
                        Left = Win32Native.LVIR_ICON,
                        Top = 0,
                        Right = 0,
                        Bottom = 0
                    };
                    Marshal.StructureToPtr(queryRect, _localRectPtr, false);

                    if (!Win32Native.WriteProcessMemory(_explorerProcess, _remoteRectPtr, _localRectPtr, (UIntPtr)rectSize, out bytesWritten))
                    {
                        ResetRemoteProcess();
                        LastIconDiagnostics = "WriteProcessMemory failed";
                        return;
                    }

                    IntPtr ok = Win32Native.SendMessage(_listViewHwnd, Win32Native.LVM_GETITEMRECT, (IntPtr)i, _remoteRectPtr);
                    if (ok == IntPtr.Zero)
                        continue;

                    if (!Win32Native.ReadProcessMemory(_explorerProcess, _remoteRectPtr, _localRectPtr, (UIntPtr)rectSize, out bytesRead))
                    {
                        ResetRemoteProcess();
                        LastIconDiagnostics = "ReadProcessMemory failed";
                        return;
                    }

                    var itemRect = Marshal.PtrToStructure<Win32Native.RECT>(_localRectPtr);
                    int w = itemRect.Right - itemRect.Left;
                    int h = itemRect.Bottom - itemRect.Top;
                    if (w <= 4 || h <= 4)
                        continue;

                    var screenRect = new Rectangle(
                        origin.X + itemRect.Left,
                        origin.Y + itemRect.Top,
                        w,
                        h);

                    bool visible = !IsIconTopOccluded(screenRect);
                    if (visible) visibleCount++;

                    target.Add(new DesktopIconInfo
                    {
                        Index = i,
                        ScreenBounds = screenRect,
                        IsVisibleOnDesktop = visible
                    });
                }

                LastDetectedIconCount = target.Count;
                LastVisibleIconCount = visibleCount;
                LastIconDiagnostics = string.Format("{0} icons ({1} visible)", target.Count, visibleCount);
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Error polling desktop icons.", ex);
                LastIconDiagnostics = "Icon poll error";
                ResetRemoteProcess();
            }
        }

        public static List<RunningAppWindowInfo> GetRunningWindowedApps()
        {
            var byProcess = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var cls = new StringBuilder(128);
            var title = new StringBuilder(256);
            uint selfPid = (uint)Process.GetCurrentProcess().Id;

            Win32Native.EnumWindows((hwnd, _) =>
            {
                if (!Win32Native.IsWindowVisible(hwnd))
                    return true;

                int cloaked;
                if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
                if ((exStyle & Win32Native.WS_EX_TOOLWINDOW) != 0)
                    return true;

                cls.Clear();
                Win32Native.GetClassName(hwnd, cls, cls.Capacity);
                string className = cls.ToString();
                if (ShellWindowClasses.Contains(className))
                    return true;

                int tlen = Win32Native.GetWindowTextLength(hwnd);
                if (tlen <= 0)
                    return true;

                uint pid;
                Win32Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == selfPid)
                    return true;

                Win32Native.RECT r;
                if (!GetVisibleWindowBounds(hwnd, out r) || (r.Right - r.Left) < 40 || (r.Bottom - r.Top) < 40)
                    return true;

                string procName = ResolveProcessNameStatic(pid);
                if (string.IsNullOrEmpty(procName))
                    return true;

                if (!byProcess.ContainsKey(procName))
                {
                    title.Clear();
                    Win32Native.GetWindowText(hwnd, title, title.Capacity);
                    byProcess[procName] = title.ToString();
                }

                return true;
            }, IntPtr.Zero);

            var result = new List<RunningAppWindowInfo>(byProcess.Count);
            foreach (var kv in byProcess)
            {
                result.Add(new RunningAppWindowInfo
                {
                    ProcessName = kv.Key,
                    SampleTitle = kv.Value
                });
            }

            result.Sort((a, b) => string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        internal static void BuildCutoutRects(
            AppSettings settings,
            IReadOnlyList<TopWindowEntryPreview> windowsTopToBottom,
            List<Rectangle> outputCutouts)
        {
            outputCutouts.Clear();
            // Walk bottom-to-top: InFrontOfSnow adds cutout, BehindSnow carves it back out.
            for (int i = windowsTopToBottom.Count - 1; i >= 0; i--)
            {
                var win = windowsTopToBottom[i];
                if (win.IsInFrontOfSnow)
                {
                    AddRectDisjoint(outputCutouts, win.Bounds);
                }
                else
                {
                    SubtractRectFromAll(outputCutouts, win.Bounds);
                }
            }
        }

        internal struct TopWindowEntryPreview
        {
            public Rectangle Bounds { get; set; }
            public bool IsInFrontOfSnow { get; set; }
        }

        private void BuildCutoutRects(AppSettings settings, List<TopWindowEntry> windowsTopToBottom, List<Rectangle> outputCutouts)
        {
            outputCutouts.Clear();
            for (int i = windowsTopToBottom.Count - 1; i >= 0; i--)
            {
                var win = windowsTopToBottom[i];
                if (win.IsShellSystemWindow)
                    continue;

                bool inFront = settings.IsProcessInFrontOfSnow(win.ProcessName);
                if (inFront)
                {
                    AddRectDisjoint(outputCutouts, win.Bounds);
                }
                else
                {
                    SubtractRectFromAll(outputCutouts, win.Bounds);
                }
            }
        }

        private static void AddRectDisjoint(List<Rectangle> list, Rectangle add)
        {
            if (add.Width <= 0 || add.Height <= 0) return;
            // Subtract existing rects first or simply subtract `add` then append `add` so list stays disjoint
            SubtractRectFromAll(list, add);
            list.Add(add);
        }

        private static void SubtractRectFromAll(List<Rectangle> list, Rectangle sub)
        {
            if (sub.Width <= 0 || sub.Height <= 0 || list.Count == 0) return;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                Rectangle r = list[i];
                if (!r.IntersectsWith(sub))
                    continue;

                Rectangle inter = Rectangle.Intersect(r, sub);
                if (inter.Width <= 0 || inter.Height <= 0)
                    continue;

                list.RemoveAt(i);

                // Top strip
                if (inter.Top > r.Top)
                {
                    list.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, inter.Top));
                }
                // Bottom strip
                if (inter.Bottom < r.Bottom)
                {
                    list.Add(Rectangle.FromLTRB(r.Left, inter.Bottom, r.Right, r.Bottom));
                }
                // Left strip (between inter.Top and inter.Bottom)
                if (inter.Left > r.Left)
                {
                    list.Add(Rectangle.FromLTRB(r.Left, inter.Top, inter.Left, inter.Bottom));
                }
                // Right strip (between inter.Top and inter.Bottom)
                if (inter.Right < r.Right)
                {
                    list.Add(Rectangle.FromLTRB(inter.Right, inter.Top, r.Right, inter.Bottom));
                }
            }
        }

        private bool EnsureDesktopListView()
        {
            if (_listViewHwnd != IntPtr.Zero &&
                Win32Native.IsWindowVisible(_listViewHwnd) &&
                Win32Native.GetWindowThreadProcessId(_listViewHwnd, out _) != 0)
            {
                return true;
            }

            _listViewHwnd = IntPtr.Zero;
            _defViewHwnd = IntPtr.Zero;
            _desktopRootHwnd = IntPtr.Zero;

            // 1. Try GetShellWindow()
            IntPtr shell = Win32Native.GetShellWindow();
            if (TryFindUnderParent(shell))
                return true;

            // 2. Try Progman directly and nested children (Win11 24H2+)
            IntPtr progman = Win32Native.FindWindow("Progman", null);
            if (TryFindUnderParent(progman) || TryFindInChildren(progman))
                return true;

            // 3. Try WorkerW top-level windows
            IntPtr foundRoot = IntPtr.Zero;
            IntPtr foundDefView = IntPtr.Zero;
            IntPtr foundListView = IntPtr.Zero;

            Win32Native.EnumWindows((hwnd, lParam) =>
            {
                _classNameBuffer.Clear();
                Win32Native.GetClassName(hwnd, _classNameBuffer, _classNameBuffer.Capacity);
                if (_classNameBuffer.ToString() == "WorkerW")
                {
                    IntPtr defView = Win32Native.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (defView != IntPtr.Zero)
                    {
                        IntPtr lv = Win32Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                        if (lv != IntPtr.Zero)
                        {
                            foundRoot = hwnd;
                            foundDefView = defView;
                            foundListView = lv;
                            return false;
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (foundListView != IntPtr.Zero)
            {
                _desktopRootHwnd = foundRoot;
                _defViewHwnd = foundDefView;
                _listViewHwnd = foundListView;
                return true;
            }

            return false;
        }

        private bool TryFindUnderParent(IntPtr parent)
        {
            if (parent == IntPtr.Zero) return false;
            IntPtr defView = Win32Native.FindWindowEx(parent, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero) return false;
            IntPtr lv = Win32Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            if (lv == IntPtr.Zero) return false;

            _desktopRootHwnd = parent;
            _defViewHwnd = defView;
            _listViewHwnd = lv;
            return true;
        }

        private bool TryFindInChildren(IntPtr parent)
        {
            if (parent == IntPtr.Zero) return false;
            IntPtr foundDefView = IntPtr.Zero;
            IntPtr foundListView = IntPtr.Zero;

            Win32Native.EnumChildWindows(parent, (child, _) =>
            {
                _classNameBuffer.Clear();
                Win32Native.GetClassName(child, _classNameBuffer, _classNameBuffer.Capacity);
                if (_classNameBuffer.ToString() == "SHELLDLL_DefView")
                {
                    IntPtr lv = Win32Native.FindWindowEx(child, IntPtr.Zero, "SysListView32", null);
                    if (lv != IntPtr.Zero)
                    {
                        foundDefView = child;
                        foundListView = lv;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (foundListView != IntPtr.Zero)
            {
                _desktopRootHwnd = parent;
                _defViewHwnd = foundDefView;
                _listViewHwnd = foundListView;
                return true;
            }

            return false;
        }

        private bool EnsureRemoteBuffer()
        {
            uint pid;
            Win32Native.GetWindowThreadProcessId(_listViewHwnd, out pid);
            if (pid == 0)
                return false;

            if (_explorerProcess != IntPtr.Zero && _explorerPid == pid && _remoteRectPtr != IntPtr.Zero)
                return true;

            ResetRemoteProcess();

            _explorerProcess = Win32Native.OpenProcess(
                Win32Native.PROCESS_VM_OPERATION | Win32Native.PROCESS_VM_READ | Win32Native.PROCESS_VM_WRITE,
                false,
                pid);

            if (_explorerProcess == IntPtr.Zero)
                return false;

            _explorerPid = pid;
            _remoteRectPtr = Win32Native.VirtualAllocEx(
                _explorerProcess,
                IntPtr.Zero,
                (UIntPtr)Marshal.SizeOf(typeof(Win32Native.RECT)),
                Win32Native.MEM_COMMIT | Win32Native.MEM_RESERVE,
                Win32Native.PAGE_READWRITE);

            if (_remoteRectPtr == IntPtr.Zero)
            {
                ResetRemoteProcess();
                return false;
            }

            return true;
        }

        private void CollectZOrderWindows()
        {
            _zOrderWindows.Clear();
            _occludingWindows.Clear();

            if (_pidNameCache.Count > 128)
                _pidNameCache.Clear();

            Win32Native.EnumWindows((hwnd, lParam) =>
            {
                if (hwnd == _desktopRootHwnd)
                    return false;

                if (_ignoredHandles.Contains(hwnd))
                    return true;

                if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd))
                    return true;

                int cloaked;
                if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
                if ((exStyle & Win32Native.WS_EX_TRANSPARENT) != 0)
                    return true;

                if ((exStyle & Win32Native.WS_EX_LAYERED) != 0)
                {
                    uint crKey;
                    byte bAlpha;
                    uint dwFlags;
                    if (Win32Native.GetLayeredWindowAttributes(hwnd, out crKey, out bAlpha, out dwFlags) &&
                        (dwFlags & Win32Native.LWA_ALPHA) != 0 && bAlpha < 16)
                    {
                        return true;
                    }
                }

                Win32Native.RECT r;
                if (!GetVisibleWindowBounds(hwnd, out r))
                    return true;

                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w <= 2 || h <= 2)
                    return true;

                uint pid;
                Win32Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == _currentPid)
                {
                    // Never occlude by our own overlays
                    if ((exStyle & Win32Native.WS_EX_NOACTIVATE) != 0)
                        return true;
                }

                _classNameBuffer.Clear();
                Win32Native.GetClassName(hwnd, _classNameBuffer, _classNameBuffer.Capacity);
                string clsName = _classNameBuffer.ToString();
                bool isTaskbar = string.Equals(clsName, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(clsName, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase);
                bool isShell = ShellWindowClasses.Contains(clsName);

                var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

                // Only real user windows (with title, non-toolwindow, non-noactivate) and taskbars occlude desktop icons
                bool isRealUserWindow = !isShell &&
                                        (exStyle & Win32Native.WS_EX_TOOLWINDOW) == 0 &&
                                        (exStyle & Win32Native.WS_EX_NOACTIVATE) == 0 &&
                                        Win32Native.GetWindowTextLength(hwnd) > 0;

                if (isTaskbar || isRealUserWindow)
                {
                    _occludingWindows.Add(rect);
                }

                if (isRealUserWindow && pid != _currentPid)
                {
                    string procName = ResolveProcessNameCached(pid);
                    if (!string.IsNullOrEmpty(procName))
                    {
                        _zOrderWindows.Add(new TopWindowEntry
                        {
                            Bounds = rect,
                            ProcessName = procName,
                            IsShellSystemWindow = false
                        });
                    }
                }

                return true;
            }, IntPtr.Zero);
        }

        private string ResolveProcessNameCached(uint pid)
        {
            string name;
            if (_pidNameCache.TryGetValue(pid, out name))
                return name;

            name = ResolveProcessNameStatic(pid);
            if (!string.IsNullOrEmpty(name))
                _pidNameCache[pid] = name;
            return name;
        }

        private static string ResolveProcessNameStatic(uint pid)
        {
            try
            {
                using (var proc = Process.GetProcessById((int)pid))
                {
                    return proc.ProcessName;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool GetVisibleWindowBounds(IntPtr hwnd, out Win32Native.RECT bounds)
        {
            if (Win32Native.DwmGetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out bounds,
                Marshal.SizeOf(typeof(Win32Native.RECT))) == 0)
            {
                return true;
            }
            return Win32Native.GetWindowRect(hwnd, out bounds);
        }

        private bool IsIconTopOccluded(Rectangle iconRect)
        {
            int y = iconRect.Top + 2;
            int x1 = iconRect.Left + iconRect.Width / 4;
            int x2 = iconRect.Left + iconRect.Width / 2;
            int x3 = iconRect.Left + (iconRect.Width * 3) / 4;

            for (int i = 0; i < _occludingWindows.Count; i++)
            {
                Rectangle w = _occludingWindows[i];
                if (w.Contains(x2, y) || (w.Contains(x1, y) && w.Contains(x3, y)))
                    return true;
            }
            return false;
        }

        private void ResetRemoteProcess()
        {
            if (_explorerProcess != IntPtr.Zero)
            {
                if (_remoteRectPtr != IntPtr.Zero)
                {
                    Win32Native.VirtualFreeEx(_explorerProcess, _remoteRectPtr, UIntPtr.Zero, Win32Native.MEM_RELEASE);
                    _remoteRectPtr = IntPtr.Zero;
                }
                Win32Native.CloseHandle(_explorerProcess);
                _explorerProcess = IntPtr.Zero;
            }
            _explorerPid = 0;
        }

        public void Dispose()
        {
            ResetRemoteProcess();
            if (_localRectPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_localRectPtr);
                _localRectPtr = IntPtr.Zero;
            }
        }
    }
}
