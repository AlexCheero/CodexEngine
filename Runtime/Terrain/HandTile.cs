using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Runtime.Terrains;

/// <summary>The samples or cells of one grid that are changed by hand: what they are now, and what the generated ground had there when they were changed.</summary>
sealed class HandGrid<T>(int size) where T : unmanaged, IEquatable<T>
{
    public readonly bool[] On = new bool[size];
    public readonly T[] Hand = new T[size], Under = new T[size];
    public int Count { get; private set; }

    public void Put(int i, T hand, T under)
    {
        if (!On[i]) { On[i] = true; Count++; }
        Hand[i] = hand; Under[i] = under;
    }

    public void Drop(int i) { if (On[i]) { On[i] = false; Count--; } }

    /// <summary>The generated ground is another there than when it was changed by hand, and not what the hand made of it.</summary>
    public bool Overlaps(int i, T now) => On[i] && !Under[i].Equals(now) && !Hand[i].Equals(now);

    /// <summary>What was changed is taken down: the same as before is left as it is, what is as generated is no change any more.</summary>
    public bool Take(int i, T was, T now, T ground)
    {
        if (now.Equals(was)) return false;
        if (now.Equals(ground)) Drop(i); else Put(i, now, ground);
        return true;
    }

    public static void Write(BinaryWriter w, HandGrid<T> grid)
    {
        w.Write(grid?.Count ?? 0);
        if (grid is not { Count: > 0 }) return;
        var on = new byte[(grid.On.Length + 7) / 8];
        var hand = new T[grid.Count]; var under = new T[grid.Count];
        for (int i = 0, k = 0; i < grid.On.Length; i++) if (grid.On[i]) { on[i >> 3] |= (byte)(1 << (i & 7)); hand[k] = grid.Hand[i]; under[k++] = grid.Under[i]; }
        w.Write(on);
        Packed.Write<T>(w, hand); Packed.Write<T>(w, under);
    }

    public static HandGrid<T> Read(BinaryReader r, int size)
    {
        int count = r.ReadInt32();
        if (count == 0) return null;
        var on = Packed.Read<byte>(r, (size + 7) / 8);
        var hand = Packed.Read<T>(r, count); var under = Packed.Read<T>(r, count);
        var grid = new HandGrid<T>(size);
        int k = 0;
        for (int i = 0; i < size; i++)
            if ((on[i >> 3] & 1 << (i & 7)) != 0) { if (k == count) throw new InvalidDataException("it has more places than values"); grid.Put(i, hand[k], under[k]); k++; }
        return k == count ? grid : throw new InvalidDataException("it has fewer places than values");
    }
}

/// <summary>
/// What is changed by hand in one tile (hand/x_z.hand). The values are the ground's own, not differences: a plateau made by hand stays flat
/// when the ground below it is made anew. A sample's materials are kept by their names, so another list of the tile's does not mix them up.
/// </summary>
sealed class HandTile(int x, int z)
{
    const int Signature = 0x4C484543, Version = 1; // "CEHL"
    public const string Ending = ".hand";
    /// <summary>A place in <see cref="Materials"/> that stands for none.</summary>
    const byte None = 255;

    public readonly int X = x, Z = z;
    public HandGrid<ushort> Heights;
    /// <summary>The names <see cref="Mixes"/> are by. It only grows while it is in memory.</summary>
    public readonly List<string> Materials = new();
    /// <summary>A sample's materials: up to four of a place in <see cref="Materials"/> and a share, in the order of the places (<see cref="Mix"/>).</summary>
    public HandGrid<ulong> Mixes;
    /// <summary>By the layers' names: one that the settings have no more is kept.</summary>
    public readonly SortedDictionary<string, HandGrid<byte>> Layers = new(StringComparer.Ordinal);
    /// <summary>The finer blocks: their offsets, or null for one taken away, and what was below by a number (0: none).</summary>
    public readonly SortedDictionary<int, (short[] Hand, ulong Under)> Blocks = new();

    public bool Empty => Heights is not { Count: > 0 } && Mixes is not { Count: > 0 } && Blocks.Count == 0 && !Layers.Values.Any(l => l.Count > 0);

    // ---------------------------------------------------------------- the file
    public byte[] ToBytes(TerrainSettings settings) => Packed.Deflate(w =>
    {
        w.Write(Signature); w.Write(Version); w.Write(settings.TileSamples); w.Write(settings.Detail);
        HandGrid<ushort>.Write(w, Heights);
        w.Write((byte)Materials.Count);
        foreach (string name in Materials) w.Write(name);
        HandGrid<ulong>.Write(w, Mixes);
        w.Write(Layers.Count(l => l.Value.Count > 0));
        foreach (var (name, grid) in Layers) if (grid.Count > 0) { w.Write(name); w.Write(grid.On.Length); HandGrid<byte>.Write(w, grid); }
        w.Write(Blocks.Count);
        foreach (var (block, (hand, under)) in Blocks) { w.Write(block); w.Write(under); w.Write(hand != null); if (hand != null) Packed.Write<short>(w, hand); }
    });

