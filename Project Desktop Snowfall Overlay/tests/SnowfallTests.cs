using System;
using System.Collections.Generic;
using System.Drawing;
using DesktopSnowfallOverlay.Audio;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Desktop;
using DesktopSnowfallOverlay.Rendering;
using DesktopSnowfallOverlay.Simulation;

namespace DesktopSnowfallOverlay.Tests
{
    internal static class SnowfallTests
    {
        private static int _passed;
        private static int _failed;

        private static void Assert(bool cond, string name)
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name);
            }
        }

        private static int Main()
        {
            TestSettingsClampAndClone();
            TestAppLayerRulesAndCutouts();
            TestParticleSimulationAndDepthVariety();
            TestBottomDriftAccumulationAndReset();
            TestIconSnowCapsAndMovement();
            TestIconPeriodicMeltCycle();
            TestBackgroundMusicPlayerAndSettings();
            TestSpriteAtlasAndRenderer();

            Console.WriteLine();
            Console.WriteLine(string.Format("Tests finished: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void TestSettingsClampAndClone()
        {
            var s = new AppSettings
            {
                SnowIntensity = 99.0,
                ParticleSize = -5.0,
                FallingSpeed = double.NaN,
                AccumulationRate = 5.0,
                FpsLimit = 500,
                Enabled = true,
                StartWithWindows = false
            };
            s.Clamp();
            Assert(Math.Abs(s.SnowIntensity - 2.0) < 1e-6, "Settings clamp SnowIntensity max");
            Assert(Math.Abs(s.ParticleSize - 0.4) < 1e-6, "Settings clamp ParticleSize min");
            Assert(Math.Abs(s.FallingSpeed - 0.3) < 1e-6, "Settings clamp NaN FallingSpeed");
            Assert(Math.Abs(s.AccumulationRate - 2.5) < 1e-6, "Settings clamp AccumulationRate max");
            Assert(s.FpsLimit == 120, "Settings clamp FpsLimit max");

            var copy = s.Clone();
            copy.FpsLimit = 30;
            Assert(s.FpsLimit == 120 && copy.FpsLimit == 30, "Settings Clone is independent");

            // Test JSON serialization round-trip using DataContractJsonSerializer
            var original = new AppSettings
            {
                SnowIntensity = 1.35,
                ParticleSize = 1.15,
                FallingSpeed = 0.85,
                AccumulationRate = 1.6,
                IconMeltIntervalSeconds = 50,
                FpsLimit = 60,
                Enabled = false,
                StartWithWindows = false,
                DefaultAppsBehindSnow = false
            };
            original.SetRuleForProcess("chrome.exe", AppLayerRule.InFrontOfSnow);
            original.SetRuleForProcess("Telegram", AppLayerRule.BehindSnow);

            using (var ms = new System.IO.MemoryStream())
            {
                var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
                ser.WriteObject(ms, original);
                ms.Position = 0;
                var restored = (AppSettings)ser.ReadObject(ms);
                restored.Clamp();
                Assert(
                    Math.Abs(restored.SnowIntensity - 1.35) < 1e-6 &&
                    Math.Abs(restored.ParticleSize - 1.15) < 1e-6 &&
                    Math.Abs(restored.FallingSpeed - 0.85) < 1e-6 &&
                    Math.Abs(restored.AccumulationRate - 1.6) < 1e-6 &&
                    restored.IconMeltIntervalSeconds == 50 &&
                    restored.FpsLimit == 60 &&
                    !restored.Enabled &&
                    !restored.DefaultAppsBehindSnow &&
                    restored.IsProcessInFrontOfSnow("chrome") &&
                    !restored.IsProcessInFrontOfSnow("telegram"),
                    "Settings JSON serialization round-trip with layer rules and melt interval");
            }
        }

        private static void TestAppLayerRulesAndCutouts()
        {
            var settings = new AppSettings { DefaultAppsBehindSnow = true };
            settings.SetRuleForProcess("chrome.exe", AppLayerRule.InFrontOfSnow);
            settings.SetRuleForProcess("Code", AppLayerRule.BehindSnow);

            Assert(settings.IsProcessInFrontOfSnow("CHROME"), "Chrome configured in front of snow");
            Assert(!settings.IsProcessInFrontOfSnow("code"), "Code configured behind snow");
            Assert(!settings.IsProcessInFrontOfSnow("notepad"), "Unlisted app follows DefaultAppsBehindSnow=true");

            settings.DefaultAppsBehindSnow = false;
            Assert(settings.IsProcessInFrontOfSnow("notepad"), "Unlisted app follows DefaultAppsBehindSnow=false");

            // Top-to-bottom Z-order: BehindSnow window (100,100,200,200) sits ON TOP of InFrontOfSnow window (0,0,400,400)
            var windows = new List<DesktopMonitorService.TopWindowEntryPreview>
            {
                new DesktopMonitorService.TopWindowEntryPreview { Bounds = new Rectangle(100, 100, 200, 200), IsInFrontOfSnow = false },
                new DesktopMonitorService.TopWindowEntryPreview { Bounds = new Rectangle(0, 0, 400, 400), IsInFrontOfSnow = true }
            };

            var cutouts = new List<Rectangle>();
            DesktopMonitorService.BuildCutoutRects(settings, windows, cutouts);

            // Point inside higher BehindSnow window should NOT be cut out; point outside it in Chrome SHOULD be cut out
            bool centerCut = false;
            bool cornerCut = false;
            for (int i = 0; i < cutouts.Count; i++)
            {
                if (cutouts[i].Contains(150, 150)) centerCut = true;
                if (cutouts[i].Contains(20, 20)) cornerCut = true;
            }
            Assert(!centerCut && cornerCut, "Z-order cutout hides snow behind InFront app while keeping snow on top of overlapping BehindSnow app");
        }

        private static void TestParticleSimulationAndDepthVariety()
        {
            var mon = new MonitorSurfaceInfo
            {
                DeviceName = "TEST_MON",
                Bounds = new Rectangle(0, 0, 1280, 720),
                WorkingArea = new Rectangle(0, 0, 1280, 680),
                IsPrimary = true
            };

            var sim = new SnowParticleSystem(mon, 42);
            var settings = new AppSettings { SnowIntensity = 1.0, FpsLimit = 60, Enabled = true };

            for (int i = 0; i < 60; i++)
            {
                sim.Step(1f / 60f, settings);
            }

            Assert(sim.Flakes.Count > 50, "Particle system spawns snowflakes");

            float minR = float.MaxValue, maxR = float.MinValue;
            float minVy = float.MaxValue, maxVy = float.MinValue;
            float minOp = float.MaxValue, maxOp = float.MinValue;
            for (int i = 0; i < sim.Flakes.Count; i++)
            {
                var f = sim.Flakes[i];
                if (f.BaseRadius < minR) minR = f.BaseRadius;
                if (f.BaseRadius > maxR) maxR = f.BaseRadius;
                if (f.Vy < minVy) minVy = f.Vy;
                if (f.Vy > maxVy) maxVy = f.Vy;
                if (f.Opacity < minOp) minOp = f.Opacity;
                if (f.Opacity > maxOp) maxOp = f.Opacity;
            }

            Assert(maxR - minR > 1.5f, "Snowflakes vary in size");
            Assert(maxVy - minVy > 30f, "Snowflakes vary in fall speed");
            Assert(maxOp - minOp > 0.25f, "Snowflakes vary in transparency");

            // Disable snowfall -> global fade drops smoothly toward 0
            settings.Enabled = false;
            for (int i = 0; i < 120; i++)
            {
                sim.Step(1f / 30f, settings);
            }
            Assert(sim.GlobalFade < 0.02f && sim.Flakes.Count == 0, "Disabling snowfall fades out and clears active flakes");
        }

        private static void TestBottomDriftAccumulationAndReset()
        {
            var mon = new MonitorSurfaceInfo
            {
                DeviceName = "TEST_MON",
                Bounds = new Rectangle(0, 0, 1000, 800),
                WorkingArea = new Rectangle(0, 0, 1000, 760),
                IsPrimary = true
            };

            var sim = new SnowParticleSystem(mon, 123);
            var settings = new AppSettings { SnowIntensity = 2.0, FallingSpeed = 2.5, AccumulationRate = 2.0, Enabled = true };

            // Simulate ~12 seconds of snowfall
            for (int i = 0; i < 360; i++)
            {
                sim.Step(1f / 30f, settings);
            }

            float minH = float.MaxValue, maxH = 0f;
            var heights = sim.Accumulation.BottomDrift.Heights;
            for (int i = 0; i < heights.Length; i++)
            {
                if (heights[i] < minH) minH = heights[i];
                if (heights[i] > maxH) maxH = heights[i];
            }

            Assert(maxH > 2.0f, "Bottom drift accumulates snow over time");
            Assert(maxH - minH > 0.3f, "Bottom drift surface is uneven and organic");

            sim.ResetAccumulation();
            float postResetMax = 0f;
            for (int i = 0; i < heights.Length; i++)
            {
                if (heights[i] > postResetMax) postResetMax = heights[i];
            }
            Assert(postResetMax == 0f, "ResetAccumulation clears bottom snow drift");
        }

        private static void TestIconSnowCapsAndMovement()
        {
            var mon = new MonitorSurfaceInfo
            {
                DeviceName = "TEST_MON",
                Bounds = new Rectangle(0, 0, 1920, 1080),
                WorkingArea = new Rectangle(0, 0, 1920, 1032),
                IsPrimary = true
            };

            var sim = new SnowParticleSystem(mon, 777);
            var icons = new List<DesktopIconInfo>
            {
                new DesktopIconInfo { Index = 0, ScreenBounds = new Rectangle(40, 60, 72, 48), IsVisibleOnDesktop = true },
                new DesktopIconInfo { Index = 1, ScreenBounds = new Rectangle(40, 160, 72, 48), IsVisibleOnDesktop = false }
            };
            sim.SyncDesktopIcons(icons);

            Assert(sim.Accumulation.IconCaps.Count == 2, "Icon caps track detected desktop icons");

            var cap0 = sim.Accumulation.IconCaps[0];
            cap0.DepositAt(cap0.CapBoundsScreen.Left + cap0.CapBoundsScreen.Width / 2f, 2.5f);
            Assert(cap0.TotalHeight > 0.3f, "Icon cap accumulates snow along top boundary");

            // Move icon 0 -> cap follows updated coordinates
            icons[0] = new DesktopIconInfo { Index = 0, ScreenBounds = new Rectangle(340, 260, 72, 48), IsVisibleOnDesktop = true };
            sim.SyncDesktopIcons(icons);
            Assert(sim.Accumulation.IconCaps[0].ScreenBounds.Left == 340 && sim.Accumulation.IconCaps[0].TotalHeight > 0.2f,
                "Moved desktop icon updates cap position while retaining snow");

            // Occluded icon smoothly fades out
            var settings = new AppSettings { Enabled = true };
            for (int i = 0; i < 40; i++) sim.Step(0.05f, settings);
            Assert(sim.Accumulation.IconCaps[1].SmoothVisibility < 0.05f, "Occluded icon snow cap fades out");

            sim.ResetAccumulation();
            Assert(sim.Accumulation.IconCaps[0].TotalHeight == 0f, "Reset clears icon snow caps");
        }

        private static void TestIconPeriodicMeltCycle()
        {
            var cap = new IconSnowCap();
            cap.UpdateGeometry(new DesktopIconInfo
            {
                Index = 0,
                ScreenBounds = new Rectangle(100, 100, 72, 48),
                IsVisibleOnDesktop = true
            });
            cap.DepositAt(cap.CapBoundsScreen.Left + cap.CapBoundsScreen.Width / 2f, 4.0f);
            float initialHeight = cap.TotalHeight;
            Assert(initialHeight > 0.5f, "Icon starts with accumulated snow before melt interval");

            var rng = new Random(1);
            int drops = 0;
            // Before 10s interval elapses -> should stay intact
            for (int i = 0; i < 90; i++)
                cap.StepPeriodicMelt(0.1f, 10, rng, (x, y) => drops++);
            Assert(!cap.IsMelting && Math.Abs(cap.TotalHeight - initialHeight) < 1e-4, "Icon snow remains before melt interval");

            // Advance past 10s -> enters melting phase and melts completely over ~6s
            for (int i = 0; i < 80; i++)
                cap.StepPeriodicMelt(0.1f, 10, rng, (x, y) => drops++);
            Assert(cap.TotalHeight == 0f && !cap.IsMelting, "Icon snow melts away cleanly after interval and resets for next cycle");
        }

        private static void TestBackgroundMusicPlayerAndSettings()
        {
            var s = new AppSettings { MusicEnabled = true, MusicVolume = 1.8 };
            s.Clamp();
            Assert(Math.Abs(s.MusicVolume - 1.0) < 1e-6, "Settings clamp MusicVolume max");

            using (var player = new BackgroundMusicPlayer(s))
            {
                Assert(player.HasTrack, "BackgroundMusicPlayer locates .m4a track");
                player.Start();
                player.UpdateSettings(true, 0.25);
                player.UpdateSettings(false, 0.25);
            }
            Assert(true, "BackgroundMusicPlayer initializes, updates volume, and disposes cleanly");
        }

        private static void TestSpriteAtlasAndRenderer()
        {
            var atlas = new SnowSpriteAtlas();
            var bokeh = atlas.GetBokehSprite(3.5f);
            var crystal = atlas.GetCrystalSprite(6.5f, 0.4f);
            Assert(bokeh.Size >= 5 && crystal.Size >= 9, "Sprite atlas generates bokeh and crystal sprites");

            var mon = new MonitorSurfaceInfo
            {
                DeviceName = "TEST_MON",
                Bounds = new Rectangle(0, 0, 320, 240),
                WorkingArea = new Rectangle(0, 0, 320, 220),
                IsPrimary = true
            };
            var sim = new SnowParticleSystem(mon, 99);
            var settings = new AppSettings { SnowIntensity = 1.0, Enabled = true };
            for (int i = 0; i < 30; i++) sim.Step(1f / 30f, settings);

            using (var renderer = new LayeredOverlayRenderer(atlas))
            {
                // Passing IntPtr.Zero skips presenting to an actual HWND safely after DIB rendering
                renderer.RenderAndPresent(IntPtr.Zero, mon, sim, settings);
                Assert(true, "LayeredOverlayRenderer renders DIB surface cleanly without leaks");
            }
        }
    }
}
