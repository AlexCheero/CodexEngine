using System.Collections.Concurrent;
using CodexEngine.Diagnostics;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>A material as it is drawn: a file, what its textures are now and its place in the table on the device. The same object for as long as the library lives, whatever becomes of the file.</summary>
public sealed class Material
{
    internal Material(string name) => Name = name;
    /// <summary>The file, from the content folder.</summary>
    public string Name { get; }
    /// <summary>What it says, with what comes from its parents. Null: it cannot be read, and is drawn as a magenta check.</summary>
    public MaterialFile File { get; internal set; }
    /// <summary>Its place in the table.</summary>
    internal int Row = -1;
    internal readonly MaterialLibrary.Map[] Maps = new MaterialLibrary.Map[MaterialLibrary.MapSlots];
    /// <summary>The files it is made of: its own and its parents'.</summary>
    internal readonly HashSet<string> Sources = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Its own effect, or null for the stock one.</summary>
    internal MaterialEffect Effect;
    internal MaterialOwnValue[] Values = [];
    /// <summary>Set by hand and not from the file (<see cref="MaterialLibrary.Set"/>).</summary>
    internal string Text;
    internal bool ByHand;

    public bool SeenThrough => File is { SeenThrough: true };
    public bool CastsShadows => File is not { SeenThrough: true } and not { CastsShadows: false };
    internal bool RefusesDecals => File is { ReceivesDecals: false };
}

/// <summary>The materials of a mesh's surfaces as one entity has them. One object for all entities with the same mesh and the same changes, kept up to date by the library.</summary>
public sealed class MaterialSet
{
    internal Symbol Mesh;
    internal MaterialOverride Change;
    internal Material[] Slots = [];
    internal Material Whole;
    /// <summary>Some surface is drawn over what is behind it.</summary>
    public bool SeenThrough { get; internal set; }
    /// <summary>No surface has a material: the mesh is drawn as it is without a library.</summary>
    internal bool Empty;

    /// <summary>The material of a surface, by its place in the mesh's file; null: it has none, and is drawn by the mesh's own texture and colours.</summary>
    public Material Of(int surface) => (uint)surface < (uint)Slots.Length ? Slots[surface] : Whole;
}

/// <summary>
/// Material files on the device, for the stock frame and for a game's own passes (<see cref="MaterialDraws"/>): reads them when they are first
/// asked for, their textures on a worker, and holds a row for each in one table, so that draws with different materials go together.
/// <code>frame.Materials = new MaterialLibrary(frame, contentFolder);   // before the first mesh is loaded</code>
/// Without one, or on a device without a texture table (<see cref="Supported"/>), meshes are drawn as before. On the thread that draws.
/// </summary>
public sealed class MaterialLibrary : IDisposable
{
    internal const int MapSlots = 10, RowSize = 23, TableBinding = 4, InstanceBinding = 5;

    /// <summary>A texture on its way to the device, or there.</summary>
    internal sealed class Map(string file)
    {
        public readonly string File = file;
        public Texture2D Texture;
        public int Place = -1;
        public TextureUpload Coming;
        /// <summary>The reading that counts: one begun before the file changed again is let go.</summary>
        public int Turn;
        public bool Used, Failed;
    }

    readonly GraphicsDevice gpu;
    readonly string content;
    readonly Func<string, string> effectFile;
    readonly Dictionary<int, Material> materials = new();
    readonly List<Material> rows = [];
    readonly Dictionary<int, MaterialSet> plain = new();
    readonly Dictionary<Changed, MaterialSet> changed = new();
    readonly Dictionary<string, Map> maps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, MaterialEffect> effects = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> said = new();
    readonly ConcurrentQueue<(Map Map, int Turn, string Path)> wanted = new();
    readonly ConcurrentQueue<(Map Map, int Turn, PreparedTexture Data, string Error)> read = new();
    readonly List<Map> coming = new();
    int reading, asked;
    readonly int wrongPlace;
    Vector4[] table = new Vector4[RowSize * 32];
    StorageBuffer buffer;
    bool stale = true, disposed;
    Texture2D white, wrong;
    MaterialEffect stock, skinned;