    public static HandTile Parse(TerrainSettings settings, int x, int z, byte[] bytes, string path) => Packed.Inflate(bytes, path, r =>
    {
        if (r.ReadInt32() != Signature || r.ReadInt32() != Version) throw new InvalidDataException("no file of ground changed by hand that this reads");
        int samples = r.ReadInt32(), detail = r.ReadInt32();
        if (samples != settings.TileSamples) throw new InvalidDataException($"it was made for tiles of {samples} samples, {TerrainFiles.SettingsFile} says {settings.TileSamples}");
        var tile = new HandTile(x, z) { Heights = HandGrid<ushort>.Read(r, samples * samples) };
        for (int left = r.ReadByte(); left > 0; left--) tile.Materials.Add(r.ReadString());
        tile.Mixes = HandGrid<ulong>.Read(r, samples * samples);
        for (int left = r.ReadInt32(); left > 0; left--)
        {
            string name = r.ReadString(); int size = r.ReadInt32();
            if (size is < 0 or > 1 << 26) throw new InvalidDataException($"it has a layer of {size} cells");
            if (HandGrid<byte>.Read(r, size) is { } grid) tile.Layers[name] = grid;
        }
        int blocks = r.ReadInt32();
        if (blocks > 0 && detail != settings.Detail) throw new InvalidDataException($"its finer ground is split {detail} times, {TerrainFiles.SettingsFile} says {settings.Detail}");
        for (; blocks > 0; blocks--)
        {
            int block = r.ReadInt32(); ulong under = r.ReadUInt64();
            if (block < 0 || block >= settings.BlocksAcross * settings.BlocksAcross) throw new InvalidDataException($"it has a block {block}");
            tile.Blocks[block] = (r.ReadBoolean() ? Packed.Read<short>(r, settings.BlockSamples * settings.BlockSamples) : null, under);
        }
        return tile;
    });

    // ---------------------------------------------------------------- materials
    /// <summary>What a tile's four weights are for, a tile that names none being all of the terrain's first; empty when there is no material at all.</summary>
    static string[] NamesOf(TerrainSettings settings, TerrainTile tile) => tile.Materials.Length > 0 ? tile.Materials : settings.Materials.Length > 0 ? [settings.Materials[0].Name] : [];

    /// <summary>The materials of a sample as a number: the same for the same shares of the same materials, in whatever order the tile lists them.</summary>
    /// <param name="places">Where the tile's materials are in <see cref="Materials"/>, -1 for one not looked for yet.</param>
    ulong Mix(string[] names, byte[] weights, int sample, Span<int> places)
    {
        Span<ushort> parts = stackalloc ushort[4];
        parts.Fill(None);
        int count = 0;
        for (int i = 0; i < names.Length && i < 4; i++)
        {
            byte share = weights != null ? weights[4 * sample + i] : i == 0 ? (byte)255 : (byte)0;
            if (share == 0) continue;
            if (places[i] < 0 && (places[i] = Materials.IndexOf(names[i])) < 0)
            {
                if (Materials.Count == None) throw new InvalidDataException($"tile {X}_{Z}: more than {None} materials by hand");
                places[i] = Materials.Count; Materials.Add(names[i]);
            }
            parts[count++] = (ushort)(places[i] | share << 8);
        }
        parts[..count].Sort(static (a, b) => (a & 255).CompareTo(b & 255));
        return MemoryMarshal.Cast<ushort, ulong>(parts)[0];
    }

    static (int Material, byte Share) Part(ulong mix, int i) { int part = (int)(mix >> 16 * i) & 0xFFFF; return (part & 255, (byte)(part >> 8)); }

