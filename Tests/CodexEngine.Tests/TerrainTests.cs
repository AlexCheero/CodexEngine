using System.IO.Compression;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Terrains;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The terrain's queries and files (<see cref="Terrain"/>, <see cref="TerrainFiles"/>) and the images its grids are kept in.</summary>
static class TerrainTests
{
    const int Side = 257;

    static TerrainSettings Settings(float spacing = 2) => new()
    {
        Spacing = spacing, Step = .01f, Base = -50, TileSamples = 129,
        Materials = [new() { Name = "grass", Albedo = "Ground/grass.png", Scale = 4 }, new() { Name = "rock" }],
        Layers =
        [
            new() { Name = "Cover", Cell = spacing, Values = new() { ["None"] = 0, ["Light"] = 1, ["Heavy"] = 2 } },
            new() { Name = "Passable", Cell = spacing / 2, Derived = true },
        ],
    };

    /// <summary>A made-up grid of 257 x 257: hills, with rough ground over them.</summary>
    static ushort[] Hills(int seed = 5)
    {
        var random = new Random(seed);
        var grid = new ushort[Side * Side];
        for (int j = 0; j < Side; j++)
            for (int i = 0; i < Side; i++)
                grid[j * Side + i] = (ushort)(8000 + 3000 * Math.Sin(i * .05) * Math.Cos(j * .037) + random.Next(-150, 151));
        return grid;
    }

    /// <summary>Cuts the grid into the four tiles about the origin, and fills their other grids with what can be told again.</summary>
    static IEnumerable<TerrainTile> Cut(ushort[] grid, TerrainSettings settings)
    {
        for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
            {
                var tile = new TerrainTile { X = x, Z = z, Heights = new ushort[129 * 129], Materials = ["rock", "grass"], Weights = new byte[129 * 129 * 4], Layers = new byte[2][] };
                for (int j = 0; j < 129; j++)
                    for (int i = 0; i < 129; i++) tile.Heights[j * 129 + i] = grid[((z + 1) * 128 + j) * Side + (x + 1) * 128 + i];
                new Random(x * 7 + z).NextBytes(tile.Weights);
                for (int l = 0; l < 2; l++) { tile.Layers[l] = new byte[settings.LayerSide(l) * settings.LayerSide(l)]; new Random(x + z * 3 + l).NextBytes(tile.Layers[l]); }
                yield return tile;
            }
    }

    static Terrain Whole(ushort[] grid, TerrainSettings settings)
    {
        var terrain = new Terrain(settings);
        foreach (var tile in Cut(grid, settings)) terrain.Add(tile);
        return terrain;
    }

    /// <summary>MassFrontier's MapData.Height over one grid centred on the origin, with lengths in any one unit.</summary>
    static long Ported(ushort[] heights, int side, long spacing, long x, long y)
    {
        long span = (side - 1) * spacing, origin = -span / 2;
        long ox = Math.Clamp(x - origin, 0, span), oy = Math.Clamp(y - origin, 0, span);
        int i = (int)Math.Min(ox / spacing, side - 2), j = (int)Math.Min(oy / spacing, side - 2);
        long a = ox - i * spacing, b = oy - j * spacing, s = spacing;
        long h00 = heights[j * side + i], h10 = heights[j * side + i + 1], h01 = heights[(j + 1) * side + i], h11 = heights[(j + 1) * side + i + 1];
        long n = a >= b ? h00 * (s - a) + h10 * (a - b) + h11 * b : h00 * (s - b) + h01 * (b - a) + h11 * a;
        n = 2 * n + s; long d = 2 * s;
        return n >= 0 ? n / d : -((-n + d - 1) / d);
    }

    /// <summary>100,000 random points, with the whole edge of the terrain: the integer query gives the ported formula's numbers.</summary>
    [Test]
    public static void IntegerHeightsAreThePortedFormulas()
    {
        foreach (float spacing in new[] { 2f, .7f })
        {
            var settings = Settings(spacing); var grid = Hills(); var terrain = Whole(grid, settings);
            long s = settings.SpacingMillimetres, half = 128 * s;
            var random = new Random(1);
            for (int k = 0; k < 100_000; k++) Same(random.NextInt64(-half, half + 1), random.NextInt64(-half, half + 1));
            for (long at = -half; at <= half; at += s / 4) { Same(at, half); Same(at, -half); Same(half, at); Same(-half, at); Same(at, 0); Same(0, at); Same(at, at); }

            void Same(long x, long z)
            {
                Check.That(terrain.TryHeightSteps(x, z, out long steps), $"{x}, {z} is on the terrain");
                long wanted = Ported(grid, Side, s, x, z);
                Check.That(steps == wanted, $"at {x}, {z} mm: {steps} steps, the formula has {wanted}");
            }
        }
    }

