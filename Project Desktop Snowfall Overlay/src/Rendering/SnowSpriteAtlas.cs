using System;

namespace DesktopSnowfallOverlay.Rendering
{
    public sealed class SnowSprite
    {
        public readonly int Size;
        public readonly int HalfSize;
        public readonly byte[] Alpha; // Row-major 0..255

        public SnowSprite(int size, byte[] alpha)
        {
            Size = size;
            HalfSize = size / 2;
            Alpha = alpha;
        }
    }

    public sealed class SnowSpriteAtlas
    {
        // Quantized sizes from ~2px diameter up to ~30px diameter
        private static readonly float[] BokehRadii = { 1.2f, 1.8f, 2.5f, 3.4f, 4.5f, 5.8f, 7.5f, 9.5f, 12.0f };
        private static readonly float[] CrystalRadii = { 3.8f, 5.0f, 6.5f, 8.2f, 10.5f, 13.0f };
        private const int CrystalAngleSteps = 15; // Covers 0..60 deg (6-fold symmetry)

        private readonly SnowSprite[] _bokehSprites;
        private readonly SnowSprite[,] _crystalSprites;

        public SnowSpriteAtlas()
        {
            _bokehSprites = new SnowSprite[BokehRadii.Length];
            for (int i = 0; i < BokehRadii.Length; i++)
            {
                _bokehSprites[i] = BuildBokehSprite(BokehRadii[i]);
            }

            _crystalSprites = new SnowSprite[CrystalRadii.Length, CrystalAngleSteps];
            for (int r = 0; r < CrystalRadii.Length; r++)
            {
                for (int a = 0; a < CrystalAngleSteps; a++)
                {
                    double angle = (Math.PI / 3.0) * (a / (double)CrystalAngleSteps);
                    _crystalSprites[r, a] = BuildCrystalSprite(CrystalRadii[r], angle);
                }
            }
        }

        public SnowSprite GetBokehSprite(float radius)
        {
            int best = 0;
            float bestDiff = Math.Abs(BokehRadii[0] - radius);
            for (int i = 1; i < BokehRadii.Length; i++)
            {
                float d = Math.Abs(BokehRadii[i] - radius);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            return _bokehSprites[best];
        }

        public SnowSprite GetCrystalSprite(float radius, float angleRadians)
        {
            int bestR = 0;
            float bestDiff = Math.Abs(CrystalRadii[0] - radius);
            for (int i = 1; i < CrystalRadii.Length; i++)
            {
                float d = Math.Abs(CrystalRadii[i] - radius);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    bestR = i;
                }
            }

            double sixtyDeg = Math.PI / 3.0;
            double wrapped = angleRadians % sixtyDeg;
            if (wrapped < 0) wrapped += sixtyDeg;
            int angleIdx = (int)((wrapped / sixtyDeg) * CrystalAngleSteps) % CrystalAngleSteps;

            return _crystalSprites[bestR, angleIdx];
        }

        private static SnowSprite BuildBokehSprite(float radius)
        {
            int half = Math.Max(2, (int)Math.Ceiling(radius * 1.65f));
            int size = half * 2 + 1;
            var alpha = new byte[size * size];

            double invR = 1.0 / Math.Max(0.8, radius);

            for (int y = 0; y < size; y++)
            {
                double dy = y - half;
                for (int x = 0; x < size; x++)
                {
                    double dx = x - half;
                    double d = Math.Sqrt(dx * dx + dy * dy) * invR;

                    // Soft luminous core + smooth atmospheric halo
                    double core = Math.Exp(-d * d * 2.4);
                    double halo = 0.35 * Math.Exp(-d * d * 0.85);
                    double val = core + halo;
                    if (d > 1.55) val *= Math.Max(0.0, 1.0 - (d - 1.55) / 0.15);
                    if (val > 1.0) val = 1.0;

                    alpha[y * size + x] = (byte)Math.Round(val * 255.0);
                }
            }

            return new SnowSprite(size, alpha);
        }

        private static SnowSprite BuildCrystalSprite(float radius, double baseAngle)
        {
            int half = Math.Max(4, (int)Math.Ceiling(radius * 1.45f));
            int size = half * 2 + 1;
            var alpha = new byte[size * size];

            double armLen = radius * 1.05;
            double sigmaCore = Math.Max(0.9, radius * 0.28);
            double sigmaArm = Math.Max(0.55, radius * 0.13);

            // Precompute 6 arm unit vectors + subtle secondary branches
            var cosA = new double[6];
            var sinA = new double[6];
            for (int k = 0; k < 6; k++)
            {
                double theta = baseAngle + k * (Math.PI / 3.0);
                cosA[k] = Math.Cos(theta);
                sinA[k] = Math.Sin(theta);
            }

            for (int y = 0; y < size; y++)
            {
                double py = y - half;
                for (int x = 0; x < size; x++)
                {
                    double px = x - half;
                    double r2 = px * px + py * py;
                    double r = Math.Sqrt(r2);

                    if (r > radius * 1.45)
                    {
                        alpha[y * size + x] = 0;
                        continue;
                    }

                    // Soft central glow
                    double val = 0.82 * Math.Exp(-r2 / (2.0 * sigmaCore * sigmaCore));

                    // Soft 6-fold crystalline arms
                    for (int k = 0; k < 6; k++)
                    {
                        double proj = px * cosA[k] + py * sinA[k];
                        if (proj <= 0 || proj > armLen) continue;

                        double perp = Math.Abs(-px * sinA[k] + py * cosA[k]);
                        double taper = 1.0 - (proj / armLen) * 0.45;
                        double armVal = 0.78 * taper * Math.Exp(-(perp * perp) / (2.0 * sigmaArm * sigmaArm));

                        // Fade cleanly at arm tip
                        if (proj > armLen * 0.78)
                        {
                            armVal *= Math.Max(0.0, (armLen - proj) / (armLen * 0.22));
                        }

                        if (armVal > val) val = armVal;
                    }

                    // Subtle soft outer bokeh veil so it feels organic rather than razor-sharp
                    double veil = 0.22 * Math.Exp(-r2 / (2.0 * (radius * 0.62) * (radius * 0.62)));
                    val = Math.Min(1.0, val + veil * (1.0 - val));

                    alpha[y * size + x] = (byte)Math.Round(val * 255.0);
                }
            }

            return new SnowSprite(size, alpha);
        }
    }
}
