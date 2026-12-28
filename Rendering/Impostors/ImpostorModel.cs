using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Impostors;

/// <summary>One rigid piece of a body and where its pictures are: <see cref="ImpostorViews.Columns"/> by the model's rows of them, side by side.</summary>
public struct ImpostorSegment
{
    /// <summary>The joint of the palette it moves with.</summary>
    public int Joint;
    /// <summary>The sphere it was pictured in, in the space it was pictured in.</summary>
    public Vector3 Center;
    public float Radius;
    /// <summary>From that space to the joint's: identity for a palette of skinning matrices, the inverse bind pose for one of bones.</summary>
    public Matrix Bind;
    /// <summary>The first picture's corner in the atlases, the step from one picture to the next and the part of it that is used, in texels.</summary>
    public int X, Y, Stride, Size;
    /// <summary>How far its cards are drawn toward the eye (metres): what is worn over something else wins over it.</summary>
    public float Lift;
    /// <summary>The regions its surface lies in, a bit each; all bits: some of it is in none and cannot be hidden. See <see cref="ImpostorPart.Regions"/>.</summary>
    public ulong Regions;
}

/// <summary>
/// A body's pictures on the CPU: its segments, by parts (a garment, a colourway; a plain body is one part), and the atlases level by
/// level. From <see cref="ImpostorModel.Read"/>, <see cref="Load"/>, or a game's own older file. The channels, in this order:
/// <list type="number">
/// <item>albedo, as it is displayed; alpha: the region, 1 + its number in 255ths, 0 none (read only by effects with IMPOSTOR_REGIONS)</item>
/// <item>the normal in the segment's space, 0.5 + 0.5 n; alpha: the surface's height over the picture's middle plane, 0.5 + height / diameter</item>
/// <item>metalness, smoothness, occlusion; alpha: coverage, the edge at 0.5</item>
/// <item>light of its own; left out by bodies that have none</item>
/// </list>
/// </summary>
public sealed class ImpostorData
{
    public const string Extension = ".impostor";
    const uint Magic = 0x504D4943;   // "CIMP"
    public const int Version = 1;

    /// <summary><see cref="Levels"/>: how many levels are sampled; those below mix neighbouring pictures and are not in here.</summary>
    public int Width, Height, Rows, Levels;
    /// <summary><see cref="SurfaceFormat.Color"/> or <see cref="SurfaceFormat.Bc7EXT"/>.</summary>
    public SurfaceFormat Format;
    public ImpostorSegment[] Segments = [];
    /// <summary>Each part's first segment and how many it has.</summary>
    public (int First, int Count)[] Parts = [];
    /// <summary>Three or four atlases, each its levels one after the other.</summary>
    public byte[][] Channels = [];

    internal static int LevelBytes(SurfaceFormat format, int width, int height, int level)
    {
        int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
        return format == SurfaceFormat.Bc7EXT ? (w + 3) / 4 * ((h + 3) / 4) * 16 : w * h * 4;
    }

    int ChannelBytes()
    {
        long bytes = 0;
        for (int i = 0; i < Levels; i++) bytes += LevelBytes(Format, Width, Height, i);
        return checked((int)bytes);
    }

    /// <summary>Throws <see cref="InvalidDataException"/> where the parts do not fit together.</summary>
    public void Check()
    {
        static void Must(bool ok, string what) { if (!ok) throw new InvalidDataException("impostor: " + what); }
        Must(Width is > 0 and <= 16384 && Height is > 0 and <= 16384 && Rows is > 0 and <= 64, $"{Width} x {Height}, {Rows} rows");
        Must(Levels >= 1 && Levels <= System.Numerics.BitOperations.Log2((uint)Math.Max(Width, Height)) + 1, $"{Levels} levels");
        Must(Format is SurfaceFormat.Color or SurfaceFormat.Bc7EXT, $"the format {Format}");
        Must(Channels.Length is 3 or 4, $"{Channels.Length} channels");
        int bytes = ChannelBytes();
        foreach (var c in Channels) Must(c.Length == bytes, $"a channel of {c.Length} bytes, {bytes} expected");
        foreach (var s in Segments)
            Must(s.Joint >= 0 && s.Radius > 0 && s.Size > 0 && s.Size <= s.Stride && s.X >= 0 && s.Y >= 0
                && s.X + (long)s.Stride * ImpostorViews.Columns <= Width && s.Y + (long)s.Stride * Rows <= Height, "a segment outside the atlas");
        foreach (var (first, count) in Parts) Must(first >= 0 && count >= 0 && (long)first + count <= Segments.Length, "a part without its segments");
    }

