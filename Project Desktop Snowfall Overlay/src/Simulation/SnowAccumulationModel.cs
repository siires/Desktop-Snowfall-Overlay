using System;
using System.Collections.Generic;
using System.Drawing;
using DesktopSnowfallOverlay.Desktop;

namespace DesktopSnowfallOverlay.Simulation
{
    public sealed class IconSnowCap
    {
        public const int SampleCount = 13;

        public int Index;
        public Rectangle ScreenBounds;
        public Rectangle CapBoundsScreen; // Exact horizontal span & top Y for the icon graphic
        public bool IsVisibleOnDesktop;
        public readonly float[] Profile = new float[SampleCount];
        public float SmoothVisibility = 1f;
        public float TotalHeight;
        public float MeltTimer;
        public float MeltStaggerOffset;
        public bool IsMelting;

        public void UpdateGeometry(DesktopIconInfo info)
        {
            if (MeltStaggerOffset == 0f && info.Index >= 0)
            {
                MeltStaggerOffset = (info.Index % 9) * 0.65f;
            }
            // Detect significant drag/movement -> gently shed a small fraction of snow
            int dx = Math.Abs(info.ScreenBounds.Left - ScreenBounds.Left);
            int dy = Math.Abs(info.ScreenBounds.Top - ScreenBounds.Top);
            if (ScreenBounds.Width > 0 && (dx + dy) > 40)
            {
                float shed = 0.82f;
                for (int i = 0; i < SampleCount; i++)
                    Profile[i] *= shed;
            }

            Index = info.Index;
            ScreenBounds = info.ScreenBounds;
            IsVisibleOnDesktop = info.IsVisibleOnDesktop;

            // LVIR_ICON often includes horizontal padding around the centered icon graphic
            int iconGraphicWidth = Math.Min(info.ScreenBounds.Width - 6, Math.Max(28, (int)(info.ScreenBounds.Height * 1.04f)));
            if (iconGraphicWidth < 20)
                iconGraphicWidth = info.ScreenBounds.Width;

            int capLeft = info.ScreenBounds.Left + (info.ScreenBounds.Width - iconGraphicWidth) / 2;
            // Rest slightly overlapping the very top edge of the icon so there is no awkward gap
            int capTop = info.ScreenBounds.Top + 2;
            CapBoundsScreen = new Rectangle(capLeft, capTop, iconGraphicWidth, 12);
        }

        public void DepositAt(float screenX, float amount)
        {
            if (CapBoundsScreen.Width <= 4 || amount <= 0f)
                return;

            float t = (screenX - CapBoundsScreen.Left) / (float)CapBoundsScreen.Width;
            if (t < 0f || t > 1f)
                return;

            float centerIdx = t * (SampleCount - 1);
            float maxCap = 8.5f;

            for (int i = 1; i < SampleCount - 1; i++)
            {
                float dist = Math.Abs(i - centerIdx);
                if (dist > 2.8f) continue;

                // Taper toward outer edges so the cap forms a natural rounded mound
                float edgeFactor = (float)Math.Sin(Math.PI * i / (SampleCount - 1));
                float weight = (1f - dist / 2.8f) * (0.45f + 0.55f * edgeFactor);
                float next = Profile[i] + amount * weight;
                float localMax = maxCap * (0.35f + 0.65f * edgeFactor);
                if (next > localMax) next = localMax;
                Profile[i] = next;
            }

            // Smooth diffusion step
            for (int i = 1; i < SampleCount - 1; i++)
            {
                Profile[i] = Profile[i] * 0.88f + (Profile[i - 1] + Profile[i + 1]) * 0.06f;
            }

            Profile[0] = 0f;
            Profile[SampleCount - 1] = 0f;

            float sum = 0f;
            for (int i = 0; i < SampleCount; i++) sum += Profile[i];
            TotalHeight = sum / (SampleCount - 2);
        }

        public void UpdateVisibilityFade(float dt)
        {
            float target = IsVisibleOnDesktop ? 1f : 0f;
            float rate = Math.Min(1f, dt * 10f);
            SmoothVisibility += (target - SmoothVisibility) * rate;
        }

