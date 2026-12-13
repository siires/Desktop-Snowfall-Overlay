using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Desktop;
using DesktopSnowfallOverlay.Interop;
using DesktopSnowfallOverlay.Simulation;

namespace DesktopSnowfallOverlay.Rendering
{
    public sealed class LayeredOverlayRenderer : IDisposable
    {
        private readonly SnowSpriteAtlas _atlas;
        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _dibBitmap = IntPtr.Zero;
        private IntPtr _oldBitmap = IntPtr.Zero;
        private IntPtr _pixelBits = IntPtr.Zero;

        private int _width;
        private int _height;
        private float[] _interpolatedDriftHeights;

        public LayeredOverlayRenderer(SnowSpriteAtlas atlas)
        {
            _atlas = atlas;
        }

        public void EnsureSurfaceSize(int width, int height)
        {
            if (width < 1) width = 1;
            if (height < 1) height = 1;

            if (_width == width && _height == height && _dibBitmap != IntPtr.Zero)
                return;

            ReleaseSurface();

            IntPtr screenDc = Win32Native.GetDC(IntPtr.Zero);
            try
            {
                _memDc = Win32Native.CreateCompatibleDC(screenDc);

                var bmi = new Win32Native.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Win32Native.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = width;
                bmi.bmiHeader.biHeight = -height; // Top-down DIB
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = Win32Native.BI_RGB;

                _dibBitmap = Win32Native.CreateDIBSection(
                    screenDc,
                    ref bmi,
                    Win32Native.DIB_RGB_COLORS,
                    out _pixelBits,
                    IntPtr.Zero,
                    0);

                if (_dibBitmap == IntPtr.Zero || _pixelBits == IntPtr.Zero)
                    throw new InvalidOperationException("CreateDIBSection failed.");

                _oldBitmap = Win32Native.SelectObject(_memDc, _dibBitmap);
                _width = width;
                _height = height;
                _interpolatedDriftHeights = new float[width];
            }
            finally
            {
                Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public unsafe void RenderAndPresent(
            IntPtr hwnd,
            MonitorSurfaceInfo monitor,
            SnowParticleSystem sim,
            AppSettings settings,
            IReadOnlyList<Rectangle> cutoutScreenRects = null)
        {
            int w = monitor.Bounds.Width;
            int h = monitor.Bounds.Height;
            EnsureSurfaceSize(w, h);

            uint* pixels = (uint*)_pixelBits.ToPointer();
            ClearBuffer(pixels, w * h);

            float fade = sim.GlobalFade;
            if (fade > 0.005f || HasAnyAccumulation(sim.Accumulation))
            {
                // 1. Render bottom snow drift
                RenderBottomDrift(pixels, w, h, monitor.SnowFloorLocalY, sim.Accumulation.BottomDrift);

                // 2. Render desktop icon snow caps
                RenderIconCaps(pixels, w, h, monitor.Bounds, sim.Accumulation);

                // 3. Render falling snowflakes + sliding micro-particles
                if (fade > 0.005f)
                {
                    float sizeMul = (float)settings.ParticleSize;
                    var flakes = sim.Flakes;
                    for (int i = 0; i < flakes.Count; i++)
                    {
                        DrawFlake(pixels, w, h, flakes[i], sizeMul, fade);
                    }

                    var slides = sim.SlideParticles;
                    for (int i = 0; i < slides.Count; i++)
                    {
                        Snowflake s = slides[i];
                        float lifeFade = 1f - (s.Life / Math.Max(0.01f, s.MaxLife));
                        DrawFlake(pixels, w, h, s, 1f, fade * lifeFade);
                    }
                }

                // 4. Mask out regions belonging to windows configured as "In front of snow"
                if (cutoutScreenRects != null && cutoutScreenRects.Count > 0)
                {
                    ApplyWindowCutouts(pixels, w, h, monitor.Bounds, cutoutScreenRects);
                }
            }

            // Present to Win32 layered window
            var dstPt = new Win32Native.POINT(monitor.Bounds.Left, monitor.Bounds.Top);
            var size = new Win32Native.SIZE(w, h);
            var srcPt = new Win32Native.POINT(0, 0);
            var blend = new Win32Native.BLENDFUNCTION
            {
                BlendOp = Win32Native.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = Win32Native.AC_SRC_ALPHA
            };

            Win32Native.UpdateLayeredWindow(
                hwnd,
                IntPtr.Zero,
                ref dstPt,
                ref size,
                _memDc,
                ref srcPt,
                0,
                ref blend,
                Win32Native.ULW_ALPHA);
        }

        private static unsafe void ApplyWindowCutouts(
            uint* pixels,
            int w,
            int h,
            Rectangle monitorBounds,
            IReadOnlyList<Rectangle> cutoutScreenRects)
        {
            for (int i = 0; i < cutoutScreenRects.Count; i++)
            {
                Rectangle r = cutoutScreenRects[i];
                int x0 = Math.Max(0, r.Left - monitorBounds.Left);
                int y0 = Math.Max(0, r.Top - monitorBounds.Top);
                int x1 = Math.Min(w, r.Right - monitorBounds.Left);
                int y1 = Math.Min(h, r.Bottom - monitorBounds.Top);

                if (x1 <= x0 || y1 <= y0)
                    continue;

                int span = x1 - x0;
                for (int y = y0; y < y1; y++)
                {
                    uint* row = pixels + y * w + x0;
                    int x = 0;
                    if (((ulong)row & 7UL) != 0 && span > 0)
                    {
                        row[0] = 0U;
                        x = 1;
                    }
                    ulong* row64 = (ulong*)(row + x);
                    int pairs = (span - x) >> 1;
                    for (int p = 0; p < pairs; p++)
                    {
                        row64[p] = 0UL;
                    }
                    int tailStart = x + (pairs << 1);
                    if (tailStart < span)
                    {
                        row[tailStart] = 0U;
                    }
                }
            }
        }

        private static bool HasAnyAccumulation(SnowAccumulationModel acc)
        {
            var heights = acc.BottomDrift.Heights;
            for (int i = 0; i < heights.Length; i += 4)
            {
                if (heights[i] > 0.1f) return true;
            }
            for (int i = 0; i < acc.IconCaps.Count; i++)
            {
                if (acc.IconCaps[i].TotalHeight > 0.1f) return true;
            }
            return false;
        }

        private static unsafe void ClearBuffer(uint* pixels, int count)
        {
            ulong* p64 = (ulong*)pixels;
            int qwords = count >> 1;
            for (int i = 0; i < qwords; i++)
            {
                p64[i] = 0UL;
            }
            if ((count & 1) != 0)
            {
                pixels[count - 1] = 0U;
            }
        }

        private unsafe void RenderBottomDrift(uint* pixels, int w, int h, int floorY, MonitorBottomDrift drift)
        {
            if (floorY <= 0 || floorY > h) floorY = h;

            // Sample smooth Catmull-Rom curve across width
            float maxObserved = 0f;
            float[] heights = drift.Heights;
            int binCount = drift.BinCount;

            for (int x = 0; x < w; x++)
            {
                float fIdx = x / (float)MonitorBottomDrift.BinWidth;
                int idx = (int)fIdx;
                float t = fIdx - idx;

                float p0 = heights[Math.Max(0, idx - 1)];
                float p1 = heights[Math.Min(binCount - 1, idx)];
                float p2 = heights[Math.Min(binCount - 1, idx + 1)];
                float p3 = heights[Math.Min(binCount - 1, idx + 2)];

                // Catmull-Rom spline
                float t2 = t * t;
                float t3 = t2 * t;
                float val = 0.5f * (
                    (2f * p1) +
                    (-p0 + p2) * t +
                    (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                    (-p0 + 3f * p1 - 3f * p2 + p3) * t3);

                if (val < 0f) val = 0f;
                _interpolatedDriftHeights[x] = val;
                if (val > maxObserved) maxObserved = val;
            }

            if (maxObserved < 0.25f)
                return;

            int yStart = Math.Max(0, floorY - (int)Math.Ceiling(maxObserved) - 3);
            int yEnd = Math.Min(h - 1, floorY + 1);

            for (int x = 0; x < w; x++)
            {
                float dh = _interpolatedDriftHeights[x];
                if (dh < 0.2f) continue;

                float topYf = floorY - dh;
                int colTop = Math.Max(yStart, (int)Math.Floor(topYf) - 2);

                for (int y = colTop; y <= yEnd; y++)
                {
                    float distFromTop = y - topYf;

                    if (distFromTop < -1.8f) continue;

                    // Faint ambient edge shadow just above the snow crest for contrast on light wallpapers
                    if (distFromTop < 0f)
                    {
                        float shadowCov = Math.Max(0f, 1f + distFromTop / 1.8f) * 0.14f;
                        uint sa = (uint)(shadowCov * 255f);
                        if (sa > 0)
                        {
                            // Subtle cool grey shadow premultiplied
                            uint sb = (uint)(28 * sa / 255);
                            uint sg = (uint)(34 * sa / 255);
                            uint sr = (uint)(45 * sa / 255);
                            pixels[y * w + x] = (sa << 24) | (sr << 16) | (sg << 8) | sb;
                        }
                        continue;
                    }

                    // Anti-aliased top edge coverage
                    float coverage = distFromTop < 1.35f ? (distFromTop / 1.35f) : 1.0f;

                    // Soft feather right at the floor line so bottom sits cleanly
                    if (y >= floorY)
                    {
                        float bottomFade = 1.0f - (y - (floorY - 1.0f)) / 2.2f;
                        if (bottomFade <= 0f) continue;
                        coverage *= bottomFade;
                    }

                    float depthFrac = Math.Min(1f, distFromTop / Math.Max(3f, dh));
                    // Top rim pure bright white, lower body softly shaded cool-white
                    int r = (int)(255 - depthFrac * 16f);
                    int g = (int)(255 - depthFrac * 11f);
                    int b = (int)(255 - depthFrac * 3f);

                    // Overall snow opacity (~92-96%)
                    int a = (int)(coverage * (238f - depthFrac * 10f));
                    if (a <= 0) continue;
                    if (a > 255) a = 255;

                    uint pr = (uint)((r * a) / 255);
                    uint pg = (uint)((g * a) / 255);
                    uint pb = (uint)((b * a) / 255);
                    pixels[y * w + x] = ((uint)a << 24) | (pr << 16) | (pg << 8) | pb;
                }
            }
        }

        private unsafe void RenderIconCaps(uint* pixels, int w, int h, Rectangle monitorBounds, SnowAccumulationModel acc)
        {
            var caps = acc.IconCaps;
            for (int i = 0; i < caps.Count; i++)
            {
                var cap = caps[i];
                if (cap.TotalHeight < 0.15f || cap.SmoothVisibility < 0.02f)
                    continue;

                int localLeft = cap.CapBoundsScreen.Left - monitorBounds.Left;
                int localTop = cap.CapBoundsScreen.Top - monitorBounds.Top;
                int capW = cap.CapBoundsScreen.Width;

                if (capW <= 4 || localLeft >= w || localLeft + capW <= 0 || localTop >= h || localTop < -16)
                    continue;

                int xStart = Math.Max(0, localLeft);
                int xEnd = Math.Min(w - 1, localLeft + capW - 1);
                float vis = cap.SmoothVisibility;

                for (int x = xStart; x <= xEnd; x++)
                {
                    float u = (x - localLeft) / (float)Math.Max(1, capW - 1);
                    float fIdx = u * (IconSnowCap.SampleCount - 1);
                    int idx = (int)fIdx;
                    float frac = fIdx - idx;
                    float h0 = cap.Profile[idx];
                    float h1 = cap.Profile[Math.Min(IconSnowCap.SampleCount - 1, idx + 1)];
                    float ch = h0 * (1f - frac) + h1 * frac;

                    if (ch < 0.25f) continue;

                    float topYf = localTop - ch;
                    int yStart = Math.Max(0, (int)Math.Floor(topYf) - 2);
                    int yEnd = Math.Min(h - 1, localTop + 3);

                    for (int y = yStart; y <= yEnd; y++)
                    {
                        float distFromTop = y - topYf;
                        if (distFromTop < -1.5f) continue;

                        if (distFromTop < 0f)
                        {
                            float shadowCov = Math.Max(0f, 1f + distFromTop / 1.5f) * 0.20f * vis;
                            int sa = (int)(shadowCov * 255f);
                            if (sa > 0)
                            {
                                int shB = (28 * sa) / 255;
                                int shG = (34 * sa) / 255;
                                int shR = (45 * sa) / 255;
                                uint dstS = pixels[y * w + x];
                                pixels[y * w + x] = dstS == 0
                                    ? (((uint)sa << 24) | ((uint)shR << 16) | ((uint)shG << 8) | (uint)shB)
                                    : BlendPremul(dstS, sa, shR, shG, shB);
                            }
                            continue;
                        }

                        float cov = distFromTop < 1.2f ? (distFromTop / 1.2f) : 1.0f;
                        // Taper smoothly at the bottom contact edge of the icon
                        if (y > localTop)
                        {
                            cov *= Math.Max(0f, 1f - (y - localTop) / 3.0f);
                        }

                        int srcA = (int)(cov * 246f * vis);
                        if (srcA <= 0) continue;
                        if (srcA > 255) srcA = 255;

                        float depthFrac = Math.Min(1f, distFromTop / Math.Max(2f, ch + 2f));
                        int r = (int)(255 - depthFrac * 12f);
                        int g = (int)(255 - depthFrac * 8f);
                        int b = 255;

                        int sr = (r * srcA) / 255;
                        int sg = (g * srcA) / 255;
                        int sb = (b * srcA) / 255;

                        uint dst = pixels[y * w + x];
                        if (dst == 0)
                        {
                            pixels[y * w + x] = ((uint)srcA << 24) | ((uint)sr << 16) | ((uint)sg << 8) | (uint)sb;
                        }
                        else
                        {
                            pixels[y * w + x] = BlendPremul(dst, srcA, sr, sg, sb);
                        }
                    }
                }
            }
        }

        private unsafe void DrawFlake(uint* pixels, int w, int h, Snowflake flake, float sizeMul, float globalFade)
        {
            float radius = flake.BaseRadius * sizeMul;
            if (radius < 0.7f) radius = 0.7f;

            // Fade cleanly near physical bottom edge
            float edgeFade = 1f;
            if (flake.Y > h - 20f)
            {
                edgeFade = Math.Max(0f, 1f - (flake.Y - (h - 20f)) / 24f);
            }

            float finalOpacity = flake.Opacity * globalFade * edgeFade;
            if (finalOpacity <= 0.015f) return;

            SnowSprite sprite = (flake.Kind == SnowflakeKind.SoftCrystal && radius >= 3.2f)
                ? _atlas.GetCrystalSprite(radius, flake.Angle)
                : _atlas.GetBokehSprite(radius);

            int cx = (int)Math.Round(flake.X);
            int cy = (int)Math.Round(flake.Y);
            int half = sprite.HalfSize;
            int spriteSize = sprite.Size;

            int minX = cx - half;
            int minY = cy - half;
            int maxX = minX + spriteSize - 1;
            int maxY = minY + spriteSize - 1;

            if (maxX < 0 || minX >= w || maxY < 0 || minY >= h)
                return;

            int startX = minX < 0 ? 0 : minX;
            int startY = minY < 0 ? 0 : minY;
            int endX = maxX >= w ? w - 1 : maxX;
            int endY = maxY >= h ? h - 1 : maxY;

            // Subtle cool-white tint for distant flakes, pure luminous white for near flakes
            int tintR = (int)(244 + 11 * flake.Depth);
            int tintG = (int)(248 + 7 * flake.Depth);
            int tintB = 255;
            int opacity256 = (int)(finalOpacity * 256f);
            if (opacity256 > 256) opacity256 = 256;

            byte[] mask = sprite.Alpha;

            for (int py = startY; py <= endY; py++)
            {
                int sy = py - minY;
                int rowOffset = py * w;
                int maskRow = sy * spriteSize;

                for (int px = startX; px <= endX; px++)
                {
                    byte m = mask[maskRow + (px - minX)];
                    if (m == 0) continue;

                    int srcA = (m * opacity256) >> 8;
                    if (srcA <= 1) continue;
                    if (srcA > 255) srcA = 255;

                    int sr = (tintR * srcA) >> 8;
                    int sg = (tintG * srcA) >> 8;
                    int sb = (tintB * srcA) >> 8;

                    uint dst = pixels[rowOffset + px];
                    if (dst == 0)
                    {
                        pixels[rowOffset + px] = ((uint)srcA << 24) | ((uint)sr << 16) | ((uint)sg << 8) | (uint)sb;
                    }
                    else
                    {
                        pixels[rowOffset + px] = BlendPremul(dst, srcA, sr, sg, sb);
                    }
                }
            }
        }

        private static uint BlendPremul(uint dst, int srcA, int sr, int sg, int sb)
        {
            int invA = 255 - srcA;
            int dstA = (int)(dst >> 24);
            int dstR = (int)((dst >> 16) & 0xFF);
            int dstG = (int)((dst >> 8) & 0xFF);
            int dstB = (int)(dst & 0xFF);

            int outA = srcA + ((dstA * invA + 127) / 255);
            int outR = sr + ((dstR * invA + 127) / 255);
            int outG = sg + ((dstG * invA + 127) / 255);
            int outB = sb + ((dstB * invA + 127) / 255);

            if (outA > 255) outA = 255;
            if (outR > 255) outR = 255;
            if (outG > 255) outG = 255;
            if (outB > 255) outB = 255;

            return ((uint)outA << 24) | ((uint)outR << 16) | ((uint)outG << 8) | (uint)outB;
        }

        private void ReleaseSurface()
        {
            if (_memDc != IntPtr.Zero)
            {
                if (_oldBitmap != IntPtr.Zero)
                {
                    Win32Native.SelectObject(_memDc, _oldBitmap);
                    _oldBitmap = IntPtr.Zero;
                }
                Win32Native.DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }

            if (_dibBitmap != IntPtr.Zero)
            {
                Win32Native.DeleteObject(_dibBitmap);
                _dibBitmap = IntPtr.Zero;
            }

            _pixelBits = IntPtr.Zero;
            _width = 0;
            _height = 0;
        }

        public void Dispose()
        {
            ReleaseSurface();
        }
    }
}