    /// <summary>The list of materials a tile has with the hand's mixes in it, and where in it each of <see cref="Materials"/> is: -1 for one that finds no room, or that the terrain has no more.</summary>
    (string[] Names, int[] Slots) Fit(TerrainSettings settings, TerrainTile ground)
    {
        var names = NamesOf(settings, ground).ToList();
        var used = new bool[Materials.Count];
        for (int i = 0; i < Mixes.On.Length; i++) if (Mixes.On[i]) for (int k = 0; k < 4; k++) if (Part(Mixes.Hand[i], k) is { Share: > 0 } part) used[part.Material] = true;
        var slots = new int[Materials.Count];
        bool[] shows = null;
        for (int m = 0; m < slots.Length; m++)
        {
            slots[m] = names.IndexOf(Materials[m]);
            if (!used[m] || slots[m] >= 0 || !Array.Exists(settings.Materials, s => s.Name == Materials[m])) continue;
            if (names.Count < 4) { slots[m] = names.Count; names.Add(Materials[m]); continue; }
            // (one that shows nowhere in the generated ground makes room, if the hand does not use it)
            shows ??= Shows();
            for (int s = 0; s < 4 && slots[m] < 0; s++)
            {
                if (shows[s] || Materials.IndexOf(names[s]) is >= 0 and var its && used[its]) continue;
                slots[m] = s; names[s] = Materials[m]; shows[s] = true;
            }
        }
        // (what gave way is there no more)
        for (int m = 0; m < slots.Length; m++) if (slots[m] >= 0 && names[slots[m]] != Materials[m]) slots[m] = -1;
        return (names.ToArray(), slots);

        bool[] Shows()
        {
            var found = new bool[4];
            for (int i = 0; i < Mixes.On.Length; i++) if (!Mixes.On[i]) for (int s = 0; s < 4; s++) found[s] |= ground.Weights != null ? ground.Weights[4 * i + s] != 0 : s == 0;
            return found;
        }
    }

    static bool Fits(ulong mix, int[] slots)
    {
        for (int k = 0; k < 4; k++) if (Part(mix, k) is { Share: > 0 } part && slots[part.Material] < 0) return false;
        return true;
    }

    // ---------------------------------------------------------------- the sum
    /// <summary>Lays what is changed by hand over the generated tile, which becomes the sum.</summary>
    public void Lay(TerrainSettings settings, TerrainTile tile)
    {
        if (Heights is { Count: > 0 }) for (int i = 0; i < tile.Heights.Length; i++) if (Heights.On[i]) tile.Heights[i] = Heights.Hand[i];
        if (Mixes is { Count: > 0 })
        {
            var (names, slots) = Fit(settings, tile);
            tile.Weights ??= Terrain.FirstMaterial(tile.Heights.Length);
            tile.Materials = names;
            for (int i = 0; i < Mixes.On.Length; i++)
            {
                if (!Mixes.On[i]) continue;
                var weights = tile.Weights.AsSpan(4 * i, 4);
                int largest = -1, lost = 0;
                byte most = 0;
                for (int k = 0; k < 4; k++)
                    if (Part(Mixes.Hand[i], k) is { Share: > 0 } part)
                        if (slots[part.Material] < 0) lost += part.Share; else if (part.Share > most) (largest, most) = (slots[part.Material], part.Share);
                // (nothing of it finds room: as generated, and listed)
                if (largest < 0) continue;
                weights.Clear();
                for (int k = 0; k < 4; k++) if (Part(Mixes.Hand[i], k) is { Share: > 0 } part && slots[part.Material] is >= 0 and var slot) weights[slot] = part.Share;
                weights[largest] = (byte)Math.Min(255, weights[largest] + lost);
            }
        }
        for (int l = 0; l < settings.Layers.Length; l++) if (!settings.Layers[l].Derived) tile.Layers[l] = LayLayer(settings, l, tile.Layers[l]);
        if (Blocks.Count == 0) return;
        tile.Detail ??= new short[settings.BlocksAcross * settings.BlocksAcross][];
        foreach (var (block, (hand, _)) in Blocks) tile.Detail[block] = (short[])hand?.Clone();
        if (!Array.Exists(tile.Detail, d => d != null)) tile.Detail = null;
    }

    /// <summary>The same for one painted layer.</summary>
    public byte[] LayLayer(TerrainSettings settings, int layer, byte[] grid)
    {
        int side = settings.LayerSide(layer);
        if (!Layers.TryGetValue(settings.Layers[layer].Name, out var hand) || hand.Count == 0 || hand.On.Length != side * side) return grid;
        grid ??= new byte[side * side];
        for (int i = 0; i < grid.Length; i++) if (hand.On[i]) grid[i] = hand.Hand[i];
        return grid;
    }

