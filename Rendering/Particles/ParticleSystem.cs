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

/// <summary>
/// An effect's two techniques that draw particles: its pixel stages over ParticleCard.inc.slang's vertex stage. Trails need
/// two more, over ParticleTrailVS; without them they are not drawn.
/// </summary>
public sealed class ParticleMaterial
{
    internal readonly Effect Effect;
    internal readonly EffectTechnique Alpha, Additive, AlphaTrail, AdditiveTrail;
    internal readonly EffectParameter ViewProjection, Right, Up, Depth, View, Pages, Origin;

    /// <summary>Leaves the target's alpha as it is, for a scene that keeps something in it.</summary>
    public bool KeepsAlpha { get; init; }

    public ParticleMaterial(Effect effect, string alpha, string additive, string alphaTrail = null, string additiveTrail = null)
    {
        AlphaTrail = alphaTrail == null ? null : effect.Techniques[alphaTrail] ?? throw new ArgumentException($"no technique {alphaTrail}");
        AdditiveTrail = additiveTrail == null ? null : effect.Techniques[additiveTrail] ?? throw new ArgumentException($"no technique {additiveTrail}");
        Pages = effect.Parameters["ParticlePages"];
        Origin = effect.Parameters["ParticleOrigin"];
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
/// Update before the frame's first render pass (a dispatch ends the current one). Storage bindings 5 to 8 and 13 are used during
/// Update, 8, 10 and 11 during <see cref="Sort"/> and 9 while trails are drawn, and left empty after it. Once its lists have grown nothing here allocates.
/// </summary>
public sealed class ParticleSystem : IDisposable
{
    const int ParticleBinding = 5, EmitterBinding = 6, SpawnBinding = 7, CardBinding = 8, WayBinding = 9, KeyBinding = 10, SortedBinding = 11, WrittenWayBinding = 13;
    const int SortRun = 256, WayBytes = ParticleSimulation.WaySlots * 16;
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
        new VertexElement(64, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 5),
        new VertexElement(80, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 6));

    readonly GraphicsDevice gpu;
    readonly Effect effect;
    readonly EffectPass emit, simulate, sortKeys, sortNear, sortFar, sortGather;
    readonly EffectParameter sort;
    readonly EffectParameter run, time, plainEye;
    readonly StorageBuffer particles;
    readonly VertexBuffer cards, corners;
    readonly IndexBuffer indices;
    readonly VertexBufferBinding[] bindings = new VertexBufferBinding[2];
    StorageBuffer emitters, spawnBuffer;
    readonly ParticleSimulation cpu;
    DynamicVertexBuffer cpuCards;
    // Made when an effect first leaves trails: the places passed, and the strip a trail is drawn as.
    StorageBuffer ways, cpuWays;
    VertexBuffer trailCorners;
    IndexBuffer trailIndices;
    // Made by the first Sort.
    StorageBuffer keys;
    VertexBuffer sorted;
    bool isSorted;
    ParticleCard[] cpuSorted = [];
    float[] cpuDepths = [];
    int[] cpuOrder = [];
    DynamicVertexBuffer cpuSortedCards;
    // The textures by their number in the library, and where the table has them.
    readonly Func<string, Texture2D> textures;
    readonly List<Texture2D> loaded = new();
    readonly Vector4[] pages = new Vector4[(ParticleLibrary.MostTextures + 1) / 4];
    readonly string cache;
    static readonly SamplerState Sheet = new()
    {
        Name = "CodexEngine.Particles", Filter = TextureFilter.Linear,
        AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
    };
    // What HitScene meets.
    Texture2D metDepths;
    Matrix metView, metProjection;
    Vector3 metEye;
    readonly Vector4[] metPlanes = new Vector4[ParticleSimulation.MostPlanes];
    int metPlaneCount;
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
    public int Room => cpu.Room + spawns.Length + spawnBuffer.SizeInBytes + (cpuCards?.VertexCount ?? 0) + (cpuWays?.SizeInBytes ?? 0) + cpuSorted.Length;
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

    /// <param name="textures">
    /// Gives the texture an emitter names, which stays the caller's to dispose, or null; without it they are read from the library's folder. A device
    /// without a texture table (<see cref="GraphicsExtensions.SupportsTextureTable"/>) draws every emitter by its shape.
    /// </param>
    /// <param name="cache">Where compressed textures are kept between runs, or null.</param>
    public ParticleSystem(GraphicsDevice gpu, ParticleLibrary library, int capacity = 65536, Func<string, Texture2D> textures = null, string cache = null)
    {
        this.textures = textures; this.cache = cache;
        Array.Fill(pages, new Vector4(-1));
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
        sortKeys = effect.Techniques["SortKeys"].Passes[0]; sortNear = effect.Techniques["SortNear"].Passes[0];
        sortFar = effect.Techniques["SortFar"].Passes[0]; sortGather = effect.Techniques["SortGather"].Passes[0];
        sort = effect.Parameters["ParticleSort"];
        string table = gpu.SupportsTextureTable() ? "Pages" : "";
        Plain = new ParticleMaterial(effect, "Alpha" + table, "Additive" + table, "AlphaTrail" + table, "AdditiveTrail" + table);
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
        isSorted = false;
        Upload();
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
        if (emitterRows != Library.Table.Length)
        {
            emitterRows = Library.Table.Length;
            tail = head - fresh;
        }
        if (tail == head) { Forget(); return; }

        Meets();
        gpu.SetStorageBuffer(ParticleBinding, particles);
        gpu.SetStorageBuffer(WrittenWayBinding, ways);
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
        gpu.SetStorageBuffer(WrittenWayBinding, (StorageBuffer)null);
        effect.Parameters["MetDepths"].SetValue((Texture2D)null);
        Forget();
    }

    /// <summary>
    /// Gives emitters with <see cref="ParticleEmitter.HitScene"/> a picture to meet: eye depth in alpha
    /// (<see cref="ScreenSpaceAmbientOcclusion.Surfaces"/>), as a view with perspective drew it, usually the last frame's. It holds until it is given
    /// anew; null: they fly through.
    /// </summary>
    public void MeetPicture(Texture2D depths, in Matrix view, in Matrix projection, Vector3 eye) => (metDepths, metView, metProjection, metEye) = (depths, view, projection, eye);

    /// <summary>Gives them planes to meet, normals outward, at most four: a floor, the walls of a room. On the CPU these are all they meet.</summary>
    public void MeetPlanes(ReadOnlySpan<Plane> planes)
    {
        cpu.SetPlanes(planes);
        metPlaneCount = Math.Min(planes.Length, metPlanes.Length);
        for (int i = 0; i < metPlaneCount; i++) metPlanes[i] = new(planes[i].Normal, planes[i].D);
    }

    void Meets()
    {
        var p = effect.Parameters;
        p["MetPlanes"].SetValue(metPlanes); p["MetPlaneCount"].SetValue((float)metPlaneCount);
        bool sees = metDepths is { IsDisposed: false } && metProjection.M34 != 0;
        p["MetEye"].SetValue(new Vector4(metEye, sees ? 1 : 0));
        p["MetDepths"].SetValue(sees ? metDepths : null);
        if (!sees) return;
        p["MetClip"].SetValue(metView * metProjection);
        new ViewRays(metView, metProjection).Bind(effect, metDepths.Width, metDepths.Height);
    }

    /// <summary>
    /// Puts the alpha particles in order from the back to the front of a view, for every <see cref="Draw"/> until the next
    /// <see cref="Update"/>: smoke over sparks over dust comes out right, where without it each look is drawn oldest first. After Update and,
    /// like it, before a render pass; for another view call it again before that one's draws. Those of the CPU are sorted among themselves and
    /// drawn before the others. The cost grows with the places held on the GPU, not with what is in view.
    /// </summary>
    public void Sort(in Matrix viewProjection)
    {
        isSorted = true;
        var forward = new Vector3(viewProjection.M14, viewProjection.M24, viewProjection.M34);
        // (without perspective w says nothing: clip z grows with the distance)
        if (forward.LengthSquared() == 0) forward = new Vector3(viewProjection.M13, viewProjection.M23, viewProjection.M33);
        SortCpu(forward);
        if (tail == head || alphaUntil < clock) return;
        Plain.Depth.SetValue(new Vector4(forward, 0));
        int held = Math.Max(SortRun, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)AliveOnGpu));
        if (keys == null || keys.SizeInBytes < held * 8) { keys?.Dispose(); keys = new StorageBuffer(gpu, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(SortRun, Capacity)) * 8, false); }
        sorted ??= new VertexBuffer(gpu, CardLayout, Capacity, BufferUsage.None);
        gpu.SetStorageBuffer(CardBinding, cards);
        gpu.SetStorageBuffer(KeyBinding, keys);
        gpu.SetStorageBuffer(SortedBinding, sorted);
        run.SetValue(new Vector4(tail % Capacity, AliveOnGpu, Capacity, 0));
        Step(sortKeys, 0, 0, held / Threads);
        Step(sortNear, 0, 1, held / SortRun);
        for (int size = SortRun * 2; size <= held; size *= 2)
        {
            Step(sortFar, size, 1, held / 2 / Threads);
            for (int less = size / 2; less > SortRun; less /= 2) Step(sortFar, less, 0, held / 2 / Threads);
            Step(sortNear, 0, 0, held / SortRun);
        }
        Step(sortGather, 0, 0, (AliveOnGpu + Threads - 1) / Threads);
        gpu.SetStorageBuffer(CardBinding, (StorageBuffer)null);
        gpu.SetStorageBuffer(KeyBinding, (StorageBuffer)null);
        gpu.SetStorageBuffer(SortedBinding, (StorageBuffer)null);

        void Step(EffectPass pass, int size, int first, int groups)
        {
            sort.SetValue(new Vector4(size, first, held, 0));
            pass.Dispatch(groups);
        }
    }

    void SortCpu(Vector3 forward)
    {
        int count = cpu.Alive;
        if (count == 0) return;
        if (cpuSorted.Length < count)
        {
            int room = Math.Max(256, count * 3 / 2);
            cpuSorted = new ParticleCard[room]; cpuDepths = new float[room]; cpuOrder = new int[room];
            cpuSortedCards?.Dispose();
            cpuSortedCards = new DynamicVertexBuffer(gpu, CardLayout, room, BufferUsage.WriteOnly);
        }
        var from = cpu.CardArray;
        for (int i = 0; i < count; i++)
        {
            ref readonly var at = ref from[i].Place;
            cpuDepths[i] = -(at.X * forward.X + at.Y * forward.Y + at.Z * forward.Z);
            cpuOrder[i] = i;
        }
        Array.Sort(cpuDepths, cpuOrder, 0, count);
        for (int i = 0; i < count; i++) cpuSorted[i] = from[cpuOrder[i]];
        cpuSortedCards.SetData(cpuSorted, 0, count, SetDataOptions.Discard);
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
        if (!Library.HasTrails) return;
        var passed = cpu.Ways;
        if (cpuWays == null || cpuWays.SizeInBytes < passed.Length * 16) { cpuWays?.Dispose(); cpuWays = new StorageBuffer(gpu, Math.Max(256 * WayBytes, passed.Length * 24), true); }
        cpuWays.SetData(passed);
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
        if (Library.HasTrails && ways == null) MakeTrails();
        for (int i = loaded.Count; i < Library.Textures.Count; i++)
        {
            string name = Library.Textures[i];
            var texture = !gpu.SupportsTextureTable() ? null : textures != null ? textures(name) : Library.Folder == null ? null
                : TexturePreparation.Load(gpu, Path.Combine(Library.Folder, name), TextureUse.Colour, cache);
            loaded.Add(texture);
            if (texture == null) continue;
            int n = i + 1, place = gpu.TextureTablePlace(texture, Sheet);
            ref var four = ref pages[n >> 2];
            switch (n & 3) { case 0: four.X = place; break; case 1: four.Y = place; break; case 2: four.Z = place; break; default: four.W = place; break; }
        }
    }

    void MakeTrails()
    {
        const int Slots = ParticleSimulation.WaySlots;
        ways = new StorageBuffer(gpu, Capacity * WayBytes, false);
        trailCorners = new VertexBuffer(gpu, CornerLayout, Slots * 2, BufferUsage.None);
        var at = new Vector4[Slots * 2];
        for (int i = 0; i < Slots; i++) { at[i * 2] = new(-1, i, 0, 1); at[i * 2 + 1] = new(1, i, 0, 1); }
        trailCorners.SetData(at);
        var order = new short[(Slots - 1) * 6];
        for (int i = 0, n = 0; i < Slots - 1; i++)
        {
            int a = i * 2;
            order[n++] = (short)a; order[n++] = (short)(a + 1); order[n++] = (short)(a + 3);
            order[n++] = (short)a; order[n++] = (short)(a + 3); order[n++] = (short)(a + 2);
        }
        trailIndices = new IndexBuffer(gpu, IndexElementSize.SixteenBits, order.Length, BufferUsage.None);
        trailIndices.SetData(order);
    }

    /// <summary>Takes every particle away.</summary>
    public void Clear()
    {
        Forget();
        cpu.Clear();
        isSorted = false;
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
        with.Origin?.SetValue(RenderOrigin);
        with.Right.SetValue(new Vector4(Vector3.Normalize(across), 0));
        with.Up.SetValue(new Vector4(Vector3.Normalize(vertical), 0));
        // (without perspective w is 1 everywhere, and so is this)
        with.Depth.SetValue(new Vector4(forward, viewProjection.M44));
        float pixel = 2 / (vertical.Length() * Math.Max(1, viewportHeight));
        with.Pages?.SetValue(pages);
        gpu.BlendState = with.KeepsAlpha ? blend == ParticleBlend.Additive ? AddColour : OverColour : blend == ParticleBlend.Additive ? BlendState.Additive : BlendState.NonPremultiplied;
        gpu.DepthStencilState = DepthStencilState.DepthRead;
        gpu.RasterizerState = RasterizerState.CullNone;
        gpu.Indices = indices;
        with.Effect.CurrentTechnique = blend == ParticleBlend.Additive ? with.Additive : with.Alpha;
        if (blend == ParticleBlend.Additive || isSorted) DrawLooks(with, pixel, blend, 0, onGpu);
        else
        {
            DrawLooks(with, pixel, blend, 1, onGpu);
            DrawLooks(with, pixel, blend, 2, onGpu);
        }
        if (Library.HasTrails) DrawTrails(with, pixel, blend, onGpu);
    }

    /// <summary>
    /// Where the zero of the view given to <see cref="Draw"/> lies in the world (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: at the
    /// world's own). The particles live in the world whatever it is.
    /// </summary>
    public Vector3 RenderOrigin { get; set; }

    static readonly BlendState OverColour = new()
    {
        Name = "CodexEngine.ParticlesOver", ColorSourceBlend = Blend.SourceAlpha, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };
    static readonly BlendState AddColour = new()
    {
        Name = "CodexEngine.ParticlesAdd", ColorSourceBlend = Blend.SourceAlpha, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };

    void DrawTrails(ParticleMaterial with, float pixel, ParticleBlend blend, bool onGpu)
    {
        var technique = blend == ParticleBlend.Additive ? with.AdditiveTrail : with.AlphaTrail;
        if (technique == null) return;
        with.Effect.CurrentTechnique = technique;
        with.View.SetValue(new Vector4(pixel, (float)blend, 0, 0));
        gpu.Indices = trailIndices;
        if (cpu.Alive > 0) Runs(false, cpuWays);
        if (onGpu) Runs(true, ways);
        gpu.SetStorageBuffer(WayBinding, (StorageBuffer)null);

        void Runs(bool gpuSide, StorageBuffer passed)
        {
            gpu.SetStorageBuffer(WayBinding, passed);
            technique.Passes[0].Apply();
            Instances(gpuSide, blend, trailCorners, ParticleSimulation.WaySlots * 2, (ParticleSimulation.WaySlots - 1) * 2);
        }
    }

    /// <summary>One draw of both sides' particles: all looks (0), the puffs (1) or the others (2); the vertex stage drops the rest.</summary>
    void DrawLooks(ParticleMaterial with, float pixel, ParticleBlend blend, int looks, bool onGpu)
    {
        with.View.SetValue(new Vector4(pixel, (float)blend, looks, 0));
        with.Effect.CurrentTechnique.Passes[0].Apply();
        if (cpu.Alive > 0) Instances(false, blend, corners, 4, 2);
        if (onGpu) Instances(true, blend, corners, 4, 2);
    }

    /// <summary>One side's particles as instances of a mesh: in order from the back when <see cref="Sort"/> put the alpha ones so.</summary>
    void Instances(bool gpuSide, ParticleBlend blend, VertexBuffer mesh, int points, int triangles)
    {
        bool ordered = isSorted && blend == ParticleBlend.Alpha;
        if (!gpuSide) { DrawRun(ordered ? cpuSortedCards : cpuCards, 0, cpu.Alive, mesh, points, triangles); return; }
        if (ordered) { DrawRun(sorted, 0, AliveOnGpu, mesh, points, triangles); return; }
        int from = (int)(tail % Capacity), all = AliveOnGpu, before = Math.Min(all, Capacity - from);
        DrawRun(cards, from, before, mesh, points, triangles);
        if (all > before) DrawRun(cards, 0, all - before, mesh, points, triangles);
    }

    void DrawRun(VertexBuffer of, int from, int count, VertexBuffer mesh, int points, int triangles)
    {
        bindings[0] = new VertexBufferBinding(mesh, 0, 0);
        bindings[1] = new VertexBufferBinding(of, from, 1);
        gpu.SetVertexBuffers(bindings);
        gpu.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, points, 0, triangles, count);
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
        ways?.Dispose(); cpuWays?.Dispose(); trailCorners?.Dispose(); trailIndices?.Dispose(); keys?.Dispose(); sorted?.Dispose(); cpuSortedCards?.Dispose();
        if (textures == null) foreach (var texture in loaded) texture?.Dispose();
    }
}