    /// <summary>The float query agrees with the integer one to within a step on 100,000 random points, and its normal is the surface's.</summary>
    [Test]
    public static void FloatHeightsAgreeWithIntegerOnes()
    {
        foreach (float spacing in new[] { 2f, .7f })
        {
            var settings = Settings(spacing); var terrain = Whole(Hills(), settings);
            long half = 128 * settings.SpacingMillimetres;
            var random = new Random(2);
            double worst = 0;
            for (int k = 0; k < 100_000; k++)
            {
                long x = random.NextInt64(-half, half + 1), z = random.NextInt64(-half, half + 1);
                Check.That(terrain.TryHeight(x / 1000f, z / 1000f, out float height) & terrain.TryHeightSteps(x, z, out long steps), $"{x}, {z} mm is on the terrain");
                worst = Math.Max(worst, Math.Abs(height - (settings.Base + steps * (double)settings.Step)));
            }
            Check.That(worst <= settings.Step, $"spacing {spacing}: {worst} m apart, a step is {settings.Step}");
            // Along a normal's plane the surface goes on as it was, where it stays on the same triangle.
            for (int k = 0; k < 1000; k++)
            {
                int i = random.Next(-128, 128), j = random.Next(-128, 128);
                bool right = k % 2 == 0;
                float x = (i + (right ? .6f : .2f)) * spacing, z = (j + (right ? .2f : .6f)) * spacing, dx = .1f * spacing, dz = .1f * spacing;
                terrain.TryHeight(x, z, out float here); terrain.TryHeight(x + dx, z + dz * .5f, out float there);
                Check.That(terrain.TryNormal(x, z, out var normal), "a normal");
                Check.Near(N.Vector3.Dot(normal, new N.Vector3(dx, there - here, dz * .5f)), 0, 2e-4f, $"the normal in cell {i}, {j}");
            }
        }
    }

    /// <summary>The far edge of the last tile is on the terrain, a millimetre further is not; nor is a hole between tiles.</summary>
    [Test]
    public static void TheTerrainEndsWhereItsTilesDo()
    {
        var terrain = Whole(Hills(), Settings());
        Check.That(terrain.TryHeight(256, 256, out _) && terrain.TryHeight(-256, 256, out _) && terrain.TryHeightSteps(256_000, -256_000, out _), "the corners");
        Check.That(!terrain.TryHeight(256.01f, 0, out _) && !terrain.TryHeightSteps(0, 256_001, out _) && !terrain.TryHeightSteps(-256_001, 0, out _), "past the edge");
        Check.That(!terrain.TryHeight(float.NaN, 0, out _) && !terrain.TryHeight(float.MaxValue, 0, out _) && !terrain.TryHeightSteps(long.MaxValue / 4, 0, out _), "nowhere");
        terrain.TryHeight(0, 10, out float before);
        terrain.Remove(0, 0);
        Check.That(terrain.Revision(0, 0) == 0 && !terrain.TryHeight(1, 1, out _), "a tile taken out");
        Check.That(terrain.TryHeight(0, 10, out float after) && before == after, "the edge it shared is the neighbour's too");
        Check.That(terrain.TrySample(0, 5, out _) && !terrain.TrySample(1, 5, out _), "and so are its samples");
    }

