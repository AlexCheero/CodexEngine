using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>How an effect is played: where, which way, and what multiplies what its file says. Start from <see cref="At"/>.</summary>
public struct ParticleSpawn
{
    public Vector3 Position;
    /// <summary>The emitters' <see cref="ParticleEmitter.Speed"/> goes this way.</summary>
    public Vector3 Direction;
    /// <summary>The velocity of what plays it, of which the particles keep <see cref="ParticleEmitter.Inherit"/>.</summary>
    public Vector3 Velocity;
    /// <summary>Stretches the emitters' shapes.</summary>
    public Vector3 Extent;
    /// <summary>Turns the emitters' shapes about y (radians).</summary>
    public float Yaw;
    /// <summary>The height of the ground under it, for emitters that meet it; minus infinity: none.</summary>
    public float Ground;
    /// <summary>Multiplies the colours and the alpha (0 to 1).</summary>
    public Vector4 Tint;
    public float Size, Life, Speed, Count;

    public static ParticleSpawn At(Vector3 position) => new()
    {
        Position = position, Direction = Vector3.Up, Extent = Vector3.One, Ground = float.NegativeInfinity, Tint = Vector4.One, Size = 1, Life = 1, Speed = 1, Count = 1,
    };
}

/// <summary>Where particles are moved: on the GPU (the usual), or all of them on the CPU (<see cref="ParticleSimulation"/>).</summary>
public enum ParticleMode : byte { Gpu, Cpu }

/// <summary>An effect's two techniques that draw particles: its pixel stages over ParticleCard.inc.slang's vertex stage.</summary>
public sealed class ParticleMaterial
{
    internal readonly Effect Effect;
    internal readonly EffectTechnique Alpha, Additive;
    internal readonly EffectParameter ViewProjection, Right, Up, Depth, View;

    public ParticleMaterial(Effect effect, string alpha, string additive)
    {
        Effect = effect;
        Alpha = effect.Techniques[alpha] ?? throw new ArgumentException($"no technique {alpha}");
        Additive = effect.Techniques[additive] ?? throw new ArgumentException($"no technique {additive}");
        ViewProjection = effect.Parameters["ViewProjection"];
        Right = effect.Parameters["ParticleRight"]; Up = effect.Parameters["ParticleUp"];
        Depth = effect.Parameters["ParticleDepth"]; View = effect.Parameters["ParticleView"];
    }
}

/// <summary>
/// Particles on the GPU (Docs/Particles.md). The CPU only says what to play (<see cref="Play"/>, <see cref="Stream"/>) and
/// uploads that list once a frame; <see cref="Update"/> dispatches Shaders/Particles.slang, which makes the new particles,
/// moves the live ones and writes the cards the draws take as instances. Nothing comes back to the CPU.
/// <para>
/// Effects marked <see cref="ParticleEffect.Cpu"/> are moved on the CPU instead, so the game can read where they landed
/// (<see cref="Landings"/>); with <see cref="Mode"/> set to <see cref="ParticleMode.Cpu"/> all are. They look and draw the same.
/// </para>
/// <para>
/// They live in a ring: a frame's new ones follow the last frame's, and a run is let go when its longest life is over, so no
/// free list is needed and those alive keep their order. A full ring loses its oldest.
/// </para>
/// Update before the frame's first render pass (a dispatch ends the current one). Storage bindings 5 to 8 are used during
/// Update and left empty after it. Once its lists have grown nothing here allocates.
/// </summary>
public sealed class ParticleSystem : IDisposable
{
    const int ParticleBinding = 5, EmitterBinding = 6, SpawnBinding = 7, CardBinding = 8;
    const int Threads = 64, ParticleBytes = 80, SpawnBytes = 112, MaxRuns = 1024;

    /// <summary>Particles.slang's Spawn (<see cref="SpawnBytes"/>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Spawn
    {
        public Vector4 Place, Direction, Velocity, Extent, Tint, Factors;
        public uint First, Count, Emitter, Seed;
    }