    /// <summary>The same as BC7 blocks, a quarter of the memory. Refused where a part has regions: their numbers must stay exact.</summary>
    public ImpostorData Compressed()
    {
        if (Format == SurfaceFormat.Bc7EXT) return this;
        Check();
        foreach (var s in Segments)
            if (s.Regions != ulong.MaxValue) throw new InvalidOperationException("Pictures with regions are not compressed.");
        if ((Width >> Levels - 1) % 4 != 0 || (Height >> Levels - 1) % 4 != 0) throw new InvalidOperationException("Pictures smaller than 4 texels are not compressed.");
        var packed = new byte[Channels.Length][];
        Parallel.For(0, packed.Length, c =>
        {
            using var all = new MemoryStream();
            int offset = 0;
            for (int i = 0; i < Levels; i++)
            {
                int bytes = LevelBytes(Format, Width, Height, i);
                all.Write(Bc7.Encode(Channels[c].AsSpan(offset, bytes).ToArray(), Width >> i, Height >> i));
                offset += bytes;
            }
            packed[c] = all.ToArray();
        });
        return new() { Width = Width, Height = Height, Rows = Rows, Levels = Levels, Format = SurfaceFormat.Bc7EXT, Segments = Segments, Parts = Parts, Channels = packed };
    }

    public void Save(string path) { using var file = File.Create(path); Write(file); }

    public void Write(Stream to)
    {
        Check();
        using var w = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic); w.Write(Version);
        w.Write(Width); w.Write(Height); w.Write(Rows); w.Write(Levels); w.Write(Format == SurfaceFormat.Bc7EXT); w.Write(Channels.Length);
        w.Write(Segments.Length);
        foreach (var s in Segments)
        {
            w.Write(s.Joint); w.Write(s.Center.X); w.Write(s.Center.Y); w.Write(s.Center.Z); w.Write(s.Radius);
            var bind = s.Bind;
            w.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref bind, 1)));
            w.Write(s.X); w.Write(s.Y); w.Write(s.Stride); w.Write(s.Size); w.Write(s.Lift); w.Write(s.Regions);
        }
        w.Write(Parts.Length);
        foreach (var (first, count) in Parts) { w.Write(first); w.Write(count); }
        w.Flush();
        using var pack = new ZLibStream(to, CompressionLevel.Optimal, leaveOpen: true);
        foreach (var c in Channels) pack.Write(c);
    }

    /// <summary>Reads a file on any thread; <see cref="ImpostorModel(GraphicsDevice, ImpostorData)"/> uploads it.</summary>
    public static ImpostorData Load(string path)
    {
        using var file = new BufferedStream(File.OpenRead(path), 65536);
        try { return Read(file); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    public static ImpostorData Read(Stream from)
    {
        using var r = new BinaryReader(from, System.Text.Encoding.UTF8, leaveOpen: true);
        if (r.ReadUInt32() != Magic) throw new InvalidDataException("not an impostor of the engine's");
        int version = r.ReadInt32();
        if (version is < 1 or > Version) throw new InvalidDataException($"an impostor of version {version}; this reads up to {Version}");
        var data = new ImpostorData { Width = r.ReadInt32(), Height = r.ReadInt32(), Rows = r.ReadInt32(), Levels = r.ReadInt32() };
        data.Format = r.ReadBoolean() ? SurfaceFormat.Bc7EXT : SurfaceFormat.Color;
        int channels = Count(r, 4);
        data.Segments = new ImpostorSegment[Count(r, 1 << 20)];
        for (int i = 0; i < data.Segments.Length; i++)
        {
            ref var s = ref data.Segments[i];
            s.Joint = r.ReadInt32(); s.Center = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); s.Radius = r.ReadSingle();
            from.ReadExactly(MemoryMarshal.AsBytes(new Span<Matrix>(ref s.Bind)));
            s.X = r.ReadInt32(); s.Y = r.ReadInt32(); s.Stride = r.ReadInt32(); s.Size = r.ReadInt32(); s.Lift = r.ReadSingle(); s.Regions = r.ReadUInt64();
        }
        data.Parts = new (int, int)[Count(r, 1 << 20)];
        for (int i = 0; i < data.Parts.Length; i++) data.Parts[i] = (r.ReadInt32(), r.ReadInt32());
        if (data.Width is <= 0 or > 16384 || data.Height is <= 0 or > 16384 || data.Levels is < 1 or > 15) throw new InvalidDataException("a size out of range");
        using var unpack = new ZLibStream(from, CompressionMode.Decompress, leaveOpen: true);
        data.Channels = new byte[channels][];
        for (int i = 0; i < channels; i++) unpack.ReadExactly(data.Channels[i] = new byte[data.ChannelBytes()]);
        data.Check();
        return data;
    }

    static int Count(BinaryReader r, int most)
    {
        int count = r.ReadInt32();
        return count >= 0 && count <= most ? count : throw new InvalidDataException($"a count of {count}");
    }
}

