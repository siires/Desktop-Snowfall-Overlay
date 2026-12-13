$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$buildDir = Join-Path $root "build"
$testExe = Join-Path $buildDir "SnowfallTests.exe"

# 1. Build main application
& (Join-Path $root "build.ps1")

# 2. Build and run unit/simulation tests
$roslynCsc = "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
$fxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpfDir = Join-Path $fxDir "WPF"
$appSources = Get-ChildItem -Path (Join-Path $root "src") -Filter "*.cs" -Recurse |
    Where-Object { $_.Name -ne "Program.cs" } |
    ForEach-Object { $_.FullName }

$testArgs = @(
    "/nologo",
    "/target:exe",
    "/platform:x64",
    "/unsafe+",
    "/optimize+",
    "/out:$testExe",
    "/reference:$fxDir\System.dll",
    "/reference:$fxDir\System.Core.dll",
    "/reference:$fxDir\System.Drawing.dll",
    "/reference:$fxDir\System.Windows.Forms.dll",
    "/reference:$fxDir\System.Runtime.Serialization.dll",
    "/reference:$fxDir\System.Xml.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    "/reference:$wpfDir\PresentationCore.dll"
) + $appSources + @(Join-Path $root "tests\SnowfallTests.cs")

& $roslynCsc @testArgs
if ($LASTEXITCODE -ne 0) { throw "Test compilation failed" }

Write-Host "`n--- Running Unit & Simulation Tests ---"
& $testExe
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed" }

# 3. Live runtime integration test against compiled DesktopSnowfallOverlay.exe
Write-Host "`n--- Running Live Overlay Integration Test ---"
$exePath = Join-Path $buildDir "DesktopSnowfallOverlay.exe"
$errLog = Join-Path $env:APPDATA "DesktopSnowfallOverlay\error.log"
if (Test-Path $errLog) { Remove-Item $errLog -Force }

$proc = Start-Process -FilePath $exePath -ArgumentList "--minimized" -PassThru
try {
    Start-Sleep -Seconds 3
    $proc.Refresh()
    if ($proc.HasExited) { throw "DesktopSnowfallOverlay.exe exited unexpectedly" }

    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public class OverlayProbe {
    public struct RECT { public int Left, Top, Right, Bottom; }
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);

    public static List<string> InspectPid(uint targetPid) {
        var list = new List<string>();
        EnumWindows((hwnd, _) => {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == targetPid) {
                var sb = new StringBuilder(128);
                GetWindowText(hwnd, sb, sb.Capacity);
                if (sb.ToString() == "DesktopSnowfallOverlayWindow") {
                    long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
                    RECT r;
                    GetWindowRect(hwnd, out r);
                    int hit = SendMessage(hwnd, 0x0084, IntPtr.Zero, IntPtr.Zero).ToInt32();
                    bool vis = IsWindowVisible(hwnd);
                    list.Add(string.Format("HWND=0x{0:X} Vis={1} Rect=({2},{3},{4},{5}) Ex=0x{6:X} NCHITTEST={7}",
                        hwnd.ToInt64(), vis, r.Left, r.Top, r.Right, r.Bottom, ex, hit));
                }
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@

    $cpu1 = $proc.CPU
    Start-Sleep -Seconds 3
    $proc.Refresh()
    $cpu2 = $proc.CPU
    $cpuDelta = [math]::Round($cpu2 - $cpu1, 3)
    $memMb = [math]::Round($proc.WorkingSet64 / 1MB, 2)

    Write-Host "Process alive: True | 3s CPU time: ${cpuDelta}s | WorkingSet: ${memMb} MB"
    $windows = [OverlayProbe]::InspectPid([uint32]$proc.Id)
    Write-Host "Overlay windows detected: $($windows.Count)"
    if ($windows.Count -lt 1) { throw "Expected at least 1 overlay window" }
    foreach ($w in $windows) {
        Write-Host "  $w"
        if ($w -notmatch "Vis=True" -or $w -notmatch "Ex=0x80800A8" -or $w -notmatch "NCHITTEST=-1") {
            throw "Overlay window flags mismatch: $w"
        }
    }
    Write-Host "[PASS] All overlay windows verified transparent, topmost, toolwindow, no-activate, click-through"

    if (Test-Path $errLog) {
        throw "Error log created: $(Get-Content $errLog -Raw)"
    }
    Write-Host "[PASS] Zero runtime errors in error.log"
}
finally {
    if ($proc -and -not $proc.HasExited) {
        $proc.Kill()
        $proc.WaitForExit()
    }
    if (Test-Path $testExe) {
        Remove-Item $testExe -Force
    }
}
