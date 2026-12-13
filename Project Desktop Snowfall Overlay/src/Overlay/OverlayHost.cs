using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using Microsoft.Win32;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Desktop;
using DesktopSnowfallOverlay.Interop;
using DesktopSnowfallOverlay.Rendering;
using DesktopSnowfallOverlay.Simulation;

namespace DesktopSnowfallOverlay.Overlay
{
    public sealed class OverlayHost : IDisposable
    {
        private sealed class MonitorInstance : IDisposable
        {
            public MonitorSurfaceInfo Monitor;
            public OverlayWindow Window;
            public SnowParticleSystem Simulation;
            public LayeredOverlayRenderer Renderer;

            public void Dispose()
            {
                Renderer?.Dispose();
                Window?.Dispose();
            }
        }

        private readonly SnowSpriteAtlas _atlas = new SnowSpriteAtlas();
        private readonly List<MonitorInstance> _instances = new List<MonitorInstance>();
        private readonly List<DesktopIconInfo> _iconBuffer = new List<DesktopIconInfo>(64);
        private readonly List<Rectangle> _cutoutRects = new List<Rectangle>(32);

        private volatile AppSettings _currentSettings;
        private volatile bool _stopRequested;
        private volatile bool _rebuildRequested;
        private volatile bool _resetAccumulationRequested;
        private volatile bool _cutoutRefreshRequested;
        private volatile string _iconDiagnostics = "Scanning desktop icons...";
        private Thread _renderThread;

        public string IconDiagnostics => _iconDiagnostics;

        public OverlayHost(AppSettings initialSettings)
        {
            _currentSettings = initialSettings.Clone();
            SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
        }

        public void Start()
        {
            if (_renderThread != null) return;
            _stopRequested = false;
            _renderThread = new Thread(RenderLoop)
            {
                Name = "SnowfallOverlayRenderThread",
                IsBackground = true
            };
            _renderThread.Start();
        }

        public void UpdateSettings(AppSettings updated)
        {
            if (updated == null) return;
            var copy = updated.Clone();
            copy.Clamp();
            _currentSettings = copy;
            _cutoutRefreshRequested = true;
        }

        public void ResetAccumulatedSnow()
        {
            _resetAccumulationRequested = true;
        }

        private void OnSystemDisplaySettingsChanged(object sender, EventArgs e)
        {
            _rebuildRequested = true;
        }

