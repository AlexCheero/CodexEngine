using System.Numerics;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Waters;

/// <summary>
/// The long waves of a <see cref="WaterSurface"/>: a few trains of deep-water (Gerstner) waves about its direction. The height
/// things float on and the height the picture shows are the same sum: the renderer hands the shader these very waves with their phases at a
/// place near the eye. Worked out in doubles, so it holds far from the origin and after hours, and the same seconds always give the same water.
/// </summary>
public sealed class WaterSwell
{
    public const int Most = 8;
    /// <summary>The waves' share of the swell's length and energy, and how far each strays from its direction.</summary>
    static readonly (float Length, float Energy, float Aside)[] Trains =
        [(1, 1, 0), (.79f, .7f, .55f), (1.31f, .45f, -.4f), (.61f, .4f, -.8f), (.47f, .22f, .95f), (.36f, .13f, -.3f), (.27f, .08f, .7f), (.2f, .05f, -1f)];

    readonly Vector4[] waves = new Vector4[Most];
    readonly double[] speeds = new double[Most], starts = new double[Most];
    WaterSurface made;
    bool known;

    /// <summary>Each wave's way over the ground (x, z), its waves in a metre (radians) and its height over the still water (m).</summary>
    public ReadOnlySpan<Vector4> Waves => waves.AsSpan(0, Count);
    /// <summary>0 for still water.</summary>
    public int Count { get; private set; }
    /// <summary>How far crests lean together, 0 (sine waves) to where they would fold.</summary>
    public float Choppiness { get; private set; }
    /// <summary>The farthest the surface goes from its still level (m).</summary>
    public float Highest { get; private set; }

    /// <summary>Takes a surface's swell. The same again costs nothing.</summary>
    public void Set(in WaterSurface of)
    {
        if (known && of.SwellHeight == made.SwellHeight && of.SwellLength == made.SwellLength && of.Direction == made.Direction
            && of.Spread == made.Spread && of.Choppiness == made.Choppiness && of.Seed == made.Seed) return;
        made = of; known = true;
        Count = of.SwellHeight > 0 && of.SwellLength > 0 ? Most : 0;
        Highest = Choppiness = 0;
        if (Count == 0) return;
        float energy = 0;
        foreach (var t in Trains) energy += t.Energy;
        var random = new SwellNumbers(of.Seed);
        float steep = 0;
        for (int i = 0; i < Count; i++)
        {
            var t = Trains[i];
            float length = MathF.Max(.1f, of.SwellLength * t.Length * (.94f + .12f * random.Next())), angle = of.Direction + t.Aside * of.Spread;
            double k = Math.Tau / length;
            // (the height of a sea is four times the root of its mean square, of which each wave holds half its square)
            float amplitude = of.SwellHeight * .25f * MathF.Sqrt(2 * t.Energy / energy);
            waves[i] = new((float)Math.Cos(angle), (float)Math.Sin(angle), (float)k, amplitude);
            speeds[i] = Math.Sqrt(9.81 * k);
            starts[i] = random.Next() * Math.Tau;
            Highest += amplitude;
            steep += amplitude * (float)k;
        }
        // Past this the crests would fold over, and a place would have more than one height.
        Choppiness = MathF.Min(Math.Clamp(of.Choppiness, 0, 1), .7f / MathF.Max(steep, 1e-6f));
    }

    /// <summary>A wave's phase over (x, z) at that time, 0 to 2π: what a shader adds to the phase of a place reckoned from there.</summary>
    public float Phase(int wave, double x, double z, double seconds)
    {
        ref readonly var w = ref waves[wave];
        double phase = w.Z * (w.X * x + w.Y * z) - speeds[wave] * seconds + starts[wave];
        return (float)(phase - Math.Floor(phase / Math.Tau) * Math.Tau);
    }

    /// <summary>The surface's height over its still level above (x, z), and which way it faces there.</summary>
    public float Above(double x, double z, double seconds, out Vector3 normal)
    {
        normal = Vector3.UnitY;
        if (Count == 0) return 0;
        Span<float> phases = stackalloc float[Most];
        for (int i = 0; i < Count; i++) phases[i] = Phase(i, x, z, seconds);
        // What stands over a place was moved there by the waves: the place it came from, step by step.
        Vector2 from = default;
        if (Choppiness > 0)
            for (int step = 0; step < 8; step++)
            {
                Vector2 moved = default;
                for (int i = 0; i < Count; i++)
                {
                    ref readonly var w = ref waves[i];
                    moved += new Vector2(w.X, w.Y) * (Choppiness * w.W * MathF.Cos(phases[i] + w.Z * (w.X * from.X + w.Y * from.Y)));
                }
                from = -moved;
            }
        float height = 0, up = 1;
        Vector2 lean = default;
        for (int i = 0; i < Count; i++)
        {
            ref readonly var w = ref waves[i];
            var (s, c) = MathF.SinCos(phases[i] + w.Z * (w.X * from.X + w.Y * from.Y));
            height += w.W * s;
            lean += new Vector2(w.X, w.Y) * (w.Z * w.W * c);
            up -= Choppiness * w.Z * w.W * s;
        }
        normal = Vector3.Normalize(new(-lean.X, up, -lean.Y));
        return height;
    }

    public float Above(double x, double z, double seconds) => Above(x, z, seconds, out _);

    /// <summary>The same few numbers on every machine.</summary>
    struct SwellNumbers(int seed)
    {
        uint state = (uint)seed * 747796405u + 2891336453u;
        public float Next()
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            if (state == 0) state = 1;
            return (state >> 8) * (1f / 16777216);
        }
    }
}