        public void StepPeriodicMelt(
            float dt,
            int meltIntervalSeconds,
            Random rng,
            Action<float, float> onMeltDrop)
        {
            if (meltIntervalSeconds <= 0)
            {
                IsMelting = false;
                MeltTimer = 0f;
                return;
            }

            if (TotalHeight < 0.08f)
            {
                if (IsMelting)
                {
                    Array.Clear(Profile, 0, Profile.Length);
                    TotalHeight = 0f;
                }
                IsMelting = false;
                MeltTimer = 0f;
                return;
            }

            if (!IsMelting)
            {
                MeltTimer += dt;
                if (MeltTimer >= meltIntervalSeconds + MeltStaggerOffset)
                {
                    IsMelting = true;
                }
                return;
            }

            // Smooth melting over ~5-6 seconds
            float mul = Math.Max(0f, 1f - dt * 0.55f);
            float sub = dt * 0.95f;
            float sum = 0f;
            for (int i = 1; i < SampleCount - 1; i++)
            {
                float v = Profile[i] * mul - sub;
                if (v < 0f) v = 0f;
                Profile[i] = v;
                sum += v;
            }
            Profile[0] = 0f;
            Profile[SampleCount - 1] = 0f;
            TotalHeight = sum / (SampleCount - 2);

            if (onMeltDrop != null && IsVisibleOnDesktop && TotalHeight > 0.3f && rng.NextDouble() < 2.2 * dt)
            {
                float rx = CapBoundsScreen.Left + 3f + (float)rng.NextDouble() * Math.Max(4f, CapBoundsScreen.Width - 6f);
                float ry = CapBoundsScreen.Top + 1f;
                onMeltDrop(rx, ry);
            }

            if (TotalHeight < 0.08f)
            {
                Array.Clear(Profile, 0, Profile.Length);
                TotalHeight = 0f;
                IsMelting = false;
                MeltTimer = 0f;
            }
        }

        public void Reset()
        {
            Array.Clear(Profile, 0, Profile.Length);
            TotalHeight = 0f;
            MeltTimer = 0f;
            IsMelting = false;
        }
    }

    public sealed class MonitorBottomDrift
    {
        public const int BinWidth = 4;

        public readonly int WidthPx;
        public readonly int BinCount;
        public readonly float[] Heights;
        private readonly float[] _scratch;
        private readonly float[] _moundBias;

        public MonitorBottomDrift(int widthPx, int seed)
        {
            WidthPx = Math.Max(16, widthPx);
            BinCount = (WidthPx + BinWidth - 1) / BinWidth + 1;
            Heights = new float[BinCount];
            _scratch = new float[BinCount];
            _moundBias = new float[BinCount];

            // Precompute gentle multi-octave organic contour bias so drifts curve naturally
            float p1 = (seed % 97) * 0.13f;
            float p2 = (seed % 53) * 0.27f;
            float p3 = (seed % 31) * 0.41f;

            for (int i = 0; i < BinCount; i++)
            {
                float x = i / (float)Math.Max(1, BinCount - 1);
                float wave =
                    0.50f +
                    0.24f * (float)Math.Sin(x * Math.PI * 5.0f + p1) +
                    0.16f * (float)Math.Sin(x * Math.PI * 13.0f + p2) +
                    0.10f * (float)Math.Sin(x * Math.PI * 29.0f + p3);
                _moundBias[i] = Math.Max(0.45f, Math.Min(1.25f, wave));
            }
        }

        public float GetHeightAtLocalX(float localX)
        {
            float fIdx = localX / BinWidth;
            int idx = (int)fIdx;
            if (idx < 0) return Heights[0];
            if (idx >= BinCount - 1) return Heights[BinCount - 1];
            float frac = fIdx - idx;
            return Heights[idx] * (1f - frac) + Heights[idx + 1] * frac;
        }

        public void DepositAtLocalX(float localX, float radiusPx, float amount, float maxHeight)
        {
            if (amount <= 0f || maxHeight <= 0.5f)
                return;

            int centerBin = (int)(localX / BinWidth);
            int span = Math.Max(2, (int)(radiusPx * 1.4f / BinWidth) + 2);

            for (int offset = -span; offset <= span; offset++)
            {
                int b = centerBin + offset;
                if (b < 0 || b >= BinCount) continue;

                float dist = Math.Abs(offset) / (float)(span + 0.5f);
                float kernel = (1f - dist * dist);
                kernel *= kernel;

                float cap = maxHeight * _moundBias[b];
                float headroom = Math.Max(0f, 1f - Heights[b] / Math.Max(1f, cap));
                float delta = amount * kernel * (0.25f + 0.75f * headroom) * _moundBias[b];

                Heights[b] = Math.Min(cap, Heights[b] + delta);
            }
        }