/// <summary>A body's pictures on the GPU, for <see cref="ImpostorRenderer"/>: read from a file, or taken by <see cref="ImpostorCapture"/>.</summary>
public sealed class ImpostorModel : IDisposable
{
    public readonly int Width, Height, Rows, Levels;
    public readonly ImpostorSegment[] Segments;
    public readonly (int First, int Count)[] Parts;
    /// <summary>The atlases, as <see cref="ImpostorData"/> lists them.</summary>
    public readonly Texture2D[] Channels;

    /// <summary>What was added to be drawn (<see cref="ImpostorRenderer.Add(ImpostorModel, int, in ImpostorBody)"/>).</summary>
    internal ImpostorInstance[] Queue = [];
    internal int Queued;
    internal ImpostorRenderer Owner;

    public ImpostorModel(GraphicsDevice gpu, ImpostorData data)
    {
        data.Check();
        (Width, Height, Rows, Levels, Segments, Parts) = (data.Width, data.Height, data.Rows, data.Levels, data.Segments, data.Parts);
        Channels = new Texture2D[data.Channels.Length];
        try
        {
            for (int c = 0; c < Channels.Length; c++)
            {
                // (levels past the last one sampled stay empty: the device wants a whole chain)
                Channels[c] = new Texture2D(gpu, Width, Height, Levels > 1, data.Format);
                for (int i = 0, offset = 0; i < Levels; i++)
                {
                    int bytes = ImpostorData.LevelBytes(data.Format, Width, Height, i);
                    Channels[c].SetData(i, null, data.Channels[c], offset, bytes);
                    offset += bytes;
                }
            }
        }
        catch { Dispose(); throw; }
    }

    internal ImpostorModel(int width, int height, int rows, int levels, ImpostorSegment[] segments, (int, int)[] parts, Texture2D[] channels) =>
        (Width, Height, Rows, Levels, Segments, Parts, Channels) = (width, height, rows, levels, segments, parts, channels);

    /// <summary>The pictures back from the GPU, to save them. Waits for the device: a tool's or a first start's work, no frame's.</summary>
    public ImpostorData Read()
    {
        var data = new ImpostorData { Width = Width, Height = Height, Rows = Rows, Levels = Levels, Format = Channels[0].Format, Segments = Segments, Parts = Parts, Channels = new byte[Channels.Length][] };
        for (int c = 0; c < Channels.Length; c++)
        {
            int total = 0;
            for (int i = 0; i < Levels; i++) total += ImpostorData.LevelBytes(data.Format, Width, Height, i);
            data.Channels[c] = new byte[total];
            for (int i = 0, offset = 0; i < Levels; i++)
            {
                int bytes = ImpostorData.LevelBytes(data.Format, Width, Height, i);
                Channels[c].GetData(i, null, data.Channels[c], offset, bytes);
                offset += bytes;
            }
        }
        return data;
    }

    public void Dispose() { foreach (var c in Channels) c?.Dispose(); Queued = 0; }
}
