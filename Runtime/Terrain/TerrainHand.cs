using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Runtime.Terrains;

/// <summary>What of the ground was changed by hand.</summary>
public enum HandPart { Heights, Materials, Layer, Finer }

/// <summary>What is to become of hand edits whose generated ground is another than when they were made (<see cref="HandOverlap"/>).</summary>
public enum HandAnswer
{
    /// <summary>The ground is as it was made by hand, over the new ground as it was over the old.</summary>
    Keep,
    /// <summary>The ground is as generated: the edit goes.</summary>
    Drop,
    /// <summary>A height goes along with the ground below it: up as far as that went up. Materials, layers and finer blocks as with <see cref="Keep"/>.</summary>
    Carry,
}

/// <summary>
/// Samples or cells of a tile that are changed by hand and under which the generated ground is another now than it was then, or which it has
/// no room for. The hand's stand until there is an answer.
/// </summary>
/// <param name="Layer">The layer's name, for <see cref="HandPart.Layer"/>.</param>
/// <param name="Count">How many samples, cells or blocks.</param>
/// <param name="X0">Where they are: the least and greatest x and z, in metres.</param>
/// <param name="Most">Heights: how far the generated ground went at most, in metres.</param>
/// <param name="Why">What else is the matter, or null.</param>
public readonly record struct HandOverlap(int TileX, int TileZ, HandPart Part, string Layer, int Count, float X0, float Z0, float X1, float Z1, float Most, string Why)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"tile {TileX}_{TileZ}, {X0:0.#},{Z0:0.#} to {X1:0.#},{Z1:0.#}: {Count} {Part switch { HandPart.Heights => "heights", HandPart.Materials => "samples of materials", HandPart.Layer => $"cells of {Layer}", _ => "finer blocks" }} changed by hand, {Why ?? "over ground that was generated anew"}{(Most > 0 ? $" (up to {Most:0.##} m higher or lower)" : "")}");
}

/// <summary>What <see cref="TerrainFiles.WriteGenerated"/> did.</summary>
public sealed class GeneratedReport
{
    /// <summary>Tiles given; those of them that were not as they are now; and tiles taken away.</summary>
    public int Tiles { get; internal set; }
    public int Written { get; internal set; }
    public int Deleted { get; internal set; }
    /// <summary>How many tiles have hand edits.</summary>
    public int ByHand { get; internal set; }
    /// <summary>All hand edits that wait for an answer, those of earlier runs too. They are in the ground as they were made: nothing is lost.</summary>
    public IReadOnlyList<HandOverlap> Overlaps { get; internal set; } = [];
    public override string ToString() => $"{Tiles} tiles generated, {Written} written, {Deleted} deleted; {ByHand} with hand edits, {Overlaps.Count} overlaps";
}

// The hand layer: what is changed by hand, kept apart from the ground a generator makes. It is there once hand/hand.json is, and has a file hand/x_z.hand
// for each tile with edits. Everybody who reads the terrain reads the two together.
public sealed partial class TerrainFiles
{
    public const string HandFolder = "hand", HandFile = "hand.json";
    readonly HashSet<(int X, int Z)> byHand = new();

    /// <summary>The terrain keeps hand edits apart from the generated ground.</summary>
    public bool HasHand { get; private set; }
    /// <summary>The tiles with hand edits, in no order.</summary>
    public IReadOnlyCollection<(int X, int Z)> TilesByHand => byHand;
    public bool IsByHand(int tileX, int tileZ) => byHand.Contains((tileX, tileZ));

    void FindHand()
    {
        string folder = PathOf(HandFolder);
        if (!(HasHand = File.Exists(Path.Combine(folder, HandFile)))) return;
        foreach (string path in Directory.GetFiles(folder, "*" + HandTile.Ending))
        {
            var numbers = Path.GetFileNameWithoutExtension(path).Split('_');
            if (numbers.Length == 2 && int.TryParse(numbers[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x) && int.TryParse(numbers[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int z)) byHand.Add((x, z));
            else throw new InvalidDataException($"{path}: a tile's hand edits are called <x>_<z>{HandTile.Ending}");
        }
    }

    string HandPath(int x, int z) => Path.Combine(Folder, HandFolder, Key(x, z) + HandTile.Ending);

    HandTile HandOf(int x, int z)
    {
        if (!byHand.Contains((x, z))) return null;
        string path = HandPath(x, z);
        return HandTile.Parse(Settings, x, z, File.ReadAllBytes(path), path);
    }

    void WriteHand(HandTile hand)
    {
        if (hand.Empty) { File.Delete(HandPath(hand.X, hand.Z)); byHand.Remove((hand.X, hand.Z)); return; }
        Replace(HandPath(hand.X, hand.Z), hand.ToBytes(Settings));
        byHand.Add((hand.X, hand.Z));
    }

    void BeginHand()
    {
        if (HasHand) throw new InvalidOperationException($"{Folder} has a hand layer already");
        Directory.CreateDirectory(PathOf(HandFolder));
        Replace(Path.Combine(Folder, HandFolder, HandFile), Encoding.UTF8.GetBytes("{ \"Version\": 1 }\n"));
        HasHand = true;
    }

    /// <summary>
    /// Begins the hand layer: from now on <see cref="Save"/> writes what differs from the tiles as they are now into files of its own.
    /// </summary>
    public void StartHand() => BeginHand();

    /// <summary>
    /// Begins the hand layer of a terrain that was changed by hand already: <paramref name="generated"/> is what the generator makes, and where
    /// the tiles differ from it is an edit by hand. Generate with the same inputs as when it was exported, or what changed in them counts as one too.
    /// Returns how many tiles have edits. Tiles not given stay as they are.
    /// </summary>
    public int StartHand(IEnumerable<TerrainTile> generated)
    {
        BeginHand();
        foreach (var tile in generated)
        {
            Terrain.CheckSizes(Settings, tile);
            if (Has(tile.X, tile.Z))
            {
                var now = LoadGenerated(tile.X, tile.Z);
                var hand = new HandTile(tile.X, tile.Z);
                // (the edits first: if it ends here they are in both, and in neither never)
                if (hand.Take(Settings, tile, tile, now)) WriteHand(hand);
            }
            WriteGround(tile, true);
        }
        return byHand.Count;
    }

    /// <summary>What a tile is now, against what its files say: the difference goes to the hand layer.</summary>
    void SaveByHand(TerrainTile tile)
    {
        var ground = LoadGenerated(tile.X, tile.Z);
        var hand = HandOf(tile.X, tile.Z) ?? new HandTile(tile.X, tile.Z);
        var was = Copy(ground);
        hand.Lay(Settings, was);
        if (hand.Take(Settings, ground, was, tile)) WriteHand(hand);
    }

    static TerrainTile Copy(TerrainTile tile) => new()
    {
        X = tile.X, Z = tile.Z, Heights = (ushort[])tile.Heights.Clone(), Materials = tile.Materials, Weights = (byte[])tile.Weights?.Clone(),
        Layers = Array.ConvertAll(tile.Layers, l => (byte[])l?.Clone()), Detail = (short[][])tile.Detail?.Clone(),
    };

    // ---------------------------------------------------------------- the generator's side
    /// <summary>
    /// Writes ground a generator made and leaves the hand layer over it: the ground everybody reads is the new one with the hand edits. Where
    /// it is another now below an edit, the edit stands and is listed, until <see cref="Answer"/> says what becomes of it. Only files that change are written.
    /// </summary>
    /// <param name="generated">The tiles, one at a time if they are many; they must meet at their edges, as <see cref="Terrain.Add(TerrainTile)"/> wants them. Of the
    /// layers a bake writes those that are not null are written too.</param>
    /// <param name="whole">These are all there are: other tiles go. Hand edits on those are kept and listed.</param>
    /// <param name="over">Also where there is ground and no hand layer, over whatever was changed by hand in it. Without, that is refused (<see cref="InvalidOperationException"/>):
    /// <see cref="StartHand(IEnumerable{TerrainTile})"/> first.</param>
    public GeneratedReport WriteGenerated(IEnumerable<TerrainTile> generated, bool whole = false, bool over = false)
    {
        if (!HasHand && tiles.Count > 0 && !over)
            throw new InvalidOperationException($"{Folder} has ground and no hand layer: generated ground would go over what was changed by hand in it. Begin one first ({nameof(StartHand)})");
        var report = new GeneratedReport();
        var given = new HashSet<(int X, int Z)>();
        List<(int X, int Z)> fresh = new(), finer = new();
        foreach (var tile in generated)
        {
            Terrain.CheckSizes(Settings, tile);
            if (!given.Add((tile.X, tile.Z))) throw new ArgumentException($"tile {Key(tile.X, tile.Z)} is given twice");
            report.Tiles++;
            var was = Has(tile.X, tile.Z) ? LoadGenerated(tile.X, tile.Z) : null;
            if (was != null && Same(was, tile)) continue;
            WriteGround(tile, true);
            report.Written++;
            if (!HasHand) continue;
            if (was == null) fresh.Add((tile.X, tile.Z));
            if (was?.Detail != null || tile.Detail != null) finer.Add((tile.X, tile.Z));
            if (HandOf(tile.X, tile.Z) is { } hand && hand.Prune(Settings, tile)) WriteHand(hand);
        }
        if (whole)
            foreach (var at in tiles.Where(t => !given.Contains(t)).ToArray()) { DeleteGround(at.X, at.Z); report.Deleted++; }
        if (HasHand && byHand.Count > 0)
        {
            foreach (var (x, z) in fresh) Meet(x, z);
            foreach (var (x, z) in finer) FitFiner(x, z);
        }
        report.ByHand = byHand.Count;
        report.Overlaps = Overlaps();
        return report;
    }

    /// <summary>Adds materials the settings do not have yet, by their names, and writes terrain.json if there were any. For a generator, before its tiles: what is set there by hand stays.</summary>
    public int AddMaterials(IEnumerable<TerrainMaterial> wanted)
    {
        var missing = wanted.Where(m => !Array.Exists(Settings.Materials, s => s.Name == m.Name)).ToArray();
        if (missing.Length == 0) return 0;
        Settings.Materials = [.. Settings.Materials, .. missing];
        SaveSettings();
        return missing.Length;
    }

    void DeleteGround(int x, int z)
    {
        // (its heights first: without them there is no tile)
        File.Delete(PathOf(HeightFile(x, z)));
        tiles.Remove((x, z));
        File.Delete(PathOf(WeightFile(x, z))); File.Delete(PathOf(DetailFile(x, z)));
        for (int i = 0; i < Settings.Layers.Length; i++) File.Delete(PathOf(LayerFile(i, x, z)));
        if (materials.Remove(Key(x, z))) WriteMaterials();
    }

    bool Same(TerrainTile was, TerrainTile now)
    {
        if (!was.Heights.AsSpan().SequenceEqual(now.Heights) || !was.Materials.AsSpan().SequenceEqual(now.Materials)
            || (was.Weights == null) != (now.Weights == null) || !was.Weights.AsSpan().SequenceEqual(now.Weights)) return false;
        for (int i = 0; i < Settings.Layers.Length; i++)
        {
            byte[] a = was.Layers?[i], b = now.Layers?[i];
            if (b == null && Settings.Layers[i].Derived) continue;
            if (a == null || b == null ? (a ?? b) is { } one && one.AsSpan().ContainsAnyExcept((byte)0) : !a.AsSpan().SequenceEqual(b)) return false;
        }
        for (int i = 0; i < Math.Max(was.Detail?.Length ?? 0, now.Detail?.Length ?? 0); i++) if (!HandTile.Same(was.Detail?[i], now.Detail?[i])) return false;
        return true;
    }

    // ---------------------------------------------------------------- tiles side by side
    /// <summary>Tiles held together while something is done where they meet: their generated ground and their hand edits.</summary>
    sealed class Beside(TerrainFiles files)
    {
        readonly Dictionary<(int X, int Z), (TerrainTile Ground, HandTile Hand)> held = new();
        readonly HashSet<(int X, int Z)> changed = new();

        /// <summary>Null: there is no such tile.</summary>
        public (TerrainTile Ground, HandTile Hand)? Tile(int x, int z)
        {
            if (!files.Has(x, z)) return null;
            if (!held.TryGetValue((x, z), out var both)) held[(x, z)] = both = (files.LoadGenerated(x, z), files.HandOf(x, z) ?? new HandTile(x, z));
            return both;
        }

        public void Changed(int x, int z) => changed.Add((x, z));

        /// <summary>The tiles that have a sample of one of them: itself, and those it meets there.</summary>
        public void Holding(int x, int z, int sample, List<(int X, int Z, int Sample)> all)
        {
            all.Clear();
            int n = files.Settings.TileSamples, i = sample % n, j = sample / n;
            for (int dz = j == 0 ? -1 : 0; dz <= (j == n - 1 ? 1 : 0); dz++)
                for (int dx = i == 0 ? -1 : 0; dx <= (i == n - 1 ? 1 : 0); dx++)
                    if (files.Has(x + dx, z + dz)) all.Add((x + dx, z + dz, (j - dz * (n - 1)) * n + i - dx * (n - 1)));
        }

        /// <summary>Writes what changed. The tiles stay held unless they are many.</summary>
        public void Flush()
        {
            foreach (var at in changed) files.WriteHand(held[at].Hand);
            changed.Clear();
            if (held.Count > 40) held.Clear();
        }
    }

    /// <summary>A tile that was not there before takes the heights its neighbours have by hand on their common edges.</summary>
    void Meet(int x, int z)
    {
        var beside = new Beside(this);
        var holding = new List<(int X, int Z, int Sample)>();
        int n = Settings.TileSamples;
        var mine = beside.Tile(x, z).Value;
        for (int i = 0; i < n * n; i++)
        {
            if (i % n != 0 && i % n != n - 1 && i / n != 0 && i / n != n - 1) continue;
            beside.Holding(x, z, i, holding);
            ushort? value = null;
            foreach (var (tx, tz, at) in holding) if (beside.Tile(tx, tz) is { Hand.Heights: { } its } && its.On[at]) { value = its.Hand[at]; break; }
            if (value is not { } height) continue;
            foreach (var (tx, tz, at) in holding)
            {
                var (ground, hand) = beside.Tile(tx, tz).Value;
                if (hand.Heights?.On[at] == true || ground.Heights[at] == height) continue;
                (hand.Heights ??= new(n * n)).Put(at, height, ground.Heights[at]);
                beside.Changed(tx, tz);
            }
        }
        beside.Flush();
    }

    /// <summary>Finer blocks side by side, of which one is by hand and the other generated anew, get the same edge: the hand's; and none beside ground that is not finer.</summary>
    void FitFiner(int x, int z)
    {
        bool any = false;
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) any |= HandOf(x + dx, z + dz) is { Blocks.Count: > 0 };
        if (!any) return;
        var sum = new Terrain(Settings);
        var before = new Dictionary<(int X, int Z), int>();
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) if (Has(x + dx, z + dz)) sum.Put(Load(x + dx, z + dz));
        foreach (var tile in sum.Tiles) before[(tile.X, tile.Z)] = sum.Revision(tile.X, tile.Z);
        if (sum.Tile(x, z) is not { } middle) return;
        int across = Settings.BlocksAcross, span = Settings.BlockSamples - 1;
        // (first the generated ones, then those by hand: what is set last holds)
        for (int pass = 0; pass < 2; pass++)
            foreach (var tile in sum.Tiles.ToArray())
            {
                if (tile.Detail == null) continue;
                var hand = HandOf(tile.X, tile.Z);
                for (int b = 0; b < tile.Detail?.Length; b++)
                {
                    if (tile.Detail[b] is not { } offsets || (hand?.Blocks.ContainsKey(b) == true) != (pass == 1)) continue;
                    int fx = (tile.X * across + b % across) * span, fz = (tile.Z * across + b / across) * span;
                    for (int k = 0; k <= span; k++) { Set(k, 0); Set(k, span); Set(0, k); Set(span, k); }
                    void Set(int i, int j)
                    {
                        // (those round the nine tiles cannot be seen from here: such an edge is left as it is)
                        int wx = fx + i, wz = fz + j, tile0 = across * span;
                        if (wx <= (x - 1) * tile0 || wz <= (z - 1) * tile0 || wx >= (x + 2) * tile0 || wz >= (z + 2) * tile0) return;
                        sum.SetOffset(wx, wz, offsets[j * (span + 1) + i]);
                    }
                }
            }
        foreach (var tile in sum.Tiles) if (sum.Revision(tile.X, tile.Z) != before[(tile.X, tile.Z)]) Save(tile);
    }

    // ---------------------------------------------------------------- overlaps
    /// <summary>The hand edits that wait for an answer: in these tiles, or null for all, one tile after the other.</summary>
    public List<HandOverlap> Overlaps(IEnumerable<(int X, int Z)> of = null)
    {
        var found = new List<HandOverlap>();
        foreach (var (x, z) in (of?.Where(byHand.Contains) ?? byHand).Order().ToArray())
            HandOf(x, z).Look(Settings, Has(x, z) ? LoadGenerated(x, z) : null, found);
        return found;
    }

    /// <summary>
    /// Says what becomes of the overlaps in these tiles, or null for all. Heights on an edge are answered in the tiles beside it too. An edit that finds no
    /// room (<see cref="HandOverlap.Why"/>) can only be dropped, or painted anew. Returns how many tiles changed in their files.
    /// </summary>
    /// <param name="all">With <see cref="HandAnswer.Drop"/>: everything changed by hand in the tiles, not only what overlaps.</param>
    public int Answer(HandAnswer answer, IEnumerable<(int X, int Z)> of = null, bool all = false)
    {
        if (all && answer != HandAnswer.Drop) throw new ArgumentException("what does not overlap needs no answer, unless it is dropped");
        var beside = new Beside(this);
        var holding = new List<(int X, int Z, int Sample)>();
        var touched = new HashSet<(int X, int Z)>();
        foreach (var (x, z) in (of?.Where(byHand.Contains) ?? byHand).Order().ToArray())
        {
            if (!Has(x, z))
            {
                if (answer != HandAnswer.Drop) continue;
                File.Delete(HandPath(x, z)); byHand.Remove((x, z)); touched.Add((x, z));
                continue;
            }
            var (ground, hand) = beside.Tile(x, z).Value;
            int blocks = hand.Blocks.Count;
            if (!hand.Look(Settings, ground, null, answer, all, Height)) continue;
            beside.Changed(x, z); touched.Add((x, z));
            beside.Flush();
            // (a block that is gone, or as generated again: the edges of those beside it)
            if (hand.Blocks.Count == blocks) continue;
            FitFiner(x, z);
            beside = new Beside(this);

            void Height(int sample)
            {
                ushort old = hand.Heights.Hand[sample], under = hand.Heights.Under[sample], now = ground.Heights[sample];
                ushort value = answer switch { HandAnswer.Keep => old, HandAnswer.Drop => now, _ => (ushort)Math.Clamp(old + now - under, 0, ushort.MaxValue) };
                beside.Holding(x, z, sample, holding);
                foreach (var (tx, tz, at) in holding)
                {
                    var (its, edits) = beside.Tile(tx, tz).Value;
                    if (value == its.Heights[at]) edits.Heights?.Drop(at); else (edits.Heights ??= new(its.Heights.Length)).Put(at, value, its.Heights[at]);
                    beside.Changed(tx, tz); touched.Add((tx, tz));
                }
            }
        }
        return touched.Count;
    }

    /// <summary>
    /// Writes the hand edits into the ground itself and ends the hand layer: for a scene whose ground is generated no more. Refused while there are
    /// overlaps: they want an answer first. Returns how many tiles had edits.
    /// </summary>
    public int Fold()
    {
        if (!HasHand) throw new InvalidOperationException($"{Folder} has no hand layer");
        if (Overlaps() is { Count: > 0 } open) throw new InvalidOperationException($"{open.Count} hand edits lie over ground that was generated anew: keep, carry or drop them first. The first: {open[0]}");
        int folded = byHand.Count;
        // (all the ground first: with the edits still over it, it is the same ground, whenever this ends)
        foreach (var (x, z) in byHand) WriteGround(Load(x, z), false);
        foreach (var (x, z) in byHand) File.Delete(HandPath(x, z));
        byHand.Clear();
        File.Delete(Path.Combine(Folder, HandFolder, HandFile));
        if (!Directory.EnumerateFileSystemEntries(PathOf(HandFolder)).Any()) Directory.Delete(PathOf(HandFolder));
        HasHand = false;
        return folded;
    }

    // ---------------------------------------------------------------- what a tile was made from
    /// <summary>Another number, as good as surely, once one of the files <see cref="StampOf"/> reads was written.</summary>
    internal long TouchedOf(int tileX, int tileZ)
    {
        long sum = 17;
        Take(PathOf(HeightFile(tileX, tileZ))); Take(PathOf(WeightFile(tileX, tileZ))); Take(PathOf(DetailFile(tileX, tileZ)));
        for (int i = 0; i < Settings.Layers.Length; i++) if (!Settings.Layers[i].Derived || Settings.Layers[i].Shape != null) Take(PathOf(LayerFile(i, tileX, tileZ)));
        foreach (string name in materials.GetValueOrDefault(Key(tileX, tileZ)) ?? []) foreach (char c in name + "\n") sum = unchecked(sum * 31 + c);
        if (byHand.Contains((tileX, tileZ))) Take(HandPath(tileX, tileZ));
        return sum;

        void Take(string path) { var file = new FileInfo(path); sum = unchecked((sum * 1000003 + (file.Exists ? file.LastWriteTimeUtc.Ticks : 0)) * 1000003 + (file.Exists ? file.Length : -1)); }
    }

    /// <summary>A number for what is in a tile's files, the hand's too, but for layers that only a bake writes and that do nothing to the ground; 0: there is no tile. From any thread, while none saves.</summary>
    public ulong StampOf(int tileX, int tileZ)
    {
        if (!Has(tileX, tileZ)) return 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Take(PathOf(HeightFile(tileX, tileZ))); Take(PathOf(WeightFile(tileX, tileZ))); Take(PathOf(DetailFile(tileX, tileZ)));
        for (int i = 0; i < Settings.Layers.Length; i++) if (!Settings.Layers[i].Derived || Settings.Layers[i].Shape != null) Take(PathOf(LayerFile(i, tileX, tileZ)));
        foreach (string name in materials.GetValueOrDefault(Key(tileX, tileZ)) ?? []) hash.AppendData(Encoding.UTF8.GetBytes(name + "\n"));
        if (byHand.Contains((tileX, tileZ))) Take(HandPath(tileX, tileZ));
        return Math.Max(1, BitConverter.ToUInt64(hash.GetHashAndReset()));

        void Take(string path)
        {
            bool there = File.Exists(path);
            hash.AppendData([there ? (byte)1 : (byte)0]);
            if (!there) return;
            var bytes = BakedScene.ReadAll(path);
            hash.AppendData(BitConverter.GetBytes(bytes.Length)); hash.AppendData(bytes);
        }
    }
}