    /// <summary>The whole grid written tile by tile and read back is equal, with the weights, materials and painted layers.</summary>
    [Test]
    public static void TilesAreReadBackAsWritten()
    {
        using var place = new Place();
        var grid = Hills(); var settings = Settings();
        var files = TerrainFiles.Create(place.Folder, settings);
        var tiles = Cut(grid, settings).ToArray();
        foreach (var tile in tiles) files.Save(tile);
        Check.That(!File.Exists(Path.Combine(place.Folder, "Passable_0_0.png")), "a derived layer is not written with the tile");
        foreach (var tile in tiles) files.SaveLayer("Passable", tile.X, tile.Z, tile.Layers[1]);

        var read = new TerrainFiles(place.Folder);
        Check.That(read.Settings.ToJson() == settings.ToJson() && read.Settings.Layers[0].Values["Heavy"] == 2, "the settings");
        Check.That(read.Tiles.SequenceEqual([(-1, -1), (-1, 0), (0, -1), (0, 0)]), "the list of tiles");
        var terrain = new Terrain(read.Settings);
        foreach (var (x, z) in read.Tiles) terrain.Add(read.Load(x, z));
        foreach (var tile in tiles)
        {
            var other = terrain.Tile(tile.X, tile.Z);
            Check.That(other.Weights.AsSpan().SequenceEqual(tile.Weights) && other.Materials.SequenceEqual(tile.Materials), "the weights");
            for (int l = 0; l < 2; l++) Check.That(other.Layers[l].AsSpan().SequenceEqual(tile.Layers[l]), "the layers");
        }
        for (int j = 0; j < Side; j++)
            for (int i = 0; i < Side; i++)
                Check.That(terrain.TrySample(i - 128, j - 128, out ushort sample) && sample == grid[j * Side + i], $"sample {i}, {j}");
        // Low byte first, whatever the machine.
        var raw = File.ReadAllBytes(Path.Combine(place.Folder, "h_-1_-1.r16"));
        Check.That(raw.Length == 129 * 129 * 2 && raw[2] + raw[3] * 256 == grid[1], "the heights' bytes");
        // Saving the same again gives the same files.
        var before = Directory.GetFiles(place.Folder).ToDictionary(f => f, File.ReadAllBytes);
        foreach (var tile in terrain.Tiles) read.Save(tile);
        Check.That(Directory.GetFiles(place.Folder).Length == before.Count && before.All(f => File.ReadAllBytes(f.Key).AsSpan().SequenceEqual(f.Value)), "saved again, every file is the same");
    }

    /// <summary>A tile that does not meet its neighbour, or has the wrong size, is refused with the tiles' names and changes nothing.</summary>
    [Test]
    public static void TilesMeetTheirNeighbours()
    {
        var settings = Settings(); var tiles = Cut(Hills(), settings).ToArray(); var terrain = new Terrain(settings);
        terrain.Add(tiles[0]); terrain.Add(tiles[1]);
        for (int k = 0; k < 129; k++) Check.That(tiles[0].Heights[k * 129 + 128] == tiles[1].Heights[k * 129], "the shared edge");
        var bad = (ushort[])tiles[3].Heights.Clone();
        bad[0]++;   // (the one sample all four have)
        Refused(() => terrain.Add(0, 0, bad), "0_0", "-1_-1");
        Refused(() => terrain.Add(0, 0, new ushort[5]), "0_0", "5 heights");
        Refused(() => terrain.Add(new TerrainTile { X = 1, Heights = new ushort[129 * 129], Materials = ["snow"] }), "1_0", "snow");
        Check.That(terrain.Tile(0, 0) == null && terrain.Tiles.Count == 2, "nothing was added");
        terrain.Add(tiles[3]);
        Check.That(terrain.Tiles.Count == 3, "the right one is");
    }

    /// <summary>An edit reaches every tile that has the sample, and only their revisions change; a tile added anew has another.</summary>
    [Test]
    public static void EditsRaiseRevisions()
    {
        var terrain = Whole(Hills(), Settings());
        int[] Revisions() => [terrain.Revision(-1, -1), terrain.Revision(0, -1), terrain.Revision(-1, 0), terrain.Revision(0, 0)];
        string Changed(Action edit) { var was = Revisions(); edit(); var now = Revisions(); return string.Concat(was.Select((r, i) => r == now[i] ? '.' : 'x')); }
        Check.That(Changed(() => terrain.SetSample(5, 5, 1)) == "...x", "inside a tile");
        Check.That(Changed(() => terrain.SetSample(5, 5, 1)) == "....", "the same value is no edit");
        Check.That(Changed(() => terrain.SetSample(0, 5, 2)) == "..xx", "on an edge");
        Check.That(Changed(() => terrain.SetSample(0, 0, 3)) == "xxxx", "on the corner");
        Check.That(terrain.Tile(-1, -1).Heights[^1] == 3 && terrain.Tile(0, 0).Heights[0] == 3, "in both tiles' arrays");
        Check.That(terrain.TryHeightSteps(0, 0, out long steps) && steps == 3, "and in the surface");
        Check.That(!terrain.SetSample(500, 0, 1), "where no tile is");
        var tile = terrain.Tile(0, 0);
        Check.That(Changed(() => { terrain.Remove(0, 0); terrain.Add(tile); }) == "...x", "taken out and added");
    }

