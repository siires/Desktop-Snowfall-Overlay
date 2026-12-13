using System;
using System.Collections.Generic;
using System.Drawing;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Desktop;

namespace DesktopSnowfallOverlay.Simulation
{
    public sealed class SnowParticleSystem
    {
        private readonly List<Snowflake> _flakes = new List<Snowflake>(512);
        private readonly List<Snowflake> _slideParticles = new List<Snowflake>(64);
        private readonly Random _rng;
        private MonitorSurfaceInfo _monitor;
        private readonly SnowAccumulationModel _accumulation;
        private double _elapsedTime;
        private float _globalFade = 1f;

        public IReadOnlyList<Snowflake> Flakes => _flakes;
        public IReadOnlyList<Snowflake> SlideParticles => _slideParticles;
        public SnowAccumulationModel Accumulation => _accumulation;
        public float GlobalFade => _globalFade;

        public SnowParticleSystem(MonitorSurfaceInfo monitor, int seed)
        {
            _monitor = monitor;
            _rng = new Random(seed);
            _accumulation = new SnowAccumulationModel(monitor.Bounds.Width, seed);
        }

        public void UpdateMonitorSurface(MonitorSurfaceInfo monitor)
        {
            _monitor = monitor;
        }

        public void SyncDesktopIcons(List<DesktopIconInfo> allIcons)
        {
            _accumulation.SyncIconsForMonitor(_monitor.Bounds, allIcons);
        }

        public void ResetAccumulation()
        {
            _accumulation.Reset();
            _slideParticles.Clear();
        }

        public void Step(float dt, AppSettings settings)
        {
            if (dt <= 0f) return;
            if (dt > 0.05f) dt = 0.05f;

            _elapsedTime += dt;

            // Smooth fade-in/out when toggling snowfall enabled/disabled
            float targetFade = settings.Enabled ? 1f : 0f;
            _globalFade += (targetFade - _globalFade) * Math.Min(1f, dt * 6f);

            int width = Math.Max(64, _monitor.Bounds.Width);
            int height = Math.Max(64, _monitor.Bounds.Height);
            int floorY = _monitor.SnowFloorLocalY;

            // Update icon visibility smooth fades and periodic melt cycle
            var iconCaps = _accumulation.IconCaps;
            int monLeft = _monitor.Bounds.Left;
            int monTop = _monitor.Bounds.Top;
            int meltInterval = settings.IconMeltIntervalSeconds;

            for (int i = 0; i < iconCaps.Count; i++)
            {
                var cap = iconCaps[i];
                cap.UpdateVisibilityFade(dt);
                cap.StepPeriodicMelt(dt, meltInterval, _rng, (screenX, screenY) =>
                {
                    if (_slideParticles.Count >= 64) return;
                    _slideParticles.Add(new Snowflake
                    {
                        X = screenX - monLeft,
                        Y = screenY - monTop,
                        Vx = (float)(_rng.NextDouble() * 10.0 - 5.0),
                        Vy = 12f + (float)_rng.NextDouble() * 14f,
                        Depth = 0.75f,
                        BaseRadius = 1.0f + (float)_rng.NextDouble() * 0.9f,
                        Opacity = 0.68f,
                        Life = 0f,
                        MaxLife = 0.35f + (float)_rng.NextDouble() * 0.35f,
                        Kind = SnowflakeKind.MicroSlide
                    });
                });
            }

            if (!settings.Enabled && _globalFade < 0.01f)
            {
                _flakes.Clear();
                _slideParticles.Clear();
                return;
            }

            // Target flake count proportional to monitor area and SnowIntensity
            double areaMP = (width * (double)height) / (1920.0 * 1080.0);
            int targetCount = (int)Math.Round(240.0 * Math.Max(0.35, areaMP) * settings.SnowIntensity);
            if (targetCount < 10) targetCount = 10;
            if (targetCount > 900) targetCount = 900;

            // Spawn gradually on startup / intensity increase
            while (_flakes.Count < targetCount && settings.Enabled)
            {
                bool initialSpread = _flakes.Count < targetCount && _elapsedTime < 0.25;
                _flakes.Add(CreateFlake(width, height, initialSpread));
            }

            // Gentle global wind wave
            float windBase =
                11.0f * (float)Math.Sin(_elapsedTime * 0.23) +
                5.5f * (float)Math.Sin(_elapsedTime * 0.61 + 1.3);

            float speedMul = (float)settings.FallingSpeed;
            float sizeMul = (float)settings.ParticleSize;
            float accMul = (float)settings.AccumulationRate;
            float maxDriftHeight = Math.Min(44f, 14f + 12f * accMul);

            for (int i = _flakes.Count - 1; i >= 0; i--)
            {
                Snowflake f = _flakes[i];

                f.SwayPhase += f.SwayFrequency * dt;
                f.Angle += f.AngularVelocity * dt;

                float swayVx = (float)Math.Sin(f.SwayPhase) * f.SwayAmplitude;
                float windVx = windBase * (0.35f + 0.65f * f.Depth);
                float vy = f.Vy * speedMul;

                float prevY = f.Y;
                f.X += (f.Vx + swayVx + windVx) * dt;
                f.Y += vy * dt;

                // Horizontal wraparound so wind never empties one side
                if (f.X < -24f) f.X += width + 48f;
                else if (f.X > width + 24f) f.X -= width + 48f;

                float radius = f.BaseRadius * sizeMul;

                // Check desktop icon snow cap swept collision
                bool consumed = false;
                if (accMul > 0.01f && f.Depth > 0.24f && iconCaps.Count > 0)
                {
                    float screenX = monLeft + f.X;
                    float prevScreenY = monTop + prevY;
                    float screenY = monTop + f.Y;

                    for (int c = 0; c < iconCaps.Count; c++)
                    {
                        var cap = iconCaps[c];
                        if (!cap.IsVisibleOnDesktop || cap.IsMelting) continue;
                        var cb = cap.CapBoundsScreen;
                        if (screenX >= cb.Left - 1 && screenX <= cb.Right + 1 &&
                            prevScreenY <= cb.Top + 6 && screenY >= cb.Top - 3)
                        {
                            if (_rng.NextDouble() < 0.85)
                            {
                                float deposit = (0.75f + 0.55f * f.Depth) * accMul * (0.65f + 0.35f * sizeMul);
                                cap.DepositAt(screenX, deposit);
                                consumed = true;
                            }
                            break;
                        }
                    }
                }

                // Check bottom snow drift landing
                if (!consumed)
                {
                    float driftH = _accumulation.BottomDrift.GetHeightAtLocalX(f.X);
                    float surfaceY = floorY - driftH;

                    if (f.Y >= surfaceY && f.Y <= floorY + 6f)
                    {
                        // Background/mid flakes and most foreground flakes settle onto the floor drift;
                        // some foreground flakes drift naturally over the taskbar to the true bottom edge.
                        bool hasTaskbarBelow = floorY < height - 4;
                        double settleChance = hasTaskbarBelow ? (f.Depth > 0.85f ? 0.55 : 0.82) : 1.0;

                        if (_rng.NextDouble() < settleChance)
                        {
                            if (accMul > 0.01f)
                            {
                                float deposit = (0.16f + 0.16f * f.Depth) * accMul * (0.7f + 0.3f * sizeMul);
                                _accumulation.BottomDrift.DepositAtLocalX(f.X, radius, deposit, maxDriftHeight);
                            }
                            consumed = true;
                        }
                    }
                }

                // Recycle once past true bottom edge or consumed
                if (consumed || f.Y > height + radius * 2f + 12f)
                {
                    if (_flakes.Count > targetCount || !settings.Enabled)
                    {
                        _flakes.RemoveAt(i);
                        continue;
                    }
                    f = CreateFlake(width, height, false);
                }

                _flakes[i] = f;
            }

            // Relax bottom snow drift and emit occasional sliding micro-particles
            _accumulation.BottomDrift.StepRelaxation(dt, _rng, (localX, pyOffset, dir) =>
            {
                if (_slideParticles.Count >= 48) return;
                _slideParticles.Add(new Snowflake
                {
                    X = localX,
                    Y = floorY - pyOffset,
                    Vx = dir * (12f + (float)_rng.NextDouble() * 18f),
                    Vy = 8f + (float)_rng.NextDouble() * 16f,
                    Depth = 0.7f,
                    BaseRadius = 1.1f + (float)_rng.NextDouble() * 1.1f,
                    Opacity = 0.75f,
                    Life = 0f,
                    MaxLife = 0.45f + (float)_rng.NextDouble() * 0.45f,
                    Kind = SnowflakeKind.MicroSlide
                });
            });

            // Step sliding micro-particles
            for (int i = _slideParticles.Count - 1; i >= 0; i--)
            {
                Snowflake s = _slideParticles[i];
                s.Life += dt;
                if (s.Life >= s.MaxLife)
                {
                    _slideParticles.RemoveAt(i);
                    continue;
                }

                s.Vy += 38f * dt; // Gravity
                s.X += s.Vx * dt;
                s.Y += s.Vy * dt;
                if (s.Y > height + 4f)
                {
                    _slideParticles.RemoveAt(i);
                    continue;
                }
                _slideParticles[i] = s;
            }
        }