    static readonly VertexDeclaration CornerLayout = new(new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.Position, 0));
    static readonly VertexDeclaration CardLayout = new(
        new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
        new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3),
        new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 4),
        new VertexElement(64, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 5));

    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectPass emit, simulate;
    readonly EffectParameter run, time, plainEye;
    readonly StorageBuffer particles;
    readonly VertexBuffer cards, corners;
    readonly IndexBuffer indices;
    readonly VertexBufferBinding[] bindings = new VertexBufferBinding[2];
    StorageBuffer emitters, spawnBuffer;
    readonly ParticleSimulation cpu;
    DynamicVertexBuffer cpuCards;
    ParticleMode mode;
    int emittersVersion = -1, emitterRows;

    // What was asked for since the last Update: the spawns, the particles they make and the longest any of them lasts.
    Spawn[] spawns = new Spawn[256];
    int spawnCount, fresh;
    float freshLife, freshAlpha, freshAdditive;
    /// <summary>The frames' runs still alive: where each ends and when its last particle dies, oldest first.</summary>
    readonly (long End, double Dies)[] runs = new (long, double)[MaxRuns];
    int firstRun, runCount;
    /// <summary>The live particles, counted since the start: [tail, head).</summary>
    long tail, head;
    double clock;
    /// <summary>Until when a particle of each blend may be alive.</summary>
    double alphaUntil = -1, additiveUntil = -1;
    uint seed = 1;

    /// <summary>The effects it plays.</summary>
    public ParticleLibrary Library { get; }
    /// <summary>The most particles at once.</summary>
    public int Capacity { get; }
    /// <summary>Particles kept on both sides (on the GPU some of them may have died before the rest of their frame's).</summary>
    public int Alive => AliveOnGpu + cpu.Alive;
    /// <summary>Places held on the GPU: at least as many as live there, as a frame's run is let go when its longest life is over.</summary>
    public int AliveOnGpu => (int)(head - tail);
    public int AliveOnCpu => cpu.Alive;
    /// <summary>What its lists and buffers have room for: it goes up when one grows to hold more at once than ever (the only time playing or updating allocates).</summary>
    public int Room => cpu.Room + spawns.Length + spawnBuffer.SizeInBytes + (cpuCards?.VertexCount ?? 0);
    /// <summary>Where the last <see cref="Update"/>'s CPU particles met the ground. Mark an effect <see cref="ParticleEffect.Cpu"/> to have its own here in either mode.</summary>
    public ReadOnlySpan<ParticleLanding> Landings => cpu.Landings;
    /// <summary>The switch between the two. What is flying when it changes goes.</summary>
    public ParticleMode Mode
    {
        get => mode;
        set { if (mode != value) { mode = value; Clear(); } }
    }
    /// <summary>Draws plainly, unlit, for a display target.</summary>
    public ParticleMaterial Plain { get; }

    public ParticleSystem(GraphicsDevice gpu, ParticleLibrary library, int capacity = 65536)
    {
        this.gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        Library = library ?? throw new ArgumentNullException(nameof(library));
        Capacity = Math.Max(Threads, capacity);
        using (var stream = typeof(ParticleSystem).Assembly.GetManifestResourceStream("CodexEngine.Rendering.Particles.cfx")
            ?? throw new InvalidOperationException("Particles.cfx is not embedded in CodexEngine.Rendering"))
        {
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            effect = new Effect(gpu, bytes);
        }
        emit = effect.Techniques["Emit"].Passes[0];
        simulate = effect.Techniques["Simulate"].Passes[0];
        run = effect.Parameters["ParticleRun"]; time = effect.Parameters["ParticleTime"];
        plainEye = effect.Parameters["EyePosition"];
        Plain = new ParticleMaterial(effect, "Alpha", "Additive");
        particles = new StorageBuffer(gpu, Capacity * ParticleBytes, false);
        cards = new VertexBuffer(gpu, CardLayout, Capacity, BufferUsage.None);
        corners = new VertexBuffer(gpu, CornerLayout, 4, BufferUsage.None);
        corners.SetData(new Vector4[] { new(-1, -1, 0, 1), new(1, -1, 0, 1), new(1, 1, 0, 1), new(-1, 1, 0, 1) });
        indices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, 6, BufferUsage.None);
        indices.SetData(new short[] { 0, 1, 2, 0, 2, 3 });
        spawnBuffer = new StorageBuffer(gpu, spawns.Length * SpawnBytes, true);
        cpu = new ParticleSimulation(library);
    }

    /// <summary>0 to 1 (xorshift: it decides how many here; the particles draw their own numbers).</summary>
    float Next()
    {
        seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
        return (seed >> 8) * (1f / 16777216);
    }

    /// <summary>Throws an effect's bursts (<see cref="ParticleEmitter.Count"/>).</summary>
    public void Play(int effect, in ParticleSpawn at)
    {
        var list = Library[effect].Emitters;
        for (int i = 0; i < list.Count; i++)
        {
            int n = Burst(list[i], at.Count, Next(), Next());
            if (n > 0) Add(effect, i, at, n, 0);
        }
    }

    /// <summary>How many an emitter throws in one play: a whole number between the ends, each as likely, then scaled and rounded.</summary>
    internal static int Burst(ParticleEmitter e, float scale, float chance, float draw)
    {
        if (!e.Enabled || e.Count.Max <= 0 || e.Chance < 1 && chance >= e.Chance) return 0;
        return (int)(MathF.Min(e.Count.Max, MathF.Floor(e.Count.Min + draw * (e.Count.Max - e.Count.Min + 1))) * scale + .5f);
    }

    /// <summary>How many an emitter streams in a step (the part left over is a chance of one more).</summary>
    internal static int Streamed(ParticleEmitter e, float scale, float dt, float draw) => e.Enabled && e.Rate > 0 ? (int)(e.Rate * scale * dt + draw) : 0;

    /// <summary>Throws what an effect streams (<see cref="ParticleEmitter.Rate"/>) in <paramref name="dt"/> seconds; call it every frame it goes on.</summary>
    public void Stream(int effect, in ParticleSpawn at, float dt)
    {
        var list = Library[effect].Emitters;
        for (int i = 0; i < list.Count; i++)
        {
            int n = Streamed(list[i], at.Count, dt, Next());
            if (n > 0) Add(effect, i, at, n, dt);
        }
    }

    void Add(int effect, int emitter, in ParticleSpawn at, int count, float spread)
    {
        var of = Library[effect];
        if (mode == ParticleMode.Cpu || of.Cpu) { cpu.Emit(effect, emitter, at, count, spread); return; }
        var e = of.Emitters[emitter];
        count = Math.Min(count, Capacity - fresh);
        if (count <= 0) return;
        if (spawnCount == spawns.Length) Array.Resize(ref spawns, spawns.Length * 2);
        Next();
        spawns[spawnCount++] = new Spawn
        {
            Place = new(at.Position, Math.Max(at.Ground, -1e9f)), Direction = new(at.Direction, at.Yaw), Velocity = new(at.Velocity, spread), Extent = new(at.Extent, at.Size), Tint = at.Tint,
            Factors = new(at.Life, at.Speed, 0, 0), First = (uint)fresh, Count = (uint)count, Emitter = (uint)(Library.First(effect) + emitter), Seed = seed,
        };
        fresh += count;
        float lasts = e.Delay + e.Duration + spread + Math.Max(e.Life.Min, e.Life.Max) * at.Life;
        freshLife = Math.Max(freshLife, lasts);
        if (e.Blend == ParticleBlend.Additive) freshAdditive = Math.Max(freshAdditive, lasts); else freshAlpha = Math.Max(freshAlpha, lasts);
    }

    /// <summary>Makes what was asked for since the last time and moves everything on by <paramref name="dt"/> seconds (0: as it stands).</summary>
    public void Update(float dt)
    {
        dt = Math.Clamp(dt, 0, .25f);
        StepCpu(dt);
        clock += dt;
        if (fresh > 0)
        {
            head += fresh;
            // (a margin: the GPU adds the steps up in floats)
            double dies = clock + freshLife + .1;
            if (runCount == MaxRuns)
            {
                ref var newest = ref runs[(firstRun + runCount - 1) % MaxRuns];
                newest = (head, Math.Max(newest.Dies, dies));
            }
            else runs[(firstRun + runCount++) % MaxRuns] = (head, dies);
            if (freshAlpha > 0) alphaUntil = Math.Max(alphaUntil, clock + freshAlpha + .1);
            if (freshAdditive > 0) additiveUntil = Math.Max(additiveUntil, clock + freshAdditive + .1);
        }
        while (runCount > 0 && (runs[firstRun].Dies <= clock || runs[firstRun].End <= head - Capacity))
        {
            tail = runs[firstRun].End;
            firstRun = (firstRun + 1) % MaxRuns;
            runCount--;
        }
        tail = Math.Max(tail, head - Capacity);
        // (emitters added or taken away: the live ones' numbers no longer hold)
        if (emittersVersion != Library.Version && emitterRows != Library.Table.Length)
        {
            emitterRows = Library.Table.Length;
            tail = head - fresh;
        }
        if (tail == head) { Forget(); return; }

        Upload();
        gpu.SetStorageBuffer(ParticleBinding, particles);
        gpu.SetStorageBuffer(EmitterBinding, emitters);
        gpu.SetStorageBuffer(CardBinding, cards);
        time.SetValue(new Vector4(dt, (float)(clock % 3600), 0, 0));
        if (fresh > 0)
        {
            spawnBuffer.SetData<Spawn>(spawns.AsSpan(0, spawnCount));
            gpu.SetStorageBuffer(SpawnBinding, spawnBuffer);
            run.SetValue(new Vector4((head - fresh) % Capacity, fresh, Capacity, spawnCount));
            emit.Dispatch((fresh + Threads - 1) / Threads);
        }
        run.SetValue(new Vector4(tail % Capacity, AliveOnGpu, Capacity, 0));
        simulate.Dispatch((AliveOnGpu + Threads - 1) / Threads);
        gpu.SetStorageBuffer(ParticleBinding, (StorageBuffer)null);
        gpu.SetStorageBuffer(EmitterBinding, (StorageBuffer)null);
        gpu.SetStorageBuffer(SpawnBinding, (StorageBuffer)null);
        gpu.SetStorageBuffer(CardBinding, (StorageBuffer)null);
        Forget();
    }

    void StepCpu(float dt)
    {
        cpu.Step(dt);
        var made = cpu.Cards;
        if (made.Length == 0) return;
        if (cpuCards == null || cpuCards.VertexCount < made.Length)
        {
            cpuCards?.Dispose();
            cpuCards = new DynamicVertexBuffer(gpu, CardLayout, Math.Max(256, made.Length * 3 / 2), BufferUsage.WriteOnly);
        }
        cpuCards.SetData(cpu.CardArray, 0, made.Length, SetDataOptions.Discard);
    }

    void Forget() { spawnCount = fresh = 0; freshLife = freshAlpha = freshAdditive = 0; }

    void Upload()
    {
        if (spawnBuffer.SizeInBytes < spawns.Length * SpawnBytes) { spawnBuffer.Dispose(); spawnBuffer = new StorageBuffer(gpu, spawns.Length * SpawnBytes, true); }
        if (emittersVersion == Library.Version) return;
        emittersVersion = Library.Version;
        var table = Library.Table;
        if (emitters == null || emitters.SizeInBytes < table.Length * 16) { emitters?.Dispose(); emitters = new StorageBuffer(gpu, table.Length * 16, false); }
        if (table.Length > 0) emitters.SetData(table);
    }

    /// <summary>Takes every particle away.</summary>
    public void Clear()
    {
        Forget();
        cpu.Clear();
        tail = head; runCount = 0;
        alphaUntil = additiveUntil = -1;
    }

    /// <summary>
    /// Draws the particles of one blend as the last <see cref="Update"/> left them, against the bound depth and without
    /// writing it. Among the alpha ones the puffs go first, then the solid ones (cards, streaks, wings), so chips and drops are
    /// not lost in the dust thrown with them. Draw the alpha ones first. The effect's own parameters (light, fog, the eye) are the caller's to set.
    /// </summary>
    public void Draw(ParticleMaterial with, in Matrix viewProjection, int viewportHeight, ParticleBlend blend)
    {
        bool onGpu = tail != head && (blend == ParticleBlend.Additive ? additiveUntil : alphaUntil) >= clock;
        if (!onGpu && cpu.Alive == 0) return;
        // The camera's axes out of the matrix: clip w is the depth along its forward.
        var forward = new Vector3(viewProjection.M14, viewProjection.M24, viewProjection.M34);
        var across = new Vector3(viewProjection.M11, viewProjection.M21, viewProjection.M31);
        var vertical = new Vector3(viewProjection.M12, viewProjection.M22, viewProjection.M32);
        with.ViewProjection?.SetValue(viewProjection);
        with.Right.SetValue(new Vector4(Vector3.Normalize(across), 0));
        with.Up.SetValue(new Vector4(Vector3.Normalize(vertical), 0));
        // (without perspective w is 1 everywhere, and so is this)
        with.Depth.SetValue(new Vector4(forward, viewProjection.M44));
        float pixel = 2 / (vertical.Length() * Math.Max(1, viewportHeight));
        gpu.BlendState = blend == ParticleBlend.Additive ? BlendState.Additive : BlendState.NonPremultiplied;
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        gpu.RasterizerState = RasterizerState.CullNone;
        gpu.Indices = indices;
        with.Effect.CurrentTechnique = blend == ParticleBlend.Additive ? with.Additive : with.Alpha;
        if (blend == ParticleBlend.Additive) { DrawLooks(with, pixel, blend, 0, onGpu); return; }
        DrawLooks(with, pixel, blend, 1, onGpu);
        DrawLooks(with, pixel, blend, 2, onGpu);
    }

    /// <summary>One draw of both sides' particles: all looks (0), the puffs (1) or the others (2); the vertex stage drops the rest.</summary>
    void DrawLooks(ParticleMaterial with, float pixel, ParticleBlend blend, int looks, bool onGpu)
    {
        with.View.SetValue(new Vector4(pixel, (float)blend, looks, 0));
        with.Effect.CurrentTechnique.Passes[0].Apply();
        if (cpu.Alive > 0) DrawRun(cpuCards, 0, cpu.Alive);
        if (!onGpu) return;
        int from = (int)(tail % Capacity), all = AliveOnGpu, before = Math.Min(all, Capacity - from);
        DrawRun(cards, from, before);
        if (all > before) DrawRun(cards, 0, all - before);
    }

    void DrawRun(VertexBuffer of, int from, int count)
    {
        bindings[0] = new VertexBufferBinding(corners, 0, 0);
        bindings[1] = new VertexBufferBinding(of, from, 1);
        gpu.SetVertexBuffers(bindings);
        gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 4, 0, 2, count);
    }

    /// <summary>Draws both blends with <see cref="Plain"/>.</summary>
    public void DrawPlain(in Matrix viewProjection, Vector3 eye, int viewportHeight)
    {
        plainEye.SetValue(eye);
        Draw(Plain, viewProjection, viewportHeight, ParticleBlend.Alpha);
        Draw(Plain, viewProjection, viewportHeight, ParticleBlend.Additive);
    }

    public void Dispose()
    {
        effect.Dispose(); particles.Dispose(); cards.Dispose(); corners.Dispose(); indices.Dispose();
        emitters?.Dispose(); spawnBuffer.Dispose(); cpuCards?.Dispose();
    }
}
