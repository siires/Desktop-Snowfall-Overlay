# Desktop Snowfall Overlay

Native Windows 10/11 desktop snowfall overlay with realistic depth-layered particles, organic bottom-edge snow drifts, desktop icon snow caps, multi-monitor & Per-Monitor DPI support, and live system-tray settings.

## Architecture

- `src/Interop/Win32Native.cs` — Win32 P/Invoke definitions (`UpdateLayeredWindow`, `CreateDIBSection`, `SetProcessDpiAwarenessContext`, `EnumDisplayMonitors`, `LVM_GETITEMRECT`, `DwmGetWindowAttribute`).
- `src/Config/AppSettings.cs` — Persistent JSON configuration (`%AppData%\DesktopSnowfallOverlay\settings.json`), value validation, error logging, and Windows startup registry management (`HKCU\...\Run`).
- `src/Desktop/DesktopMonitorService.cs` — Multi-monitor enumeration, taskbar floor detection (`WorkingArea.Bottom`), cross-process `SysListView32` desktop icon coordinate reader, and Z-order window occlusion detection.
- `src/Simulation/Snowflake.cs` & `src/Simulation/SnowParticleSystem.cs` — Depth-layered particle physics (variable size, fall speed, opacity, sinusoidal sway, wind waves, gentle rotation, and sliding micro-particles).
- `src/Simulation/SnowAccumulationModel.cs` — Bottom screen drift heightfield (`MonitorBottomDrift`) with slope relaxation and desktop icon snow caps (`IconSnowCap`) that track icon movement and window occlusion.
- `src/Rendering/SnowSpriteAtlas.cs` & `src/Rendering/LayeredOverlayRenderer.cs` — Precomputed soft bokeh/crystalline snowflake sprites and zero-GC premultiplied 32-bit BGRA software rasterizer.
- `src/Overlay/OverlayWindow.cs` & `src/Overlay/OverlayHost.cs` — Per-monitor click-through layered windows (`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) with display-change handling and FPS pacing.
- `src/UI/SettingsForm.cs` & `src/UI/TrayAndSettingsController.cs` — System tray icon and live dark-mode settings window.

## Build & Run

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\build\DesktopSnowfallOverlay.exe
```

Pass `--minimized` to start directly in the system tray without opening the settings window.

## Tests

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\RunTests.ps1
```