    /// <summary>Whether the device can draw by materials. Without it the library gives no materials, and meshes are drawn as without one.</summary>
    public bool Supported { get; }
    public string Content => content;
    /// <summary>Textures are read no longer than this on their longest side.</summary>
    public int MostTexture { get; init; } = int.MaxValue;
    /// <summary>What a frame may upload of them.</summary>
    public readonly UploadBudget Budget = new();
    /// <summary>What smooth surfaces mirror, each where the game has it: the open sky, what stands round the eye, a convolved cube (<see cref="EnvironmentCube"/>) in the sky's place. Else the frame's <see cref="FrameContext.Sky"/>, else its sky light.</summary>
    public ScatteredSky Sky;
    public LocalReflections Surroundings;
    public TextureCube Environment;
    public float SkyShare = 1, EnvironmentGain = 1;
    /// <summary>How often a material's looks changed: a view that is drawn only when something changes asks it.</summary>
    public int Revision { get; private set; }
    /// <summary>How often it changed which materials meshes have.</summary>
    internal int Refilled { get; private set; }
    /// <summary>The frames begun with it.</summary>
    internal int Frames { get; private set; }
    /// <summary>Textures still to come.</summary>
    public int Waiting => asked;

    /// <param name="content">The folder materials, meshes and textures are named from.</param>
    public MaterialLibrary(FrameContext frame, string content)
    {
        gpu = frame.Gpu; this.content = content; effectFile = frame.Effect;
        Supported = gpu.SupportsTextureTable();
        if (!Supported) { Say("the device has no texture table: meshes are drawn without their materials"); return; }
        // (surfaces of one texture are else drawn as one, whatever their materials)
        frame.Meshes.KeepSurfaces = true;
        white = Plain(Color.White);
        wrong = new Texture2D(gpu, 2, 2);
        wrong.SetData(new[] { Color.Magenta, Color.Black, Color.Black, Color.Magenta });
        wrongPlace = gpu.TextureTablePlace(wrong, StaticMeshRenderer.SurfaceSampler);
    }

    Texture2D Plain(Color color) { var made = new Texture2D(gpu, 1, 1); made.SetData(new[] { color }); return made; }
    void Say(string what) { if (said.Add(what)) Console.WriteLine($"materials: {what}"); }

    // ---------------------------------------------------------------- materials
    static string Clean(string file) => file.Replace('\\', '/');

    /// <summary>A material by its file; null for an empty name. One that cannot be read is said once and drawn as a magenta check.</summary>
    public Material Get(Symbol name)
    {
        if (name.IsEmpty || !Supported) return null;
        if (materials.TryGetValue(name.Id, out var known)) return known;
        long before = GC.GetAllocatedBytesForCurrentThread();
        // (one material by two spellings of its file is one)
        string file = Clean(name.ToString());
        var clean = Symbol.Of(file);
        if (!materials.TryGetValue(clean.Id, out var made))
        {
            made = new Material(file);
            materials.Add(clean.Id, made);
            Read(made);
        }
        materials.TryAdd(name.Id, made);
        PoolGrowth.Since(before);
        return made;
    }

    /// <summary>
    /// Shows a material as a text not saved yet has it, for an editor; its parents are read as they are. Null: as its file has it again.
    /// A text that is wrong throws and changes nothing.
    /// </summary>
    public void Set(string name, string text)
    {
        if (!Supported) return;
        name = Clean(name);
        if (text != null) MaterialFile.Whole(name, text, TextOf);
        // (one with no file yet is not looked for)
        if (!materials.TryGetValue(Symbol.Of(name).Id, out var material)) materials.Add(Symbol.Of(name).Id, material = new Material(name));
        material.ByHand = text != null; material.Text = text;
        foreach (var one in rows.ToArray()) if (one == material || one.Sources.Contains(name)) Read(one);
        Settle();
    }

