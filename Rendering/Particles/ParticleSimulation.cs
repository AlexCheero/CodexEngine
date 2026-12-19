using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering;

/// <summary>A particle that met the ground for the first time, as <see cref="ParticleSimulation.Landings"/> tells it.</summary>
public readonly record struct ParticleLanding(int Effect, Vector3 Position, Vector3 Velocity, float Size);

/// <summary>A particle as the draws take it: an instance of ParticleCard.inc.slang's ParticleVertex, after its corner.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ParticleCard
{
    /// <summary>Where, and its size (0: none).</summary>
    public Vector4 Place;
    public Vector4 Tail, Color, Look, Light;
}

/// <summary>
/// The particles of Shaders/Particles.slang on the CPU, step for step from the same emitter table, with no GPU in it: for
/// effects whose outcome the game needs back (<see cref="Landings"/>), for checks, and for <see cref="ParticleMode.Cpu"/>.
/// A change to one of the two is made in the other too. Once its arrays have grown nothing here allocates.
/// </summary>
public sealed class ParticleSimulation
{
    struct Particle
    {
        public Vector3 Place, Velocity;
        public float Age, Life, Size, Grow, Ground, Phase, Spin, Mix, Bounces;
        public int Emitter, Effect;
        public Vector4 Tint;
        public bool Landed;
    }
    /// <summary><see cref="Particle.Bounces"/> of one that lies still.</summary>
    const float Still = 100;

    readonly ParticleLibrary library;
    Particle[] particles = new Particle[256];
    ParticleCard[] cards = new ParticleCard[256];
    ParticleLanding[] landings = new ParticleLanding[32];
    int count, landed, rows;
    double clock;
    uint seed;

    /// <summary>The most at once; past it nothing new is made.</summary>
    public int Capacity { get; }
    public int Alive => count;
    /// <summary>What its lists have room for: it goes up when one grows to hold more at once than ever.</summary>
    public int Room => particles.Length + landings.Length;
    /// <summary>The live ones as the last <see cref="Step"/> left them, oldest first.</summary>
    public ReadOnlySpan<ParticleCard> Cards => cards.AsSpan(0, count);
    internal ParticleCard[] CardArray => cards;
    /// <summary>Those that met the ground in the last <see cref="Step"/>.</summary>
    public ReadOnlySpan<ParticleLanding> Landings => landings.AsSpan(0, landed);

    public ParticleSimulation(ParticleLibrary library, int capacity = 16384, uint seed = 1)
    {
        this.library = library ?? throw new ArgumentNullException(nameof(library));
        Capacity = Math.Max(1, capacity);
        this.seed = Math.Max(1, seed);
    }

    public void Clear() { count = landed = 0; }

    float Next()
    {
        seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
        return (seed >> 8) * (1f / 16777216);
    }
    float Between(float a, float b) => a + (b - a) * Next();
    Vector3 Unit()
    {
        float y = Next() * 2 - 1, a = Next() * MathF.Tau, k = MathF.Sqrt(Math.Max(0, 1 - y * y));
        return new Vector3(k * MathF.Cos(a), y, k * MathF.Sin(a));
    }

    /// <summary>Throws an effect's bursts, as <see cref="ParticleSystem.Play"/>.</summary>
    public void Play(int effect, in ParticleSpawn at)
    {
        var list = library[effect].Emitters;
        for (int i = 0; i < list.Count; i++) if (ParticleSystem.Burst(list[i], at.Count, Next(), Next()) is > 0 and var n) Emit(effect, i, at, n, 0);
    }

    /// <summary>Throws what an effect streams in <paramref name="dt"/> seconds, as <see cref="ParticleSystem.Stream"/>.</summary>
    public void Stream(int effect, in ParticleSpawn at, float dt)
    {
        var list = library[effect].Emitters;
        for (int i = 0; i < list.Count; i++) if (ParticleSystem.Streamed(list[i], at.Count, dt, Next()) is > 0 and var n) Emit(effect, i, at, n, dt);
    }