        private Snowflake CreateFlake(int width, int height, bool spreadVertically)
        {
            // Weighted toward smaller/mid depths for natural perspective
            double u = _rng.NextDouble();
            float depth = (float)(0.25 + 0.75 * Math.Pow(u, 1.35));

            float baseRadius = 1.35f + depth * 3.25f + (float)_rng.NextDouble() * 0.85f;
            float baseSpeed = 34f + depth * 92f + (float)_rng.NextDouble() * 16f;
            float opacity = 0.30f + depth * 0.56f + (float)_rng.NextDouble() * 0.08f;
            if (opacity > 0.94f) opacity = 0.94f;

            SnowflakeKind kind = (depth > 0.62f && _rng.NextDouble() < 0.42)
                ? SnowflakeKind.SoftCrystal
                : SnowflakeKind.SoftBokeh;

            float spawnY = spreadVertically
                ? (float)(_rng.NextDouble() * height)
                : -(baseRadius * 3f + 8f + (float)_rng.NextDouble() * 40f);

            return new Snowflake
            {
                X = (float)(_rng.NextDouble() * (width + 32) - 16),
                Y = spawnY,
                Vx = (float)(_rng.NextDouble() * 10.0 - 5.0),
                Vy = baseSpeed,
                Depth = depth,
                BaseRadius = baseRadius,
                Opacity = opacity,
                SwayPhase = (float)(_rng.NextDouble() * Math.PI * 2.0),
                SwayFrequency = 0.9f + (float)_rng.NextDouble() * 1.4f,
                SwayAmplitude = 8f + depth * 18f + (float)_rng.NextDouble() * 8f,
                Angle = (float)(_rng.NextDouble() * Math.PI * 2.0),
                AngularVelocity = (float)((_rng.NextDouble() * 2.0 - 1.0) * (0.35 + 0.65 * depth)),
                Kind = kind,
                Variant = (byte)_rng.Next(0, 3)
            };
        }
    }
}