    // ---------------------------------------------------------------- taking down
    /// <summary>
    /// Takes down what is another in a tile than it was before: over the generated ground. What was changed earlier and is the same still stays
    /// as it is, with what was generated under it then. True: something changed.
    /// </summary>
    public bool Take(TerrainSettings settings, TerrainTile ground, TerrainTile was, TerrainTile now)
    {
        bool any = false;
        int samples = now.Heights.Length;
        for (int i = 0; i < samples; i++)
            if (now.Heights[i] != was.Heights[i]) any |= (Heights ??= new(samples)).Take(i, was.Heights[i], now.Heights[i], ground.Heights[i]);
        if (!SameWeights(settings, was, now))
        {
            Mixes ??= new(samples);
            string[] wasNames = NamesOf(settings, was), nowNames = NamesOf(settings, now), groundNames = NamesOf(settings, ground);
            Span<int> a = [-1, -1, -1, -1], b = [-1, -1, -1, -1], c = [-1, -1, -1, -1];
            for (int i = 0; i < samples; i++) any |= Mixes.Take(i, Mix(wasNames, was.Weights, i, a), Mix(nowNames, now.Weights, i, b), Mix(groundNames, ground.Weights, i, c));
        }
        for (int l = 0; l < settings.Layers.Length; l++)
        {
            if (settings.Layers[l].Derived) continue;
            byte[] before = was.Layers?[l], after = now.Layers?[l], below = ground.Layers?[l];
            int size = settings.LayerSide(l) * settings.LayerSide(l);
            if (before == null && after == null) continue;
            Layers.TryGetValue(settings.Layers[l].Name, out var hand);
            // (one of another cell size is of no use to the layer as it is now, which is painted anew)
            if (hand?.On.Length != size) hand = null;
            for (int i = 0; i < size; i++)
            {
                byte old = before?[i] ?? 0, its = after?[i] ?? 0;
                if (old != its) any |= (hand ??= Layers[settings.Layers[l].Name] = new(size)).Take(i, old, its, below?[i] ?? 0);
            }
        }
        for (int i = 0; i < Math.Max(was.Detail?.Length ?? 0, now.Detail?.Length ?? 0); i++)
        {
            short[] old = was.Detail?[i], its = now.Detail?[i];
            if (Same(old, its)) continue;
            var below = ground.Detail?[i];
            if (Same(its, below)) Blocks.Remove(i); else Blocks[i] = ((short[])its?.Clone(), NumberOf(below));
            any = true;
        }
        return any;
    }

    static bool SameWeights(TerrainSettings settings, TerrainTile a, TerrainTile b) =>
        a.Materials.AsSpan().SequenceEqual(b.Materials) && (a.Weights == null) == (b.Weights == null) && a.Weights.AsSpan().SequenceEqual(b.Weights);

    internal static bool Same(short[] a, short[] b) => (a == null) == (b == null) && a.AsSpan().SequenceEqual(b);

    /// <summary>A block's offsets as a number that is another for others; 0 for none.</summary>
    static ulong NumberOf(short[] offsets) => offsets == null ? 0 : Math.Max(1, BitConverter.ToUInt64(SHA256.HashData(MemoryMarshal.AsBytes(offsets.AsSpan()))));

    /// <summary>Lets go of what the generated ground has come to be itself. True: there was some.</summary>
    public bool Prune(TerrainSettings settings, TerrainTile ground)
    {
        bool any = false;
        if (Heights != null) for (int i = 0; i < ground.Heights.Length; i++) if (Heights.On[i] && Heights.Hand[i] == ground.Heights[i]) { Heights.Drop(i); any = true; }
        if (Mixes is { Count: > 0 })
        {
            var names = NamesOf(settings, ground);
            Span<int> places = [-1, -1, -1, -1];
            for (int i = 0; i < Mixes.On.Length; i++) if (Mixes.On[i] && Mixes.Hand[i] == Mix(names, ground.Weights, i, places)) { Mixes.Drop(i); any = true; }
        }
        foreach (var (name, grid) in Layers)
            if (settings.LayerIndex(name) is >= 0 and var l && settings.LayerSide(l) * settings.LayerSide(l) == grid.On.Length)
                for (int i = 0; i < grid.On.Length; i++) if (grid.On[i] && grid.Hand[i] == (ground.Layers?[l]?[i] ?? 0)) { grid.Drop(i); any = true; }
        foreach (int block in Blocks.Keys.ToArray()) if (Same(Blocks[block].Hand, ground.Detail?[block])) { Blocks.Remove(block); any = true; }
        return any;
    }

