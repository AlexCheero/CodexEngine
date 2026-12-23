using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering;

/// <summary>
/// The effects of a folder (<c>Content/Particles/Fire/ground.particles.json</c> is <c>Fire/ground</c>) by name and by number,
/// and their emitters as the shaders read them: one table, each emitter <see cref="Rows"/> rows (Particles.slang, Emitter).
/// An effect keeps its number while the library lives, also when the files are read again.
/// </summary>
public sealed class ParticleLibrary
{
    /// <summary>Float4s an emitter takes in the table.</summary>
    internal const int Rows = 38;
    /// <summary>The most textures the effects of a library may name (ParticlePages in ParticleCard.inc.slang).</summary>
    internal const int MostTextures = 63;
    const int SizeSamples = 16, ColorSamples = 16;

    readonly List<ParticleEffect> effects = new();
    readonly List<string> names = new();
    readonly Dictionary<string, int> numbers = new(StringComparer.Ordinal);
    readonly List<int> first = new();
    readonly List<string> textures = new();
    Vector4[] table = [];

    /// <summary>The folder read; null for one filled by hand.</summary>
    public string Folder { get; }
    public int Count => effects.Count;
    /// <summary>Goes up when the table changes.</summary>
    public int Version { get; private set; }
    public IReadOnlyList<string> Names => names;
    internal ReadOnlySpan<Vector4> Table => table;
    /// <summary>The textures the effects name, by number from 1; one keeps its number while the library lives.</summary>
    public IReadOnlyList<string> Textures => textures;
    /// <summary>Whether an effect leaves trails: they take a buffer of their own.</summary>
    internal bool HasTrails { get; private set; }

    public ParticleLibrary(string folder = null)
    {
        Folder = folder;
        if (folder != null) Reload();
    }

    /// <summary>Reads the files again: changed and new effects are taken up, ones whose file is gone stay as they were. A file that does not read throws, and nothing changes.</summary>
    public void Reload()
    {
        if (Folder == null) return;
        var keys = Keys(Folder);
        var read = Array.ConvertAll(keys, key => ParticleJson.Parse(File.ReadAllText(PathOf(Folder, key)), key));
        for (int i = 0; i < keys.Length; i++) Put(keys[i], read[i]);
        Build();
    }

    /// <summary>The keys of a folder's effects, in order.</summary>
    public static string[] Keys(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var keys = Directory.GetFiles(folder, "*" + ParticleJson.Extension, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')[..^ParticleJson.Extension.Length]).ToArray();
        Array.Sort(keys, StringComparer.Ordinal);
        return keys;
    }

    public static string PathOf(string folder, string key) => Path.Combine(folder, key + ParticleJson.Extension);

    /// <summary>The number to play an effect by.</summary>
    public int Find(string name) => numbers.TryGetValue(name, out int n) ? n
        : throw new FileNotFoundException($"No particle effect {name}" + (Folder == null ? "" : $" ({PathOf(Folder, name)})"));

    public bool TryFind(string name, out int effect) => numbers.TryGetValue(name, out effect);

    public ParticleEffect this[int effect] => effects[effect];

    /// <summary>The row of an effect's first emitter, in emitters.</summary>
    internal int First(int effect) => first[effect];

    /// <summary>Adds an effect or puts another in place of the one of that name; after changing one, call it again with it.</summary>
    public int Set(string name, ParticleEffect effect)
    {
        int n = Put(name, effect);
        Build();
        return n;
    }

    int Put(string name, ParticleEffect effect)
    {
        if (numbers.TryGetValue(name, out int n)) { effects[n] = effect; return n; }
        numbers[name] = n = effects.Count;
        effects.Add(effect); names.Add(name); first.Add(0);
        return n;
    }

    void Build()
    {
        int total = 0;
        for (int i = 0; i < effects.Count; i++) { first[i] = total; total += effects[i].Emitters.Count; }
        if (table.Length != total * Rows) table = new Vector4[total * Rows];
        int at = 0;
        HasTrails = false;
        foreach (var effect in effects)
            foreach (var e in effect.Emitters) { Row(e, table.AsSpan(at, Rows), Number(e.Texture)); at += Rows; HasTrails |= e.Look == ParticleLook.Trail; }
        Version++;
    }

    int Number(string texture)
    {
        if (string.IsNullOrWhiteSpace(texture)) return 0;
        texture = texture.Trim().Replace('\\', '/');
        int n = textures.IndexOf(texture);
        if (n >= 0) return n + 1;
        if (textures.Count == MostTextures) throw new InvalidDataException($"{texture}: the effects of one library may name {MostTextures} textures, and they do already");
        textures.Add(texture);
        return textures.Count;
    }

    static void Row(ParticleEmitter e, Span<Vector4> to, int texture)
    {
        static float Flag(bool b) => b ? 1 : 0;
        to[0] = new((float)e.Shape, Flag(e.Surface), Flag(e.UpperHalf), e.Spread);
        to[1] = new(e.Extent, e.Inherit);
        to[2] = new(e.Offset, e.Stretch);
        to[3] = new(e.Speed.Min, e.Speed.Max, e.Scatter.Min, e.Scatter.Max);
        to[4] = new(e.Rise.Min, e.Rise.Max, e.Outward.Min, e.Outward.Max);
        to[5] = new(e.Life.Min, e.Life.Max, e.Size.Min, e.Size.Max);
        to[6] = new(e.Grow.Min, e.Grow.Max, e.Delay, e.Duration);
        to[7] = new(e.Drag, e.Gravity, e.Turbulence, Math.Max(.01f, e.Eddy));
        to[8] = new(Flag(e.Collide), e.Bounce, e.Friction, e.AfterGround);
        to[9] = new(e.Spin.Min, e.Spin.Max, e.Sway, e.Bounces);
        to[10] = new((float)e.Look, e.Aspect, e.Softness, e.Core);
        to[11] = new(e.Brightness, e.Tumble, e.MinPixels, (float)e.Blend);
        to[12] = new(e.FadeIn, e.FadeOut, Flag(e.Twinkle), 0);
        to[13] = e.Color.ToVector4();
        to[14] = e.Color2.ToVector4();
        for (int i = 0; i < SizeSamples / 4; i++)
        {
            float At(int k) => e.SizeAt((i * 4 + k) / (float)(SizeSamples - 1));
            to[15 + i] = new(At(0), At(1), At(2), At(3));
        }
        for (int i = 0; i < ColorSamples; i++) to[19 + i] = e.ColorAt(i / (float)(ColorSamples - 1));
        static int Whole(float v) => Math.Clamp((int)(v + .5f), 1, 63);
        to[35] = new(texture, Whole(e.Columns) + 64 * Whole(e.Rows), (float)e.Frames, e.FrameRate);
        to[36] = new(Flag(e.BlendFrames), e.Soft, e.Lit, Flag(e.AnyAngle));
        to[37] = new(Flag(e.HitScene), 0, 0, 0);
    }
}
