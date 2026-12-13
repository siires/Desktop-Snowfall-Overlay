namespace DesktopSnowfallOverlay.Simulation
{
    public enum SnowflakeKind : byte
    {
        SoftBokeh = 0,      // Soft blurred radial flake (distant / atmospheric)
        SoftCrystal = 1,    // Delicate 6-lobed soft crystalline flake
        MicroSlide = 2      // Tiny particle sliding/detaching from snow drift
    }

    public struct Snowflake
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Depth;            // 0.25 (far) .. 1.0 (near)
        public float BaseRadius;       // Unscaled base radius in px
        public float Opacity;          // 0.25 .. 0.95
        public float SwayPhase;
        public float SwayFrequency;
        public float SwayAmplitude;
        public float Angle;            // Radians
        public float AngularVelocity;  // Radians/sec
        public float Life;             // Used for MicroSlide particles
        public float MaxLife;
        public SnowflakeKind Kind;
        public byte Variant;           // Sprite variant index
    }
}