    // ---------------------------------------------------------------- what overlaps
    /// <summary>Where the generated ground below is another than when it was changed by hand, or has no room for it. With an answer that is done with it.</summary>
    /// <param name="ground">The generated tile, or null: there is none any more.</param>
    /// <param name="all">Everything changed by hand, and not only what overlaps (for <see cref="HandAnswer.Drop"/>).</param>
    /// <param name="height">Called for each height with an answer in place of doing it: the ones on an edge are other tiles' too.</param>
    public bool Look(TerrainSettings settings, TerrainTile ground, List<HandOverlap> found, HandAnswer? answer = null, bool all = false, Action<int> height = null)
    {
        bool any = false;
        int n = settings.TileSamples, cells = n - 1;
        float spacing = settings.SpacingMillimetres / 1000f;
        if (Heights is { Count: > 0 })
        {
            var area = new Area();
            for (int i = 0; i < Heights.On.Length; i++)
            {
                if (!Heights.On[i] || !all && ground != null && !Heights.Overlaps(i, ground.Heights[i])) continue;
                area.Add(i, n, ground == null ? 0 : Math.Abs(ground.Heights[i] - Heights.Under[i]));
                if (answer != null) { height(i); any = true; }
            }
            Say(HandPart.Heights, null, in area, spacing, 0, null);
        }
        if (Mixes is { Count: > 0 })
        {
            Area area = new(), unfit = new();
            var slots = ground == null ? null : Fit(settings, ground).Slots;
            var names = ground == null ? null : NamesOf(settings, ground);
            Span<int> places = [-1, -1, -1, -1];
            for (int i = 0; i < Mixes.On.Length; i++)
            {
                if (!Mixes.On[i]) continue;
                ulong now = ground == null ? 0 : Mix(names, ground.Weights, i, places);
                bool fits = slots == null || Fits(Mixes.Hand[i], slots), over = ground == null || Mixes.Overlaps(i, now);
                if (!all && fits && !over) continue;
                if (fits) area.Add(i, n, 0); else unfit.Add(i, n, 0);
                if (answer == HandAnswer.Drop) { Mixes.Drop(i); any = true; }
                else if (answer != null && over && ground != null) { Mixes.Put(i, Mixes.Hand[i], now); any = true; }
            }
            Say(HandPart.Materials, null, in area, spacing, 0, null);
            Say(HandPart.Materials, null, in unfit, spacing, 0, "they find no room among the tile's four materials, or the terrain has them no more");
        }
        foreach (var (name, grid) in Layers)
        {
            if (grid.Count == 0) continue;
            int l = settings.LayerIndex(name), side = (int)Math.Round(Math.Sqrt(grid.On.Length));
            bool gone = l < 0 || settings.Layers[l].Derived || settings.LayerSide(l) != side;
            var area = new Area();
            for (int i = 0; i < grid.On.Length; i++)
            {
                byte now = ground == null || gone ? (byte)0 : ground.Layers?[l]?[i] ?? 0;
                if (!grid.On[i] || !all && !gone && ground != null && !grid.Overlaps(i, now)) continue;
                area.Add(i, side, 0);
                if (answer == HandAnswer.Drop) { grid.Drop(i); any = true; }
                else if (answer != null && !gone && ground != null) { grid.Put(i, grid.Hand[i], now); any = true; }
            }
            Say(HandPart.Layer, name, in area, settings.TileSize / side, 1, gone ? "the terrain has no such layer to paint any more, or its cells are of another size" : null);
        }
        if (Blocks.Count > 0)
        {
            var area = new Area();
            foreach (int block in Blocks.Keys.ToArray())
            {
                var (hand, under) = Blocks[block];
                var now = ground?.Detail?[block];
                if (!all && ground != null && (NumberOf(now) == under || Same(hand, now))) continue;
                area.Add(block, settings.BlocksAcross, 0);
                if (answer == HandAnswer.Drop) { Blocks.Remove(block); any = true; }
                else if (answer != null && ground != null) { Blocks[block] = (hand, NumberOf(now)); any = true; }
            }
            Say(HandPart.Finer, null, in area, settings.BlockCells * spacing, 1, null);
        }
        return any;

        void Say(HandPart part, string layer, in Area area, float each, int beyond, string why)
        {
            if (area.Count == 0 || found == null) return;
            float x = X * cells * spacing, z = Z * cells * spacing;
            found.Add(new(X, Z, part, layer, area.Count, x + area.X0 * each, z + area.Z0 * each, x + (area.X1 + beyond) * each, z + (area.Z1 + beyond) * each, area.Most * settings.Step,
                ground == null ? "there is no generated ground any more" : why));
        }
    }

    struct Area()
    {
        public int X0 = int.MaxValue, Z0 = int.MaxValue, X1 = -1, Z1 = -1, Count, Most;
        public void Add(int i, int side, int apart)
        {
            int x = i % side, z = i / side;
            X0 = Math.Min(X0, x); X1 = Math.Max(X1, x); Z0 = Math.Min(Z0, z); Z1 = Math.Max(Z1, z);
            Count++; Most = Math.Max(Most, apart);
        }
    }
}