    /// <summary>A layer has cells of its own size, on both sides of the origin; a derived one is not painted.</summary>
    [Test]
    public static void LayersHaveTheirOwnCells()
    {
        var settings = Settings();
        var terrain = new Terrain(settings);
        terrain.Add(0, 0, new ushort[129 * 129]); terrain.Add(-1, 0, new ushort[129 * 129]);
        var cover = terrain.Layer("Cover");
        int heights = terrain.Revision(-1, 0), was = cover.Revision(-1, 0);
        Check.That(cover.At(-1, 1) == 0 && cover.SetCell(-1, 0, 2), "a cell left of the origin");
        Check.That(cover.At(-.01f, 1.9f) == 2 && cover.At(-2, 0) == 2 && cover.At(0, 0) == 0 && cover.At(-2.01f, 0) == 0 && cover.AtMillimetres(-1, 1999) == 2 && cover.AtMillimetres(-2001, 0) == 0, "the points in it");
        Check.That(cover.Revision(-1, 0) != was && terrain.Revision(-1, 0) == heights, "its revision, not the heights'");
        Check.That(cover.At(0, -1) == 0 && !cover.SetCell(0, -1, 1), "no tile there");
        Check.That(settings.LayerSide(1) == 256, "cells of half the spacing");
        bool refused = false;
        try { terrain.Layer("Passable").SetCell(0, 0, 1); } catch (InvalidOperationException) { refused = true; }
        Check.That(refused, "a derived layer is refused");
    }

