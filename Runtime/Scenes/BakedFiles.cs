using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Runtime.Scenes;

// (the engine has its own by this name)
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// How a baked scene's binary files are written: deflated whole, numbers of one sort one after the other, each number's
/// bytes of one weight together. Numbers that are alike then take next to nothing, and all come back to the bit.
/// </summary>
static class Packed
{
    public static byte[] Deflate(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();
        using (var zip = new DeflateStream(stream, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var w = new BinaryWriter(zip, Encoding.UTF8)) write(w);
        return stream.ToArray();
    }

    /// <summary>Reads what <see cref="Deflate"/> wrote; what is wrong with it is said with the file's path.</summary>
    public static T Inflate<T>(byte[] bytes, string path, Func<BinaryReader, T> read)
    {
        try
        {
            // (unpacked first: a reader over the packed stream asks it for every number)
            var plain = new MemoryStream(Math.Max(256, bytes.Length * 4));
            using (var zip = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress)) zip.CopyTo(plain);
            plain.Position = 0;
            using var r = new BinaryReader(plain, Encoding.UTF8);
            return read(r);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IndexOutOfRangeException or OverflowException or ArgumentException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>Numbers of two or four bytes: the lowest byte of each, then the next one of each.</summary>
    public static void Write<T>(BinaryWriter w, ReadOnlySpan<T> numbers) where T : unmanaged
    {
        var from = MemoryMarshal.AsBytes(numbers);
        int each = Marshal.SizeOf<T>();
        var to = new byte[from.Length];
        for (int b = 0, at = 0; b < each; b++) for (int i = b; i < from.Length; i += each) to[at++] = from[i];
        w.Write(to);
    }

    public static T[] Read<T>(BinaryReader r, int count) where T : unmanaged
    {
        int each = Marshal.SizeOf<T>();
        if (count < 0 || (long)count * each > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException("it ends too soon");
        var from = r.ReadBytes(count * each);
        var numbers = new T[count];
        var to = MemoryMarshal.AsBytes(numbers.AsSpan());
        for (int b = 0, at = 0; b < each; b++) for (int i = b; i < to.Length; i += each) to[i] = from[at++];
        return numbers;
    }

    /// <summary>The same with each number as how much it is more than the one before.</summary>
    public static void WriteSteps(BinaryWriter w, ReadOnlySpan<int> numbers)
    {
        var steps = new int[numbers.Length];
        for (int i = 0, last = 0; i < steps.Length; i++) { steps[i] = unchecked(numbers[i] - last); last = numbers[i]; }
        Write<int>(w, steps);
    }

    public static int[] ReadSteps(BinaryReader r, int count)
    {
        var numbers = Read<int>(r, count);
        for (int i = 1; i < numbers.Length; i++) numbers[i] = unchecked(numbers[i] + numbers[i - 1]);
        return numbers;
    }

    // ---------------------------------------------------------------- places
    [Flags] enum Form : byte { Turned = 1, Leaning = 2, Sized = 4 }

    /// <summary>Places, each with no more of a turn and a size than it has: none, a turn about the vertical, or all of it.</summary>
    public static void Write(BinaryWriter w, WorldTransform[] places)
    {
        var forms = new byte[places.Length];
        var at = new float[3 * places.Length];
        List<float> about = new(), whole = new(), sizes = new();
        for (int i = 0; i < places.Length; i++)
        {
            ref readonly var p = ref places[i];
            at[i] = p.Position.X; at[places.Length + i] = p.Position.Y; at[2 * places.Length + i] = p.Position.Z;
            var q = p.Rotation;
            var form = default(Form);
            // (to the bit: a 0 with a sign is not one that can be left out)
            if (!Zero(q.X) || !Zero(q.Z)) { form |= Form.Leaning; whole.AddRange([q.X, q.Y, q.Z, q.W]); }
            else if (!Zero(q.Y) || q.W != 1) { form |= Form.Turned; about.AddRange([q.Y, q.W]); }
            if (p.Scale != 1) { form |= Form.Sized; sizes.Add(p.Scale); }
            forms[i] = (byte)form;
        }
        w.Write(forms);
        Write<float>(w, at); Write<float>(w, CollectionsMarshal.AsSpan(about)); Write<float>(w, CollectionsMarshal.AsSpan(whole)); Write<float>(w, CollectionsMarshal.AsSpan(sizes));

        static bool Zero(float x) => BitConverter.SingleToInt32Bits(x) == 0;
    }

    public static WorldTransform[] ReadPlaces(BinaryReader r, int count)
    {
        var forms = Read<byte>(r, count);
        var at = Read<float>(r, checked(3 * count));
        var about = Read<float>(r, 2 * forms.Count(f => ((Form)f & Form.Turned) != 0));
        var whole = Read<float>(r, 4 * forms.Count(f => ((Form)f & Form.Leaning) != 0));
        var sizes = Read<float>(r, forms.Count(f => ((Form)f & Form.Sized) != 0));
        var places = new WorldTransform[count];
        int a = 0, l = 0, s = 0;
        for (int i = 0; i < count; i++)
        {
            var form = (Form)forms[i];
            var place = new WorldTransform { Position = new(at[i], at[count + i], at[2 * count + i]), Rotation = System.Numerics.Quaternion.Identity, Scale = 1 };
            if ((form & Form.Leaning) != 0) { place.Rotation = new(whole[l], whole[l + 1], whole[l + 2], whole[l + 3]); l += 4; }
            else if ((form & Form.Turned) != 0) { place.Rotation = new(0, about[a], 0, about[a + 1]); a += 2; }
            if ((form & Form.Sized) != 0) place.Scale = sizes[s++];
            places[i] = place;
        }
        return places;
    }
}

/// <summary>What things collide with of one mesh: its corners, each once, and three indices a triangle. One file for all that have it, called by what is in it.</summary>
sealed class BakedShape
{
    const int Signature = 0x48534543; // "CESH"
    public const string Ending = ".shape";

    public Vector3[] Corners = [];
    public int[] Indices = [];

    public byte[] ToBytes() => Packed.Deflate(w =>
    {
        w.Write(Signature); w.Write(Corners.Length); w.Write(Indices.Length);
        var flat = new float[3 * Corners.Length];
        for (int i = 0; i < Corners.Length; i++) { flat[i] = Corners[i].X; flat[Corners.Length + i] = Corners[i].Y; flat[2 * Corners.Length + i] = Corners[i].Z; }
        Packed.Write<float>(w, flat);
        Packed.WriteSteps(w, Indices);
    });

    /// <summary>The solver's shape of it; null: it has no triangle of any size.</summary>
    public static PreparedShape Load(byte[] bytes, string path) => Packed.Inflate(bytes, path, r =>
    {
        if (r.ReadInt32() != Signature) throw new InvalidDataException("not a shape this reads: bake the scene again");
        int corners = r.ReadInt32(), count = r.ReadInt32();
        var flat = Packed.Read<float>(r, checked(3 * corners));
        var points = new float[flat.Length];
        for (int i = 0; i < corners; i++) { points[3 * i] = flat[i]; points[3 * i + 1] = flat[corners + i]; points[3 * i + 2] = flat[2 * corners + i]; }
        var indices = Packed.ReadSteps(r, count);
        foreach (int i in indices) if ((uint)i >= (uint)corners) throw new InvalidDataException($"it has a corner {i}, of {corners}");
        return PreparedShape.Mesh(points, indices);
    });
}

/// <summary>A terrain tile as one file: all that <see cref="TerrainFiles"/> keeps of it, packed.</summary>
static class BakedTile
{
    const int Signature = 0x4C544543; // "CETL"
    public const string Ending = ".tile";

    public static byte[] ToBytes(TerrainSettings settings, TerrainTile tile) => Packed.Deflate(w => Write(w, settings, tile));

    public static TerrainTile Parse(TerrainSettings settings, int x, int z, byte[] bytes, string path) => Packed.Inflate(bytes, path, r => Read(r, settings, x, z));

    public static void Write(BinaryWriter w, TerrainSettings settings, TerrainTile tile)
    {
        int n = settings.TileSamples;
        w.Write(Signature); w.Write(n); w.Write(settings.Detail); w.Write(settings.Layers.Length);
        w.Write((byte)tile.Materials.Length);
        foreach (string name in tile.Materials) w.Write(name);
        // (each height as what it is more than the plane through the three before it says)
        var steps = new ushort[n * n];
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) steps[j * n + i] = unchecked((ushort)(tile.Heights[j * n + i] - Guess(tile.Heights, n, i, j)));
        Packed.Write<ushort>(w, steps);
        w.Write(tile.Weights != null);
        if (tile.Weights != null) Packed.Write(w, MemoryMarshal.Cast<byte, uint>(tile.Weights.AsSpan()).ToArray().AsSpan().ReadOnly());
        for (int l = 0; l < settings.Layers.Length; l++)
        {
            var grid = tile.Layers?[l];
            w.Write(grid != null);
            if (grid != null) w.Write(grid);
        }
        int count = tile.Detail?.Count(b => b != null) ?? 0;
        w.Write(count);
        for (int b = 0; count > 0 && b < tile.Detail.Length; b++)
            if (tile.Detail[b] is { } offsets) { w.Write(b); Packed.Write<short>(w, offsets); }
    }

    public static TerrainTile Read(BinaryReader r, TerrainSettings settings, int x, int z)
    {
        int n = settings.TileSamples;
        if (r.ReadInt32() != Signature || r.ReadInt32() != n || r.ReadInt32() != settings.Detail || r.ReadInt32() != settings.Layers.Length) throw new InvalidDataException("not a tile of this terrain: bake the scene again");
        var tile = new TerrainTile { X = x, Z = z, Materials = new string[r.ReadByte()], Layers = new byte[settings.Layers.Length][] };
        for (int i = 0; i < tile.Materials.Length; i++) tile.Materials[i] = r.ReadString();
        var heights = tile.Heights = Packed.Read<ushort>(r, n * n);
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) heights[j * n + i] = unchecked((ushort)(heights[j * n + i] + Guess(heights, n, i, j)));
        if (r.ReadBoolean()) tile.Weights = MemoryMarshal.AsBytes(Packed.Read<uint>(r, n * n).AsSpan()).ToArray();
        for (int l = 0; l < tile.Layers.Length; l++) if (r.ReadBoolean()) tile.Layers[l] = Packed.Read<byte>(r, settings.LayerSide(l) * settings.LayerSide(l));
        int count = r.ReadInt32();
        if (count > 0) tile.Detail = new short[settings.BlocksAcross * settings.BlocksAcross][];
        for (; count > 0; count--) tile.Detail[r.ReadInt32()] = Packed.Read<short>(r, settings.BlockSamples * settings.BlockSamples);
        Terrain.CheckSizes(settings, tile);
        return tile;
    }

    /// <summary>What a height would be if the ground went on as before: from those to the west and north, which are known.</summary>
    static int Guess(ushort[] h, int n, int i, int j)
    {
        int at = j * n + i;
        return i == 0 ? j == 0 ? 0 : h[at - n] : j == 0 ? h[at - 1] : h[at - 1] + h[at - n] - h[at - n - 1];
    }

    static ReadOnlySpan<T> ReadOnly<T>(this Span<T> span) => span;
}