    string TextOf(string file)
    {
        if (materials.TryGetValue(Symbol.Of(Clean(file)).Id, out var held) && held.ByHand) return held.Text;
        try { return System.IO.File.ReadAllText(Path.Combine(content, file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { throw new InvalidDataException(e.Message, e); }
    }

    void Read(Material material)
    {
        material.Sources.Clear();
        try
        {
            material.File = MaterialFile.Whole(material.Name, name => { material.Sources.Add(Clean(name)); return TextOf(name); });
        }
        catch (InvalidDataException e) { Say(e.Message); material.File = null; material.Sources.Add(material.Name); }
        Make(material);
    }

    void Make(Material material)
    {
        var f = material.File;
        Array.Clear(material.Maps);
        material.Effect = null; material.Values = [];
        if (f != null)
        {
            for (int i = 0; i < MapSlots; i++) material.Maps[i] = Use(MapOf(f, i)?.Texture);
            if (f.Shader.Length > 0)
            {
                material.Effect = EffectOf(f.Shader, false);
                if (material.Effect == null) { material.File = null; Array.Clear(material.Maps); }
                else material.Values = material.Effect.ValuesOf(f.Parameters, Use, name => Say($"{material.Name}: {f.Shader} has no parameter {name}"));
            }
        }
        if (material.Row < 0)
        {
            material.Row = rows.Count;
            rows.Add(material);
            if (rows.Count * RowSize > table.Length) Array.Resize(ref table, table.Length * 2);
        }
        Write(material);
        stale = true; Revision++;
    }

    /// <summary>A material's textures, in the order of the shader's maps.</summary>
    internal static MaterialTexture MapOf(MaterialFile f, int slot) => slot switch
    {
        0 => f.BaseColorMap, 1 => f.MetallicRoughnessMap, 2 => f.NormalMap, 3 => f.OcclusionMap, 4 => f.EmissiveMap,
        5 => f.HeightMap, 6 => f.FineColorMap, 7 => f.FineNormalMap, 8 => f.ReliefMap, _ => f.DetailMap
    };

    void Write(Material material)
    {
        Span<int> places = stackalloc int[MapSlots];
        for (int i = 0; i < MapSlots; i++) places[i] = material.Maps[i]?.Place ?? -1;
        // (a colour that is missing is seen; another map that is missing leaves the surface to its factors)
        if (material.Maps[0] is { Failed: true }) places[0] = wrongPlace;
        Pack(material.File, places, table.AsSpan(material.Row * RowSize, RowSize));
    }

    /// <summary>A row of the table as MaterialSurface.inc.slang reads it. Null: for a material that cannot be read.</summary>
    internal static void Pack(MaterialFile f, ReadOnlySpan<int> places, Span<Vector4> to)
    {
        to.Clear();
        static Vector4 Bits(int x, int y, int z, int w) => new(BitConverter.Int32BitsToSingle(x), BitConverter.Int32BitsToSingle(y), BitConverter.Int32BitsToSingle(z), BitConverter.Int32BitsToSingle(w));
        if (f == null) { to[5] = to[6] = Bits(-1, -1, -1, -1); to[7] = Bits(-1, -1, 16, 0); return; }
        // What the mesh's colours hold of the base colour already is not taken twice.
        static float Left(float color, float held) => held > 1e-4f ? color / held : color;
        var c = f.BaseColor; var held = f.MeshColorBase;
        to[0] = f.MeshColors ? new(Left(c.X, held.X), Left(c.Y, held.Y), Left(c.Z, held.Z), Left(c.W, held.W)) : new(c.X, c.Y, c.Z, c.W);
        to[1] = new(f.Emissive.X, f.Emissive.Y, f.Emissive.Z, f.Alpha == MaterialAlpha.Mask ? Math.Max(f.AlphaCutoff, 1e-4f) : 0);
        to[2] = new(f.Metallic, f.Roughness, f.NormalScale, f.OcclusionStrength);
        to[3] = new(f.Clearcoat, f.ClearcoatRoughness, Math.Clamp(f.HeightDepth, 0, MaterialFile.MostDepth), f.FineStrength);
        to[4] = new(f.Tint.X, f.Tint.Y, f.Tint.Z, f.Scatter);
        to[5] = Bits(places[0], places[1], places[2], places[3]);
        to[6] = Bits(places[4], places[5], places[6], places[7]);
        int flags = (f.MeshColors ? 1 : 0) | (f.DoubleSided ? 2 : 0) | (f.SeenThrough ? 8 : 0);
        for (int i = 0; i < MapSlots; i++)
        {
            var map = MapOf(f, i);
            var x = System.Numerics.Vector2.Zero; var u = System.Numerics.Vector2.UnitX; var v = System.Numerics.Vector2.UnitY;
            if (map is { Moved: true }) { flags |= 4; x = map.Apply(x); u = map.Apply(u) - x; v = map.Apply(v) - x; }
            to[8 + i] = new(u.X, v.X, u.Y, v.Y);
            ref var shift = ref to[18 + i / 2];
            if ((i & 1) == 0) { shift.X = x.X; shift.Y = x.Y; } else { shift.Z = x.X; shift.W = x.Y; }
        }
        to[7] = Bits(places[8], places[9], flags, (int)f.Shading);
    }

    // ---------------------------------------------------------------- the surfaces of a mesh
    /// <summary>A mesh and an entity's changes, to find a set by.</summary>
    readonly struct Changed(Symbol mesh, in MaterialOverride change) : IEquatable<Changed>
    {
        readonly Symbol mesh = mesh;
        readonly MaterialOverride change = change;
        public bool Equals(Changed other)
        {
            if (mesh != other.mesh || change.Material != other.change.Material) return false;
            for (int i = 0; i < MaterialOverride.MostSlots; i++) if (change.Slots[i] != other.change.Slots[i]) return false;
            return true;
        }
        public override bool Equals(object obj) => obj is Changed c && Equals(c);
        public override int GetHashCode()
        {
            uint hash = (uint)mesh.Id * 31 + (uint)change.Material.Id;
            for (int i = 0; i < MaterialOverride.MostSlots; i++) hash = hash * 16777619 ^ (uint)change.Slots[i].Id;
            return (int)hash;
        }
    }

    /// <summary>The materials a mesh's own files give its surfaces (<see cref="MeshMaterials"/>); null: none.</summary>
    public MaterialSet For(Symbol mesh)
    {
        if (!Supported || mesh.IsEmpty) return null;
        if (!plain.TryGetValue(mesh.Id, out var set)) plain.Add(mesh.Id, set = Made(mesh, default));
        return set.Empty ? null : set;
    }

    /// <summary>The same with an entity's changes over them.</summary>
    public MaterialSet For(Symbol mesh, in MaterialOverride change)
    {
        if (!Supported || mesh.IsEmpty) return null;
        var key = new Changed(mesh, in change);
        if (!changed.TryGetValue(key, out var set)) changed.Add(key, set = Made(mesh, change));
        return set.Empty ? null : set;
    }

    MaterialSet Made(Symbol mesh, MaterialOverride change)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var set = new MaterialSet { Mesh = mesh, Change = change };
        Fill(set);
        PoolGrowth.Since(before);
        return set;
    }

    void Fill(MaterialSet set)
    {
        string[] own = [];
        try { own = MeshMaterials.Of(content, set.Mesh.ToString()); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { Say(e.Message); }
        set.Whole = Get(set.Change.Material);
        int count = own.Length;
        for (int i = 0; i < MaterialOverride.MostSlots; i++) if (!set.Change.Slots[i].IsEmpty) count = Math.Max(count, i + 1);
        set.Slots = new Material[count];
        for (int i = 0; i < count; i++)
            set.Slots[i] = (i < MaterialOverride.MostSlots ? Get(set.Change.Slots[i]) : null) ?? set.Whole ?? (i < own.Length && !string.IsNullOrEmpty(own[i]) ? Get(Symbol.Of(own[i])) : null);
        See(set);
    }

    static void See(MaterialSet set)
    {
        set.SeenThrough = set.Whole is { SeenThrough: true } || Array.Exists(set.Slots, m => m is { SeenThrough: true });
        set.Empty = set.Whole == null && Array.TrueForAll(set.Slots, m => m == null);
    }

    // ---------------------------------------------------------------- effects
    /// <summary>A material's own effect; null, said once, when it cannot be drawn with.</summary>
    MaterialEffect EffectOf(string file, bool bones)
    {
        file = Clean(file);
        if (bones) file = Path.ChangeExtension(file, null) + ".skinned.cfx";
        if (effects.TryGetValue(file, out var known)) return known;
        MaterialEffect made = null;
        try { made = new MaterialEffect(new Effect(gpu, System.IO.File.ReadAllBytes(Path.Combine(content, file))), bones ? Skinned : Stock); }
        // (a file that is no effect fails in as many ways as there are)
        catch (Exception e) when (e is not OutOfMemoryException) { Say($"{file}: {e.Message}"); }
        effects.Add(file, made);
        return made;
    }

    internal MaterialEffect Stock => stock ??= new(new Effect(gpu, System.IO.File.ReadAllBytes(effectFile("Material"))), null);
    internal MaterialEffect Skinned => skinned ??= new(new Effect(gpu, System.IO.File.ReadAllBytes(effectFile("MaterialSkinned"))), null);

    /// <summary>What draws a material on a mesh with bones, and its values there. An effect with no sibling for bones is stood in for by the stock one.</summary>
    internal MaterialEffect SkinnedOf(Material material, out MaterialOwnValue[] values)
    {
        values = [];
        if (material.Effect == null) return Skinned;
        long before = GC.GetAllocatedBytesForCurrentThread();
        var own = EffectOf(material.File.Shader, true);
        if (own != null)
        {
            if (!own.Held.TryGetValue(material, out values)) own.Held.Add(material, values = own.ValuesOf(material.File.Parameters, Use, null));
            PoolGrowth.Since(before);
        }
        return own ?? Skinned;
    }

    /// <summary>The values an effect takes from <see cref="MaterialFile.Parameters"/>, with what they are when a material leaves them out: for an editor. Empty for one that cannot be read.</summary>
    public IReadOnlyList<MaterialParameter> ParametersOf(string shader) => Supported && shader.Length > 0 && EffectOf(shader, false) is { } effect ? effect.Own : [];

    /// <summary>Gives an effect a frame's view, its light and the table, once for each <paramref name="turn"/> it is used in.</summary>
    internal void Light(MaterialEffect effect, FrameContext frame, in Matrix viewProjection, bool lit, int turn)
    {
        if (effect.Turn == turn) return;
        effect.Turn = turn;
        effect.ViewProjection?.SetValue(viewProjection); effect.Eye?.SetValue(frame.Eye); effect.Seconds?.SetValue(frame.Seconds); effect.DitherShift?.SetValue(frame.DitherShift);
        if (!lit) return;
        frame.BindLight(effect.Effect);
        var p = effect.Effect.Parameters;
        var cross = Sky == null ? frame.Sky : null;
        p["MaterialSkyCross"]?.SetValue(cross?.Cross ?? white);
        p["MaterialSkyGain"]?.SetValue(cross != null ? new Vector4(cross.DrawGain, SkyShare) : Vector4.Zero);
        if (cross != null) p["MaterialSkyTurn"]?.SetValue(cross.Turn);
        if (p["ScatteredSkySun"] is { } sun) { if (Sky != null) Sky.Bind(effect.Effect, SkyShare); else sun.SetValue(Vector4.Zero); }
        if (Surroundings is { Ready: true }) Surroundings.Bind(effect.Effect); else p["ReflectionPlace"]?.SetValue(Vector4.Zero);
        p["MaterialEnvironment"]?.SetValue(Environment);
        p["MaterialEnvironmentGain"]?.SetValue(Environment != null ? EnvironmentGain : 0f);
    }

    // ---------------------------------------------------------------- the table and the textures
    Map Use(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        file = Clean(file);
        if (!maps.TryGetValue(file, out var map)) { maps.Add(file, map = new Map(file)); Ask(map); }
        return map;
    }

    void Ask(Map map)
    {
        map.Turn++; map.Failed = false; asked++;
        wanted.Enqueue((map, map.Turn, Path.Combine(content, map.File)));
        if (Interlocked.CompareExchange(ref reading, 1, 0) == 0) Task.Run(ReadWanted);
    }

    void ReadWanted()
    {
        do
        {
            while (wanted.TryDequeue(out var one))
            {
                try { read.Enqueue((one.Map, one.Turn, PreparedTexture.Read(one.Path, MostTexture), null)); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { read.Enqueue((one.Map, one.Turn, null, e.Message)); }
            }
            Volatile.Write(ref reading, 0);
            // (one asked for after the last was taken and before the flag was cleared)
        } while (!wanted.IsEmpty && Interlocked.CompareExchange(ref reading, 1, 0) == 0);
    }

    /// <summary>Takes in what has been read, as much as a frame may. The stock frame calls it as it begins.</summary>
    public void Update()
    {
        Frames++;
        if (!Supported || asked == 0) return;
        Budget.BeginFrame();
        Take();
    }

    /// <summary>Reads and uploads all textures asked for so far: for a loading screen.</summary>
    public void LoadNow()
    {
        if (!Supported) return;
        Budget.Lift();
        while (asked > 0) { Take(); if (asked > 0) Thread.Sleep(1); }
    }

    void Take()
    {
        while (read.TryDequeue(out var one))
        {
            if (one.Turn != one.Map.Turn) { asked--; continue; }
            if (one.Data == null) { Say(one.Error); one.Map.Failed = true; asked--; Come(one.Map, null); continue; }
            one.Map.Coming?.Drop();
            if (one.Map.Coming != null) { coming.Remove(one.Map); asked--; }
            one.Map.Coming = new TextureUpload(one.Data, MostTexture);
            coming.Add(one.Map);
        }
        while (coming.Count > 0)
        {
            var map = coming[0];
            if (map.Coming.Step(gpu, Budget) is not { } texture) return;
            map.Coming = null; coming.RemoveAt(0); asked--;
            Come(map, texture);
        }
    }

    void Come(Map map, Texture2D texture)
    {
        map.Texture?.Dispose();
        map.Texture = texture;
        map.Place = texture != null ? gpu.TextureTablePlace(texture, StaticMeshRenderer.SurfaceSampler) : -1;
        foreach (var material in rows) if (Array.IndexOf(material.Maps, map) >= 0) Write(material);
        stale = true; Revision++;
    }

    /// <summary>What a parameter of a material's own effect that names a texture gets now.</summary>
    internal Texture2D Shown(Map map) => map == null ? white : map.Failed ? wrong : map.Texture ?? white;

    /// <summary>Binds the table for the draws that follow; <see cref="Release"/> after them.</summary>
    internal void Bind()
    {
        if (stale)
        {
            int count = rows.Count * RowSize;
            MergedDraws.Fit(gpu, ref buffer, count * 16, indirect: false);
            buffer.SetData<Vector4>(table.AsSpan(0, count));
            stale = false;
        }
        gpu.SetStorageBuffer(TableBinding, buffer);
    }
    internal void Release() => gpu.SetStorageBuffer(TableBinding, (StorageBuffer)null);

    // ---------------------------------------------------------------- changes on disk
    /// <summary>
    /// Shows a changed file: a material and those made from it, a texture, an effect, or which materials a mesh has. False for a file
    /// none of this is made of. <see cref="AssetReload.Apply"/> calls it. Between frames.
    /// </summary>
    /// <param name="path">From the content folder; empty: everything may have changed.</param>
    public bool Reload(string path)
    {
        if (!Supported) return false;
        path = Clean(path);
        said.Clear();
        if (path.Length == 0)
        {
            foreach (var effect in effects.Values) effect?.Effect.Dispose();
            effects.Clear();
            foreach (var map in maps.Values) Ask(map);
            foreach (var one in rows.ToArray()) Read(one);
            Refill();
            return true;
        }
        if (path.EndsWith(MaterialFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            bool any = false;
            foreach (var one in rows.ToArray()) if (one.Sources.Contains(path)) { Read(one); any = true; }
            if (any) Settle();
            return any;
        }
        if (path.EndsWith(ModelFile.Extension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(MeshMaterials.Extension, StringComparison.OrdinalIgnoreCase)) { Refill(); return true; }
        if (path.EndsWith(".cfx", StringComparison.OrdinalIgnoreCase))
        {
            if (!effects.Remove(path, out var old)) return false;
            // (the materials let go of it first; one for bones is found again at the next draw)
            foreach (var one in rows) if (one.Effect == old) one.Effect = null;
            foreach (var one in rows.ToArray()) if (UsesEffect(one, path)) Read(one);
            old?.Effect.Dispose();
            Settle();
            return true;
        }
        if (!maps.TryGetValue(path, out var changedMap)) return false;
        Ask(changedMap);
        return true;
    }

    // (a material whose effect could not be read has no file any more, and is read again whatever the effect)
    static bool UsesEffect(Material material, string path) => material.File == null || Clean(material.File.Shader).Equals(path, StringComparison.OrdinalIgnoreCase);

    void Refill()
    {
        Refilled++;
        foreach (var set in plain.Values) Fill(set);
        foreach (var set in changed.Values) Fill(set);
        Settle();
    }

    /// <summary>After materials changed: what the sets know of them, and the textures nobody has any more.</summary>
    void Settle()
    {
        foreach (var set in plain.Values) See(set);
        foreach (var set in changed.Values) See(set);
        foreach (var effect in effects.Values) effect?.Held.Clear();
        foreach (var map in maps.Values) map.Used = false;
        foreach (var material in materials.Values)
        {
            foreach (var map in material.Maps) if (map != null) map.Used = true;
            foreach (var value in material.Values) if (value.Map != null) value.Map.Used = true;
        }
        foreach (var map in maps.Values.Where(m => !m.Used).ToList())
        {
            maps.Remove(map.File);
            if (map.Coming != null) { map.Coming.Drop(); map.Coming = null; coming.Remove(map); asked--; }
            map.Turn++;     // (what is still being read for it is let go when it comes)
            map.Texture?.Dispose(); map.Texture = null;
        }
        stale = true; Revision++;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        wanted.Clear();
        foreach (var map in maps.Values) { map.Coming?.Drop(); map.Texture?.Dispose(); }
        foreach (var effect in effects.Values) effect?.Effect.Dispose();
        stock?.Effect.Dispose(); skinned?.Effect.Dispose(); buffer?.Dispose(); white?.Dispose(); wrong?.Dispose();
    }
}