    /// <summary>Asking allocates nothing.</summary>
    [Test]
    public static void QueriesMakeNoGarbage()
    {
        var terrain = Whole(Hills(), Settings()); var cover = terrain.Layer("Cover");
        Ask(); long before = GC.GetAllocatedBytesForCurrentThread(); Ask();
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "bytes allocated");
        void Ask()
        {
            for (int k = -300; k < 300; k++)
            {
                terrain.TryHeight(k, k * .5f, out _); terrain.TryNormal(k, k * .5f, out _); terrain.TryHeightSteps(k * 1000, k * 500, out _); terrain.TrySample(k, k, out _);
                cover.At(k, k); cover.AtMillimetres(k, k); terrain.SetSample(k, 0, (ushort)(k & 1)); cover.SetCell(k, 0, (byte)(k & 1)); terrain.Revision(k, 0); terrain.Layer("Cover");
            }
        }
    }

    /// <summary>Settings that cannot be are refused and say why; what the engine does not know in them is kept.</summary>
    [Test]
    public static void SettingsAreChecked()
    {
        Refused(() => TerrainSettings.Parse("""{"Spacing": 0.0005}"""), "Spacing", "millimetres");
        Refused(() => TerrainSettings.Parse("""{"TileSamples": 128}"""), "TileSamples", "128");
        Refused(() => TerrainSettings.Parse("""{"Step": 0}"""), "Step", "0");
        Refused(() => TerrainSettings.Parse("""{"Layers": [{"Name": "Cover", "Cell": 3}]}"""), "Cover", "whole number");
        Refused(() => TerrainSettings.Parse("""{"Layers": [{"Name": "W", "Cell": 1}]}"""), "'W'", "called");
        Refused(() => TerrainSettings.Parse("""{"Materials": [{"Name": "a"}, {"Name": "A"}]}"""), "material", "'A'");
        var kept = TerrainSettings.Parse("""{"Spacing": 2, "Made": "by hand", "Layers": [{"Name": "Cover", "Cell": 2, "Colors": {"Light": "#80ff00"}}]}""").ToJson();
        Check.That(kept.Contains("by hand") && kept.Contains("#80ff00") && !kept.Contains("SpacingMillimetres"), kept);
    }

    /// <summary>A damaged file is said with its path.</summary>
    [Test]
    public static void WrongFilesAreNamed()
    {
        using var place = new Place();
        var files = TerrainFiles.Create(place.Folder, Settings());
        files.Save(new TerrainTile { Heights = new ushort[129 * 129] });
        Check.That(Directory.GetFiles(place.Folder).Length == 2, "a tile with heights alone is one file");
        Check.That(files.Load(0, 0) is { Weights: null } bare && bare.Layers[0] == null, "and reads so");
        File.WriteAllBytes(Path.Combine(place.Folder, "Cover_0_0.png"), new PngImage { Width = 2, Height = 2, Data = new byte[4] }.Encode());
        Refused(() => files.Load(0, 0), "Cover_0_0.png", "2 x 2");
        File.WriteAllText(Path.Combine(place.Folder, "Cover_0_0.png"), "no image at all");
        Refused(() => files.Load(0, 0), "Cover_0_0.png", "PNG");
        File.WriteAllBytes(Path.Combine(place.Folder, "h_0_0.r16"), new byte[7]);
        Refused(() => files.Load(0, 0), "h_0_0.r16", "7 bytes");
        File.WriteAllBytes(Path.Combine(place.Folder, "h_01_0.r16"), new byte[7]);
        Refused(() => new TerrainFiles(place.Folder), "h_01_0.r16", "called");
    }

    /// <summary>Images of every kind come back as written, and one written with each of the five filters is read.</summary>
    [Test]
    public static void ImagesAreReadBack()
    {
        foreach (int depth in new[] { 8, 16 })
            for (int channels = 1; channels <= 4; channels++)
            {
                var data = new byte[13 * 7 * channels * depth / 8];
                new Random(channels * depth).NextBytes(data);
                var image = new PngImage { Width = 13, Height = 7, Channels = channels, BitDepth = depth, Data = data };
                foreach (var file in new[] { image.Encode(), Filtered(image) })
                    Check.That(PngImage.TryDecode(file, out var read) && (read.Width, read.Height, read.Channels, read.BitDepth) == (13, 7, channels, depth) && read.Data.AsSpan().SequenceEqual(data), $"{channels} channels of {depth} bits");
                var cut = image.Encode();
                Refused(() => PngImage.TryDecode(cut[..^20], out _), "cut short", "");
            }

        // Row y with filter y % 5, through the encoder's own chunks: only the packed data differs.
        static byte[] Filtered(PngImage image)
        {
            int pixel = image.Channels * image.BitDepth / 8, stride = image.Width * pixel;
            var lines = new MemoryStream();
            for (int y = 0; y < image.Height; y++)
            {
                lines.WriteByte((byte)(y % 5));
                for (int i = 0; i < stride; i++)
                {
                    int At(int row, int at) => row < 0 || at < 0 ? 0 : image.Data[row * stride + at];
                    int a = At(y, i - pixel), b = At(y - 1, i), c = At(y - 1, i - pixel), p = a + b - c;
                    int near = Math.Abs(p - a) <= Math.Abs(p - b) && Math.Abs(p - a) <= Math.Abs(p - c) ? a : Math.Abs(p - b) <= Math.Abs(p - c) ? b : c;
                    lines.WriteByte((byte)(At(y, i) - (y % 5) switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => near }));
                }
            }
            var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Fastest, true)) z.Write(lines.ToArray());
            var plain = image.Encode();
            var file = new MemoryStream();
            file.Write(plain, 0, 33);   // the signature and the header
            file.Write([(byte)(packed.Length >> 24), (byte)(packed.Length >> 16), (byte)(packed.Length >> 8), (byte)packed.Length]);
            file.Write("IDAT"u8); file.Write(packed.ToArray()); file.Write(new byte[4]);
            file.Write(plain, plain.Length - 12, 12);
            return file.ToArray();
        }
    }

    static void Refused(Action act, string names, string and)
    {
        try { act(); }
        catch (InvalidDataException e) { Check.That(e.Message.Contains(names) && e.Message.Contains(and), $"it says: {e.Message}"); return; }
        Check.That(false, $"not refused ({names}, {and})");
    }

    sealed class Place : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "codex-terrain-test-" + Guid.NewGuid().ToString("N"));
        public void Dispose() => Directory.Delete(Folder, true);
    }
}