    /// <summary>EmitParticles in Particles.slang.</summary>
    internal void Emit(int effect, int emitter, in ParticleSpawn s, int number, float spread)
    {
        Fit();
        number = Math.Min(number, Capacity - count);
        if (number <= 0) return;
        if (count + number > particles.Length)
        {
            int size = particles.Length;
            while (size < count + number) size *= 2;
            Array.Resize(ref particles, size); Array.Resize(ref cards, size);
        }
        int row = library.First(effect) + emitter;
        var e = library.Table.Slice(row * ParticleLibrary.Rows, ParticleLibrary.Rows);
        int shape = (int)(e[0].X + .5f);
        var reach = new Vector3(e[1].X, e[1].Y, e[1].Z) * s.Extent;
        float turnS = MathF.Sin(s.Yaw), turnC = MathF.Cos(s.Yaw);
        for (int n = 0; n < number; n++)
        {
            var at = Vector3.Zero;
            var away = Unit();
            if (shape == 1)
            {
                if (e[0].Z > .5f) away.Y = MathF.Abs(away.Y);
                at = away * (e[0].Y > .5f ? 1 : MathF.Cbrt(Next())) * reach;
            }
            else if (shape == 2)
            {
                at = new Vector3(Next() * 2 - 1, Next() * 2 - 1, Next() * 2 - 1);
                if (at.LengthSquared() > 1e-6f) away = Vector3.Normalize(at);
                at *= reach;
            }
            else if (shape >= 3)
            {
                float a = Next() * MathF.Tau;
                away = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                at = away * (shape == 4 ? 1 : MathF.Sqrt(Next())) * reach;
            }
            at += new Vector3(e[2].X, e[2].Y, e[2].Z);
            at = new Vector3(at.X * turnC + at.Z * turnS, at.Y, at.Z * turnC - at.X * turnS);
            away = new Vector3(away.X * turnC + away.Z * turnS, away.Y, away.Z * turnC - away.X * turnS);

            var way = s.Direction + Unit() * e[0].W;
            way = way.LengthSquared() > 1e-8f ? Vector3.Normalize(way) : Vector3.Up;
            var v = way * Between(e[3].X, e[3].Y) + Unit() * Between(e[3].Z, e[3].W) + away * Between(e[4].Z, e[4].W);
            v.Y += Between(e[4].X, e[4].Y);
            particles[count++] = new Particle
            {
                Velocity = v * s.Speed + s.Velocity * e[1].W, Life = Math.Max(.001f, Between(e[5].X, e[5].Y) * s.Life),
                Place = s.Position + at, Age = -(e[6].Z + e[6].W * Next() + spread * Next()),
                Size = Between(e[5].Z, e[5].W) * s.Size, Grow = Between(e[6].X, e[6].Y) * s.Size, Ground = s.Ground, Phase = Next() * MathF.Tau,
                Spin = Between(e[9].X, e[9].Y), Mix = Next(), Emitter = row, Effect = effect, Tint = s.Tint,
            };
        }
    }

    /// <summary>Emitters added to the library or taken away: the live ones' numbers no longer hold.</summary>
    void Fit()
    {
        if (rows == library.Table.Length) return;
        rows = library.Table.Length;
        count = 0;
    }

    static Vector3 Eddies(Vector3 q) => new Vector3(
        MathF.Sin(q.Y * 1.9f + .4f) + MathF.Cos(q.Z * 1.3f + 1.7f), MathF.Sin(q.Z * 1.7f + .6f) + MathF.Cos(q.X * 1.4f + 2.1f), MathF.Sin(q.X * 1.6f + 1.1f) + MathF.Cos(q.Y * 1.2f + .3f)) * .5f;