        private void RenderLoop()
        {
            bool timerPeriodSet = Win32Native.timeBeginPeriod(1) == 0;
            using (var desktopService = new DesktopMonitorService())
            {
                try
                {
                    RebuildMonitors(desktopService);

                    var frameWatch = Stopwatch.StartNew();
                    double lastFrameSeconds = 0.0;
                    double lastIconPollSeconds = -10.0;
                    double lastCutoutPollSeconds = -10.0;
                    double lastTopmostCheckSeconds = 0.0;

                    while (!_stopRequested)
                    {
                        PumpThreadMessages();

                        if (_rebuildRequested)
                        {
                            _rebuildRequested = false;
                            RebuildMonitors(desktopService);
                        }

                        if (_resetAccumulationRequested)
                        {
                            _resetAccumulationRequested = false;
                            for (int i = 0; i < _instances.Count; i++)
                            {
                                _instances[i].Simulation.ResetAccumulation();
                            }
                        }

                        double nowSeconds = frameWatch.Elapsed.TotalSeconds;
                        float dt = (float)(nowSeconds - lastFrameSeconds);
                        if (dt <= 0f) dt = 0.016f;
                        lastFrameSeconds = nowSeconds;

                        AppSettings settings = _currentSettings;

                        // Poll desktop icon positions & window occlusion periodically (~200 ms)
                        if (nowSeconds - lastIconPollSeconds >= 0.20)
                        {
                            lastIconPollSeconds = nowSeconds;
                            desktopService.PollDesktopIcons(_iconBuffer);
                            _iconDiagnostics = desktopService.LastIconDiagnostics;
                            for (int i = 0; i < _instances.Count; i++)
                            {
                                _instances[i].Simulation.SyncDesktopIcons(_iconBuffer);
                            }
                        }

                        // Poll active window Z-order cutouts smoothly (~75 ms) when dragging/switching windows
                        if (_cutoutRefreshRequested || nowSeconds - lastCutoutPollSeconds >= 0.075)
                        {
                            _cutoutRefreshRequested = false;
                            lastCutoutPollSeconds = nowSeconds;
                            desktopService.PollWindowCutouts(settings, _cutoutRects);
                        }

                        // Periodically reassert topmost z-order so overlay stays above taskbar
                        if (nowSeconds - lastTopmostCheckSeconds >= 2.5)
                        {
                            lastTopmostCheckSeconds = nowSeconds;
                            for (int i = 0; i < _instances.Count; i++)
                            {
                                _instances[i].Window.EnsureTopMost();
                            }
                        }

                        // Step & render each monitor overlay
                        bool isIdleDisabled = !settings.Enabled;
                        for (int i = 0; i < _instances.Count; i++)
                        {
                            var inst = _instances[i];
                            inst.Simulation.Step(dt, settings);
                            inst.Renderer.RenderAndPresent(inst.Window.Handle, inst.Monitor, inst.Simulation, settings, _cutoutRects);
                        }

                        // Precise FPS limiting
                        int fpsLimit = settings.FpsLimit;
                        if (fpsLimit < 15) fpsLimit = 15;
                        if (fpsLimit > 120) fpsLimit = 120;

                        // When completely disabled & faded out, drop refresh rate to ~10 FPS to save power
                        if (isIdleDisabled && AllFadedOut())
                        {
                            fpsLimit = 10;
                        }

                        double targetFrameMs = 1000.0 / fpsLimit;
                        double elapsedMs = (frameWatch.Elapsed.TotalSeconds - nowSeconds) * 1000.0;
                        double remainingMs = targetFrameMs - elapsedMs;

                        if (remainingMs >= 1.2)
                        {
                            Thread.Sleep((int)Math.Floor(remainingMs - 0.5));
                        }
                        while ((frameWatch.Elapsed.TotalSeconds - nowSeconds) * 1000.0 < targetFrameMs && !_stopRequested)
                        {
                            Thread.Yield();
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.LogError("Fatal error in overlay render loop.", ex);
                }
                finally
                {
                    DisposeInstances();
                    if (timerPeriodSet)
                    {
                        Win32Native.timeEndPeriod(1);
                    }
                }
            }
        }

        private bool AllFadedOut()
        {
            for (int i = 0; i < _instances.Count; i++)
            {
                if (_instances[i].Simulation.GlobalFade > 0.02f)
                    return false;
            }
            return true;
        }

        private void PumpThreadMessages()
        {
            Win32Native.MSG msg;
            while (Win32Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, Win32Native.PM_REMOVE))
            {
                Win32Native.TranslateMessage(ref msg);
                Win32Native.DispatchMessage(ref msg);
            }
        }

        private void RebuildMonitors(DesktopMonitorService desktopService)
        {
            var monitors = desktopService.GetMonitors();
            var oldByDevice = new Dictionary<string, MonitorInstance>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _instances.Count; i++)
            {
                var inst = _instances[i];
                string key = inst.Monitor.DeviceName ?? i.ToString();
                if (!oldByDevice.ContainsKey(key))
                {
                    oldByDevice[key] = inst;
                }
                else
                {
                    inst.Dispose();
                }
            }
            _instances.Clear();

            var handles = new List<IntPtr>(monitors.Count);
            int baseSeed = Environment.TickCount;

            for (int i = 0; i < monitors.Count; i++)
            {
                var mon = monitors[i];
                string key = mon.DeviceName ?? i.ToString();
                MonitorInstance reused;
                if (oldByDevice.TryGetValue(key, out reused))
                {
                    oldByDevice.Remove(key);
                    reused.Monitor = mon;
                    reused.Window.SetBounds(mon.Bounds);

                    // If resolution width changed significantly, create fresh drift buffer sized to new width
                    if (reused.Simulation.Accumulation.BottomDrift.WidthPx != mon.Bounds.Width)
                    {
                        reused.Simulation = new SnowParticleSystem(mon, baseSeed + i * 7919);
                    }
                    else
                    {
                        reused.Simulation.UpdateMonitorSurface(mon);
                    }

                    _instances.Add(reused);
                    handles.Add(reused.Window.Handle);
                }
                else
                {
                    var win = new OverlayWindow(mon.Bounds);
                    win.DisplayChanged += () => _rebuildRequested = true;
                    var sim = new SnowParticleSystem(mon, baseSeed + i * 7919);
                    var renderer = new LayeredOverlayRenderer(_atlas);
                    _instances.Add(new MonitorInstance
                    {
                        Monitor = mon,
                        Window = win,
                        Simulation = sim,
                        Renderer = renderer
                    });
                    handles.Add(win.Handle);
                }
            }

            foreach (var leftover in oldByDevice.Values)
            {
                leftover.Dispose();
            }

            desktopService.SetOverlayWindowHandles(handles);
        }

        private void DisposeInstances()
        {
            for (int i = 0; i < _instances.Count; i++)
            {
                _instances[i].Dispose();
            }
            _instances.Clear();
        }

        public void Dispose()
        {
            SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
            _stopRequested = true;
            if (_renderThread != null && _renderThread.IsAlive)
            {
                _renderThread.Join(2000);
            }
        }
    }
}