        public void StepRelaxation(float dt, Random rng, Action<float, float, float> onSlideParticle)
        {
            if (BinCount < 3) return;

            Array.Copy(Heights, _scratch, BinCount);

            // Angle-of-repose relaxation & gentle diffusion
            float maxSlope = 1.65f;
            float relaxRate = Math.Min(0.35f, dt * 3.5f);

            for (int i = 0; i < BinCount - 1; i++)
            {
                float diff = Heights[i] - Heights[i + 1];
                if (Math.Abs(diff) > maxSlope)
                {
                    float transfer = (Math.Abs(diff) - maxSlope) * relaxRate * 0.5f;
                    if (diff > 0)
                    {
                        _scratch[i] -= transfer;
                        _scratch[i + 1] += transfer;
                    }
                    else
                    {
                        _scratch[i] += transfer;
                        _scratch[i + 1] -= transfer;
                    }

                    // Occasionally emit a tiny sliding snow particle down steep slopes
                    if (onSlideParticle != null && Heights[i] > 4.0f && rng.NextDouble() < 0.015 * dt * 60.0)
                    {
                        float px = i * BinWidth + (float)rng.NextDouble() * BinWidth;
                        float pyOffset = Heights[i] * (0.5f + 0.5f * (float)rng.NextDouble());
                        float dir = diff > 0 ? 1f : -1f;
                        onSlideParticle(px, pyOffset, dir);
                    }
                }
            }

            // Subtle smoothing pass so silhouette stays organic and never jagged
            float smooth = Math.Min(0.18f, dt * 1.8f);
            Heights[0] = _scratch[0];
            Heights[BinCount - 1] = _scratch[BinCount - 1];
            for (int i = 1; i < BinCount - 1; i++)
            {
                float avg = (_scratch[i - 1] + _scratch[i] * 2f + _scratch[i + 1]) * 0.25f;
                Heights[i] = _scratch[i] * (1f - smooth) + avg * smooth;
            }

            // Very occasional ambient micro-crumb sloughing off random drift crests
            if (onSlideParticle != null && rng.NextDouble() < 0.28 * dt)
            {
                int b = rng.Next(2, BinCount - 2);
                if (Heights[b] > 3.5f)
                {
                    float dir = rng.Next(2) == 0 ? -1f : 1f;
                    onSlideParticle(b * BinWidth, Heights[b] * 0.85f, dir);
                    Heights[b] = Math.Max(0f, Heights[b] - 0.06f);
                }
            }
        }

        public void Reset()
        {
            Array.Clear(Heights, 0, Heights.Length);
        }
    }

    public sealed class SnowAccumulationModel
    {
        public readonly MonitorBottomDrift BottomDrift;
        public readonly List<IconSnowCap> IconCaps = new List<IconSnowCap>();

        public SnowAccumulationModel(int monitorWidthPx, int seed)
        {
            BottomDrift = new MonitorBottomDrift(monitorWidthPx, seed);
        }

        public void SyncIconsForMonitor(Rectangle monitorBounds, List<DesktopIconInfo> allIcons)
        {
            // Filter icons belonging to this monitor
            var monitorIcons = new List<DesktopIconInfo>();
            for (int i = 0; i < allIcons.Count; i++)
            {
                var ic = allIcons[i];
                int cx = ic.ScreenBounds.Left + ic.ScreenBounds.Width / 2;
                int cy = ic.ScreenBounds.Top + ic.ScreenBounds.Height / 2;
                if (monitorBounds.Contains(cx, cy))
                {
                    monitorIcons.Add(ic);
                }
            }

            if (monitorIcons.Count == IconCaps.Count)
            {
                // Match by index/position order
                for (int i = 0; i < monitorIcons.Count; i++)
                {
                    IconCaps[i].UpdateGeometry(monitorIcons[i]);
                }
                return;
            }

            // Reconcile added/removed icons while preserving existing caps by closest position
            var updated = new List<IconSnowCap>(monitorIcons.Count);
            var usedOld = new bool[IconCaps.Count];

            for (int i = 0; i < monitorIcons.Count; i++)
            {
                var info = monitorIcons[i];
                int bestIdx = -1;
                int bestDistSq = 64 * 64;

                for (int j = 0; j < IconCaps.Count; j++)
                {
                    if (usedOld[j]) continue;
                    int dx = IconCaps[j].ScreenBounds.Left - info.ScreenBounds.Left;
                    int dy = IconCaps[j].ScreenBounds.Top - info.ScreenBounds.Top;
                    int distSq = dx * dx + dy * dy;
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestIdx = j;
                    }
                }

                IconSnowCap cap;
                if (bestIdx >= 0)
                {
                    usedOld[bestIdx] = true;
                    cap = IconCaps[bestIdx];
                }
                else
                {
                    cap = new IconSnowCap();
                }

                cap.UpdateGeometry(info);
                updated.Add(cap);
            }

            IconCaps.Clear();
            IconCaps.AddRange(updated);
        }

        public void Reset()
        {
            BottomDrift.Reset();
            for (int i = 0; i < IconCaps.Count; i++)
            {
                IconCaps[i].Reset();
            }
        }
    }
}