    /// <summary>Moves everything on and works out the cards: SimulateParticles in Particles.slang.</summary>
    public void Step(float dt)
    {
        Fit();
        landed = 0;
        dt = Math.Clamp(dt, 0, .25f);
        clock += dt;
        float time = (float)(clock % 3600) * .35f;
        var table = library.Table;
        int write = 0;
        for (int i = 0; i < count; i++)
        {
            ref var p = ref particles[i];
            p.Age += dt;
            if (p.Age >= p.Life) continue;
            var e = table.Slice(p.Emitter * ParticleLibrary.Rows, ParticleLibrary.Rows);
            if (p.Age >= 0)
            {
                // (one born within this step moves for the part of it since)
                float step = Math.Min(p.Age, dt);
                if (p.Bounces < Still && step > 0) Move(ref p, e, step, time);
                if (p.Age >= p.Life) continue;
                Card(in p, e, out cards[write]);
            }
            else cards[write] = default;
            if (write != i) particles[write] = p;
            write++;
        }
        count = write;
    }

    void Move(ref Particle p, ReadOnlySpan<Vector4> e, float dt, float time)
    {
        var v = p.Velocity;
        v.Y -= e[7].Y * dt;
        if (e[7].Z > 0) v += Eddies(p.Place / e[7].W + new Vector3(time)) * (e[7].Z * dt);
        v *= MathF.Exp(-e[7].X * dt);
        p.Phase += p.Spin * dt;
        float sway = e[9].Z * MathF.Sin(p.Phase * .5f);
        p.Place += (v + new Vector3(MathF.Cos(p.Phase * .23f), 0, MathF.Sin(p.Phase * .23f)) * sway) * dt;
        if (e[8].X > .5f && p.Place.Y <= p.Ground && v.Y <= 0)
        {
            p.Place.Y = p.Ground;
            if (!p.Landed)
            {
                p.Landed = true;
                if (landed == landings.Length) Array.Resize(ref landings, landed * 2);
                landings[landed++] = new ParticleLanding(p.Effect, p.Place, v, p.Size);
            }
            if (e[8].W >= 0) p.Life = Math.Min(p.Life, p.Age + e[8].W);
            if (p.Bounces < e[9].W && -v.Y > .5f)
            {
                p.Bounces++; p.Spin *= .5f;
                v = new Vector3(v.X * e[8].Z, -v.Y * e[8].Y, v.Z * e[8].Z);
            }
            else { p.Bounces = Still; v = Vector3.Zero; }
        }
        p.Velocity = v;
    }

    static float Part(in Vector4 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : i == 2 ? v.Z : v.W;

    static void Card(in Particle p, ReadOnlySpan<Vector4> e, out ParticleCard card)
    {
        float at = Math.Clamp(p.Age / p.Life, 0, 1) * 15;
        int k = Math.Min((int)at, 14);
        float part = at - k;
        float grown = MathHelper.Lerp(Part(e[15 + k / 4], k % 4), Part(e[15 + (k + 1) / 4], (k + 1) % 4), part);
        var color = Vector4.Lerp(e[13], e[14], p.Mix) * Vector4.Lerp(e[19 + k], e[20 + k], part) * p.Tint;
        if (e[12].X > 0) color.W *= Math.Clamp(p.Age / e[12].X, 0, 1);
        if (e[12].Y > 0) color.W *= Math.Clamp((p.Life - p.Age) / e[12].Y, 0, 1);
        if (e[12].Z > .5f) color.W *= Math.Max(0, MathF.Sin(p.Phase));
        bool lying = p.Bounces >= Still;
        card.Place = new Vector4(p.Place, Math.Max(0, p.Size * grown + p.Grow * p.Age));
        card.Tail = new Vector4(lying ? new Vector3(0, .002f, 0) : p.Velocity * e[2].W, p.Phase);
        card.Color = Vector4.Clamp(color, Vector4.Zero, Vector4.One);
        card.Look = e[10];
        if (lying) card.Look.X += 8;
        card.Light = e[11];
    }
}
