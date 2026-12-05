using System;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CodexEngine.Navigation;

/// <summary>What a walkable span is, set by the bake's column callback (<see cref="LayeredNavChunkSettings.Flags"/>) or by
/// a patch's builder. Bits 6 and 7 are free for the game.</summary>
[Flags]
public enum NavSpanFlags : byte
{
    None = 0,
    /// <summary>Open ground under the sky: streets, yards, parks.</summary>
    Surface = 1,
    /// <summary>Under a roof: rooms, passages, covered decks.</summary>
    Indoor = 2,
    /// <summary>Below the street: tunnels and chambers.</summary>
    Sewer = 4,
    /// <summary>A roof under the sky, above another floor.</summary>
    Roof = 8,
    Stairs = 16,
    /// <summary>Where people cross a road.</summary>
    Crossing = 32,
    Spare6 = 64,
    Spare7 = 128,
}

/// <summary>How a span steps into a neighbouring column. Two bits per direction in <see cref="NavSpanGrid"/>.</summary>
public enum NavStep : byte
{
    None = 0,
    /// <summary>A walk, up or down a step.</summary>
    Walk = 1,
    /// <summary>Up or down more than a step but at most <see cref="LayeredNavChunkSettings.MantleHeight"/>: a vault.</summary>
    Climb = 2,
    /// <summary>Off a ledge onto a floor at most <see cref="LayeredNavChunkSettings.DropHeight"/> below; one way.</summary>
    Drop = 3,
}

/// <summary>What a body does to take a link (or, for <see cref="Jump"/> and <see cref="Drop"/> markers with no link, a
/// grid <see cref="NavStep.Climb"/> or <see cref="NavStep.Drop"/>).</summary>
public enum NavLinkKind : byte
{
    None = 0,
    Ladder,
    Manhole,
    Door,
    Hatch,
    Lift,
    Stairs,
    Jump,
    Drop,
}

/// <summary>Bit masks of <see cref="NavLinkKind"/> for a query: which links (and grid vaults and drops) a body may take.</summary>
public static class NavLinkKinds
{
    public const uint All = 0x1FE;
    public static uint Of(NavLinkKind kind) => 1u << (int)kind;
    public static bool Allows(uint mask, NavLinkKind kind) => (mask & (1u << (int)kind)) != 0;
}

/// <summary>
/// A link between two walkable spans that the grid itself does not join: a ladder, a manhole, a door, a hatch, a lift
/// stop, a flight of stairs, a jump, a drop. <see cref="A"/> and <see cref="B"/> are world points on the floors of the two
/// spans (each end is the span whose floor is nearest the point's height in the column under it, within a metre).
/// <see cref="Cost"/> is what taking it costs, in metres of walking; it is raised to at least the ends' horizontal
/// distance. <see cref="Payload"/> is the game's own (a door's entity id, a lift's index). A link goes both ways unless
/// <see cref="OneWay"/>.
/// </summary>
public struct NavLink
{
    public NavLinkKind Kind;
    public bool OneWay;
    public Vector3 A, B;
    public float Cost;
    public int Payload;

    public NavLink(NavLinkKind kind, Vector3 a, Vector3 b, float cost, int payload = 0, bool oneWay = false)
    {
        Kind = kind; A = a; B = b; Cost = cost; Payload = payload; OneWay = oneWay;
    }
}

/// <summary>A route corner's action: take link <see cref="Link"/> (an id from <see cref="ChunkedLayeredNav.AddLink"/>, or -1
/// for a grid vault or drop, or no action with <see cref="NavLinkKind.None"/>) from this corner to the next.</summary>
public readonly record struct NavCornerLink(int Link, NavLinkKind Kind, int Payload)
{
    public static readonly NavCornerLink None = new(-1, NavLinkKind.None, 0);
}

/// <summary>Node keys: a span of the chunk lattice (global column x, z and its ordinal in the column), a span of a patch,
/// and the coarse graph's kinds of node, which sit on lattice spans.</summary>
internal static class NavKey
{
    public const int Bias = 1 << 23;
    public const ulong None = ulong.MaxValue;
    public const ulong PatchBit = 1UL << 63;
    public const int TypeShift = 52;
    public const ulong TypeMask = 3UL << TypeShift;
    /// <summary>Coarse node types: a crossing from column x to x+1, from z to z+1, the end of a baked link.</summary>
    public const ulong CrossX = 1UL << TypeShift, CrossZ = 2UL << TypeShift, LinkEnd = 3UL << TypeShift;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Span(int x, int z, int ordinal) => ((ulong)(uint)(x + Bias) << 28) | ((ulong)(uint)(z + Bias) << 4) | (uint)ordinal;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Patch(int patch, int x, int z, int ordinal) => PatchBit | ((ulong)(uint)patch << 36) | ((ulong)(uint)x << 20) | ((ulong)(uint)z << 4) | (uint)ordinal;
    public static bool IsPatch(ulong key) => (key & PatchBit) != 0;
    public static int X(ulong key) => (int)((key >> 28) & 0xFFFFFF) - Bias;
    public static int Z(ulong key) => (int)((key >> 4) & 0xFFFFFF) - Bias;
    public static int Ordinal(ulong key) => (int)(key & 15);
    public static int PatchId(ulong key) => (int)((key >> 36) & 0x7FFFFFF);
    public static int PatchX(ulong key) => (int)((key >> 20) & 0xFFFF);
    public static int PatchZ(ulong key) => (int)((key >> 4) & 0xFFFF);
    public static ulong Plain(ulong key) => key & ~TypeMask;
}

/// <summary>
/// Walkable spans on a square-celled grid, a column's spans lowest first: the floor height in centimetres, the span's
/// <see cref="NavSpanFlags"/>, and per direction (the eight of <see cref="FlowDirections"/>) how it steps into the
/// neighbouring column (<see cref="NavStep"/>). Which span of that column the step lands on is not stored: it follows from
/// the heights (<see cref="ResolveWalk"/>, <see cref="ResolveDrop"/>), worked out when the grid is loaded and, across a
/// chunk border, when the neighbour is (stitching). A column holds at most 15 spans.
/// </summary>
public abstract class NavSpanGrid
{
    public const int MaxSpansPerColumn = 15;
    internal const int NoTarget = 15;
    internal static readonly int[] Dx = FlowDirections.Dx, Dz = FlowDirections.Dz;

    /// <summary>Columns along x and z.</summary>
    public int Width { get; protected set; }
    public int Length { get; protected set; }
    /// <summary>Column size in metres.</summary>
    public float Step { get; protected set; }
    /// <summary>World x and z of the grid's lower corner.</summary>
    public Vector2 Min { get; protected set; }
    public int SpanCount { get; protected set; }
    /// <summary>Highest step up or down a walk or vault resolves to (centimetres), and the deepest drop.</summary>
    public int ReachCm { get; protected set; }
    public int DropCm { get; protected set; }

    internal int[] RowStart = [];
    internal ushort[] ColumnOffset = [];
    internal short[] Height = [];
    internal byte[] SpanFlags = [];
    internal ushort[] Steps = [];
    internal ushort[] Region = [];
    /// <summary>Four bits per direction: the ordinal of the span a step lands on, <see cref="NoTarget"/> where none (yet).</summary>
    internal uint[] Targets = [];
    /// <summary>A bit per span that is the end of a link (a hint for the search).</summary>
    internal ulong[] LinkBits = [];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int First(int x, int z) => RowStart[z] + ColumnOffset[z * Width + x];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int End(int x, int z) => x + 1 < Width ? RowStart[z] + ColumnOffset[z * Width + x + 1] : RowStart[z + 1];
    public float Floor(int span) => Height[span] * .01f;
    public NavSpanFlags Flags(int span) => (NavSpanFlags)SpanFlags[span];
    public NavStep StepTo(int span, int direction) => (NavStep)((Steps[span] >> (direction * 2)) & 3);
    /// <summary>The walk-connected area a span belongs to within this grid (links and drops aside).</summary>
    public int RegionOf(int span) => Region[span];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool HasLink(int span) => (Volatile.Read(ref LinkBits[span >> 6]) & (1UL << span)) != 0;
    internal void MarkLink(int span, bool on)
    {
        ref ulong word = ref LinkBits[span >> 6];
        word = on ? word | (1UL << span) : word & ~(1UL << span);
    }

    /// <summary>The span of a column a walk or vault from floor <paramref name="from"/> lands on: the nearest in height
    /// within <paramref name="reach"/> centimetres, the lower of two as near; -1 if none.</summary>
    public static int ResolveWalk(short from, ReadOnlySpan<short> column, int reach)
    {
        int best = -1, bestD = int.MaxValue;
        for (int i = 0; i < column.Length; i++)
        {
            int d = Math.Abs(column[i] - from);
            if (d <= reach && d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>The span a drop off floor <paramref name="from"/> lands on: the highest in the column more than 5 cm below it,
    /// if at most <paramref name="drop"/> centimetres below; -1 otherwise.</summary>
    public static int ResolveDrop(short from, ReadOnlySpan<short> column, int drop)
    {
        for (int i = column.Length - 1; i >= 0; i--)
        {
            int below = from - column[i];
            if (below <= 5) continue;
            return below <= drop ? i : -1;
        }
        return -1;
    }

    internal int Resolve(NavStep step, short from, int first, int end) => step == NavStep.Drop
        ? ResolveDrop(from, Height.AsSpan(first, end - first), DropCm)
        : ResolveWalk(from, Height.AsSpan(first, end - first), ReachCm);

    /// <summary>Works out the landing spans of every step that stays inside the grid; steps out of it are left unresolved.</summary>
    internal void DeriveTargets()
    {
        for (int z = 0; z < Length; z++)
            for (int x = 0; x < Width; x++)
                for (int s = First(x, z), e = End(x, z); s < e; s++)
                {
                    uint targets = 0xFFFFFFFF;
                    ushort steps = Steps[s];
                    for (int d = 0; d < 8; d++)
                    {
                        var kind = (NavStep)((steps >> (d * 2)) & 3);
                        if (kind == NavStep.None) continue;
                        int nx = x + Dx[d], nz = z + Dz[d];
                        if ((uint)nx >= (uint)Width || (uint)nz >= (uint)Length) continue;
                        int t = Resolve(kind, Height[s], First(nx, nz), End(nx, nz));
                        if (t >= 0) targets = SetTarget(targets, d, t);
                    }
                    Targets[s] = targets;
                }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint SetTarget(uint targets, int d, int t) => (targets & ~(15u << (d * 4))) | ((uint)t << (d * 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Target(uint targets, int d) => (int)((targets >> (d * 4)) & 15);

    /// <summary>Bytes the grid's arrays take in memory.</summary>
    public virtual long MemoryBytes => RowStart.Length * 4L + ColumnOffset.Length * 2L + Height.Length * 2L + SpanFlags.Length +
        Steps.Length * 2L + Region.Length * 2L + Targets.Length * 4L + LinkBits.Length * 8L;

    /// <summary>Lays out the column index arrays from span counts per column (row-major).</summary>
    internal void Layout(ReadOnlySpan<byte> counts)
    {
        if (RowStart.Length < Length + 1) RowStart = new int[Length + 1];
        if (ColumnOffset.Length < Width * Length) ColumnOffset = new ushort[Width * Length];
        int total = 0;
        for (int z = 0; z < Length; z++)
        {
            RowStart[z] = total;
            int offset = 0;
            for (int x = 0; x < Width; x++)
            {
                ColumnOffset[z * Width + x] = checked((ushort)offset);
                offset += counts[z * Width + x];
            }
            total += offset;
        }
        RowStart[Length] = total;
        SpanCount = total;
    }

    internal void Allocate(int spans)
    {
        if (Height.Length < spans)
        {
            Height = new short[spans]; SpanFlags = new byte[spans]; Steps = new ushort[spans];
            Region = new ushort[spans]; Targets = new uint[spans];
        }
        int words = (spans + 63) >> 6;
        if (LinkBits.Length < words) LinkBits = new ulong[words];
        else Array.Clear(LinkBits, 0, words);
    }

    /// <summary>Labels walk-and-vault connected areas (taken both ways), numbered in span order.</summary>
    internal void LabelRegions(int[] parent)
    {
        int n = SpanCount;
        for (int i = 0; i < n; i++) parent[i] = i;
        static int Find(int[] p, int i) { while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; } return i; }
        for (int z = 0; z < Length; z++)
            for (int x = 0; x < Width; x++)
                for (int s = First(x, z), e = End(x, z); s < e; s++)
                    for (int d = 0; d < 8; d++)
                    {
                        var kind = (NavStep)((Steps[s] >> (d * 2)) & 3);
                        if (kind is NavStep.None or NavStep.Drop) continue;
                        int t = Target(Targets[s], d);
                        if (t == NoTarget) continue;
                        int nx = x + Dx[d], nz = z + Dz[d];
                        int a = Find(parent, s), b = Find(parent, First(nx, nz) + t);
                        if (a != b) { if (a < b) parent[b] = a; else parent[a] = b; }
                    }
        int next = 0;
        for (int i = 0; i < n; i++)
        {
            int root = Find(parent, i);
            if (root == i) { Region[i] = (ushort)Math.Min(next, ushort.MaxValue); next++; }
            else Region[i] = Region[root];
        }
    }
}

/// <summary>
/// The walkable spans of one square region of a streamed world (a city cell): <see cref="NavSpanGrid.Width"/>² columns of
/// <see cref="NavSpanGrid.Step"/> metres from <see cref="NavSpanGrid.Min"/>, chunk (<see cref="X"/>, <see cref="Z"/>) of
/// a <see cref="ChunkedLayeredNav"/>'s lattice. Holds its baked <see cref="Links"/> (ladders, manholes) and its part of the
/// coarse graph (crossings of its borders and its links' ends, with the walking cost between each pair). Built by
/// <see cref="LayeredNavChunkBuilder"/>; saved gzip-compressed (<see cref="Save(string)"/>, <see cref="Load(string)"/>).
/// Immutable once added to a world, except the landing spans of steps across its borders, which the world stitches.
/// </summary>
public sealed class LayeredNavChunk : NavSpanGrid
{
    public const uint Magic = 0x31434C43; // "CLC1"
    public const int Version = 1;

    public int X { get; private set; }
    public int Z { get; private set; }
    public int Columns => Width;
    /// <summary>World x and z of the lattice's origin (chunk 0, 0's lower corner).</summary>
    public Vector2 LatticeOrigin { get; private set; }

    internal NavLink[] BakedLinks = [];
    public ReadOnlySpan<NavLink> Links => BakedLinks;

    // The coarse graph's nodes in this chunk, sorted by key, with the edges between them (CSR).
    internal ulong[] CoarseKeys = [];
    internal short[] CoarseHeight = [];
    internal ushort[] CoarseRegion = [];
    internal int[] CoarseEdgeStart = [0];
    internal int[] CoarseTo = [];
    internal int[] CoarseCost = [];

    public int CoarseNodeCount => CoarseKeys.Length;
    public int CoarseEdgeCount => CoarseTo.Length;

    internal LayeredNavChunk() { }

    internal void Init(int x, int z, int columns, float step, Vector2 latticeOrigin, int reachCm, int dropCm)
    {
        X = x; Z = z; Width = Length = columns; Step = step; LatticeOrigin = latticeOrigin;
        Min = latticeOrigin + new Vector2(x, z) * (columns * step);
        ReachCm = reachCm; DropCm = dropCm;
    }

    public override long MemoryBytes => base.MemoryBytes + CoarseKeys.Length * 12L + CoarseEdgeStart.Length * 4L + CoarseTo.Length * 8L +
        BakedLinks.Length * 36L;

    internal int CoarseIndex(ulong key) => Array.BinarySearch(CoarseKeys, key);

    // ---- storage: little-endian, gzip; arrays written as planes, which compress better than records

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var file = File.Create(path + ".tmp")) Save(file);
        File.Move(path + ".tmp", path, true);
    }

    public static LayeredNavChunk Load(string path)
    {
        using var file = File.OpenRead(path);
        return Load(file);
    }

    /// <summary>Writes the chunk, gzip-compressed, to <paramref name="stream"/> (left open).</summary>
    public void Save(Stream stream)
    {
        using var zip = new GZipStream(stream, CompressionLevel.SmallestSize, true);
        using var w = new BinaryWriter(zip, System.Text.Encoding.UTF8, true);
        w.Write(Magic); w.Write(Version);
        w.Write(X); w.Write(Z); w.Write(Width); w.Write(Step); w.Write(LatticeOrigin.X); w.Write(LatticeOrigin.Y);
        w.Write(ReachCm); w.Write(DropCm); w.Write(SpanCount);
        for (int z = 0; z < Length; z++)
            for (int x = 0; x < Width; x++) w.Write((byte)(End(x, z) - First(x, z)));
        // heights as differences from the span before: neighbours share a floor, so most are zero
        short previous = 0;
        for (int i = 0; i < SpanCount; i++) { w.Write((short)(Height[i] - previous)); previous = Height[i]; }
        w.Write(SpanFlags, 0, SpanCount);
        for (int i = 0; i < SpanCount; i++) w.Write(Steps[i]);
        for (int i = 0; i < SpanCount; i++) w.Write(Region[i]);
        w.Write(CoarseKeys.Length);
        foreach (ulong k in CoarseKeys) w.Write(k);
        foreach (short h in CoarseHeight) w.Write(h);
        foreach (ushort r in CoarseRegion) w.Write(r);
        foreach (int s in CoarseEdgeStart) w.Write(s);
        foreach (int t in CoarseTo) w.Write(t);
        foreach (int c in CoarseCost) w.Write(c);
        w.Write(BakedLinks.Length);
        foreach (var l in BakedLinks)
        {
            w.Write((byte)l.Kind); w.Write(l.OneWay);
            w.Write(l.A.X); w.Write(l.A.Y); w.Write(l.A.Z); w.Write(l.B.X); w.Write(l.B.Y); w.Write(l.B.Z);
            w.Write(l.Cost); w.Write(l.Payload);
        }
    }

    /// <summary>Reads a chunk file into <paramref name="into"/> (a chunk no world holds any more, whose arrays are reused
    /// where they are large enough), or into a new chunk when it is null. Streaming loads chunk after chunk this way:
    /// once a few chunks are pooled, a load allocates only the small coarse graph and link arrays and the stream objects.</summary>
    public static LayeredNavChunk Load(string path, LayeredNavChunk into)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        return Load(file, into);
    }

    [ThreadStatic] static byte[] readBuffer;

    /// <summary>Reads a chunk written by <see cref="Save(Stream)"/> into <paramref name="into"/> (reusing its arrays; null:
    /// a new chunk) and works out its steps' landing spans. The file is inflated into a buffer kept per thread.</summary>
    public static LayeredNavChunk Load(Stream stream, LayeredNavChunk into)
    {
        var buffer = readBuffer ??= new byte[1 << 20];
        int length = 0;
        using (var zip = new GZipStream(stream, CompressionMode.Decompress, true))
            while (true)
            {
                if (length == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
                int n = zip.Read(buffer, length, buffer.Length - length);
                if (n == 0) break;
                length += n;
            }
        readBuffer = buffer;
        var r = new SpanReader(buffer.AsSpan(0, length));
        if (r.U32() != Magic) throw new InvalidDataException("Not a layered navigation chunk. Rebake it.");
        if (r.I32() != Version) throw new InvalidDataException("Layered navigation chunk of another version. Rebake it.");
        var c = into ?? new LayeredNavChunk();
        int x = r.I32(), z = r.I32(), columns = r.I32();
        float step = r.F32();
        var origin = new Vector2(r.F32(), r.F32());
        int reach = r.I32(), drop = r.I32(), spans = r.I32();
        c.Init(x, z, columns, step, origin, reach, drop);
        c.Layout(r.Bytes(columns * columns));
        if (c.SpanCount != spans) throw new InvalidDataException("Layered navigation chunk: span counts do not add up.");
        c.Allocate(spans);
        short previous = 0;
        for (int i = 0; i < spans; i++) { previous = (short)(previous + r.I16()); c.Height[i] = previous; }
        r.Bytes(spans).CopyTo(c.SpanFlags);
        for (int i = 0; i < spans; i++) c.Steps[i] = r.U16();
        for (int i = 0; i < spans; i++) c.Region[i] = r.U16();
        int coarse = r.I32();
        if (c.CoarseKeys.Length != coarse)
        {
            c.CoarseKeys = new ulong[coarse]; c.CoarseHeight = new short[coarse]; c.CoarseRegion = new ushort[coarse];
            c.CoarseEdgeStart = new int[coarse + 1];
        }
        for (int i = 0; i < coarse; i++) c.CoarseKeys[i] = r.U64();
        for (int i = 0; i < coarse; i++) c.CoarseHeight[i] = r.I16();
        for (int i = 0; i < coarse; i++) c.CoarseRegion[i] = r.U16();
        for (int i = 0; i <= coarse; i++) c.CoarseEdgeStart[i] = r.I32();
        int edges = c.CoarseEdgeStart[coarse];
        if (c.CoarseTo.Length != edges) { c.CoarseTo = new int[edges]; c.CoarseCost = new int[edges]; }
        for (int i = 0; i < edges; i++) c.CoarseTo[i] = r.I32();
        for (int i = 0; i < edges; i++) c.CoarseCost[i] = r.I32();
        int linkCount = r.I32();
        if (c.BakedLinks.Length != linkCount) c.BakedLinks = new NavLink[linkCount];
        for (int i = 0; i < linkCount; i++)
        {
            ref var l = ref c.BakedLinks[i];
            l.Kind = (NavLinkKind)r.U8(); l.OneWay = r.U8() != 0;
            l.A = new Vector3(r.F32(), r.F32(), r.F32());
            l.B = new Vector3(r.F32(), r.F32(), r.F32());
            l.Cost = r.F32(); l.Payload = r.I32();
        }
        c.DeriveTargets();
        return c;
    }

    /// <summary>Little-endian reads over the inflated file.</summary>
    ref struct SpanReader(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> data = data;
        int at;
        ReadOnlySpan<byte> Take(int n)
        {
            if (at + n > data.Length) throw new InvalidDataException("Layered navigation chunk: the file ends early.");
            var s = data.Slice(at, n); at += n; return s;
        }
        public ReadOnlySpan<byte> Bytes(int n) => Take(n);
        public byte U8() => Take(1)[0];
        public short I16() => System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(Take(2));
        public ushort U16() => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int I32() => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public uint U32() => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public ulong U64() => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        public float F32() => System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    }

    /// <summary>Reads a chunk written by <see cref="Save(Stream)"/> and works out its steps' landing spans.</summary>
    public static LayeredNavChunk Load(Stream stream) => Load(stream, null);

    /// <summary>Whether two chunks hold the same data (the coarse graph and links included).</summary>
    /// <summary>
    /// Takes the spans in a box off the walk (an opening the bake saw open that is shut in play, a door's blocker): every
    /// span whose column centre, a little over its floor, lies in the box [<paramref name="min"/>, <paramref name="max"/>]
    /// of the frame <paramref name="toWorld"/> loses its steps, and the chunk's spans stepping onto it lose those steps.
    /// Steps into it from a neighbouring chunk stay (the span is a dead end). For a chunk not added to a
    /// <see cref="ChunkedLayeredNav"/> yet (after <see cref="Load(Stream, LayeredNavChunk)"/>, on the loader's thread);
    /// the coarse graph is left as baked. Allocation-free. Returns the spans cut.
    /// </summary>
    public int Cut(Matrix4x4 toWorld, Vector3 min, Vector3 max)
    {
        if (!Matrix4x4.Invert(toWorld, out var toBox)) return 0;
        float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
        for (int k = 0; k < 8; k++)
        {
            var c = Vector3.Transform(new Vector3((k & 1) != 0 ? max.X : min.X, (k & 2) != 0 ? max.Y : min.Y, (k & 4) != 0 ? max.Z : min.Z), toWorld);
            x0 = MathF.Min(x0, c.X); x1 = MathF.Max(x1, c.X); z0 = MathF.Min(z0, c.Z); z1 = MathF.Max(z1, c.Z);
        }
        int cx0 = Math.Max(0, (int)MathF.Floor((x0 - Min.X) / Step)), cx1 = Math.Min(Width - 1, (int)MathF.Floor((x1 - Min.X) / Step));
        int cz0 = Math.Max(0, (int)MathF.Floor((z0 - Min.Y) / Step)), cz1 = Math.Min(Length - 1, (int)MathF.Floor((z1 - Min.Y) / Step));
        int cut = 0;
        for (int z = cz0; z <= cz1; z++)
            for (int x = cx0; x <= cx1; x++)
                for (int s = First(x, z), e = End(x, z); s < e; s++)
                {
                    var at = Vector3.Transform(new Vector3(Min.X + (x + .5f) * Step, Floor(s) + .1f, Min.Y + (z + .5f) * Step), toBox);
                    if (at.X < min.X || at.X > max.X || at.Y < min.Y || at.Y > max.Y || at.Z < min.Z || at.Z > max.Z) continue;
                    if (Steps[s] == 0) continue;
                    Steps[s] = 0; Targets[s] = 0xFFFFFFFF;
                    cut++;
                    // the neighbours' steps landing on it
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = x + Dx[d], nz = z + Dz[d];
                        if ((uint)nx >= (uint)Width || (uint)nz >= (uint)Length) continue;
                        int back = Opposite(d);
                        for (int n = First(nx, nz), ne = End(nx, nz); n < ne; n++)
                            if (Target(Targets[n], back) == s - First(x, z))
                            {
                                Steps[n] &= (ushort)~(3 << (back * 2));
                                Targets[n] = SetTarget(Targets[n], back, NoTarget);
                            }
                    }
                }
        return cut;
    }

    static int Opposite(int d)
    {
        for (int k = 0; k < 8; k++) if (Dx[k] == -Dx[d] && Dz[k] == -Dz[d]) return k;
        return d;
    }

    public bool SameAs(LayeredNavChunk o)
    {
        if (o.X != X || o.Z != Z || o.Width != Width || o.Step != Step || o.SpanCount != SpanCount || o.ReachCm != ReachCm || o.DropCm != DropCm) return false;
        int n = SpanCount;
        if (!RowStart.AsSpan(0, Length + 1).SequenceEqual(o.RowStart.AsSpan(0, Length + 1)) ||
            !ColumnOffset.AsSpan(0, Width * Length).SequenceEqual(o.ColumnOffset.AsSpan(0, Width * Length)) ||
            !Height.AsSpan(0, n).SequenceEqual(o.Height.AsSpan(0, n)) || !SpanFlags.AsSpan(0, n).SequenceEqual(o.SpanFlags.AsSpan(0, n)) ||
            !Steps.AsSpan(0, n).SequenceEqual(o.Steps.AsSpan(0, n)) || !Region.AsSpan(0, n).SequenceEqual(o.Region.AsSpan(0, n)))
            return false;
        if (!CoarseKeys.AsSpan().SequenceEqual(o.CoarseKeys) || !CoarseHeight.AsSpan().SequenceEqual(o.CoarseHeight) ||
            !CoarseRegion.AsSpan().SequenceEqual(o.CoarseRegion) || !CoarseEdgeStart.AsSpan().SequenceEqual(o.CoarseEdgeStart) ||
            !CoarseTo.AsSpan().SequenceEqual(o.CoarseTo) || !CoarseCost.AsSpan().SequenceEqual(o.CoarseCost)) return false;
        if (BakedLinks.Length != o.BakedLinks.Length) return false;
        for (int i = 0; i < BakedLinks.Length; i++)
        {
            ref var a = ref BakedLinks[i]; ref var b = ref o.BakedLinks[i];
            if (a.Kind != b.Kind || a.OneWay != b.OneWay || a.A != b.A || a.B != b.B || a.Cost != b.Cost || a.Payload != b.Payload) return false;
        }
        return true;
    }

    // ---- set by the builder
    internal void SetBaked(byte[] counts, short[] heights, byte[] flags, ushort[] steps)
    {
        Layout(counts);
        Allocate(SpanCount);
        Array.Copy(heights, Height, SpanCount);
        Array.Copy(flags, SpanFlags, SpanCount);
        Array.Copy(steps, Steps, SpanCount);
        DeriveTargets();
    }
}

/// <summary>
/// A small walkable grid the game makes at run time and plugs into a <see cref="ChunkedLayeredNav"/> by links: a building's
/// interior, a floor per layer of spans. Rent one (<see cref="ChunkedLayeredNav.RentPatch"/>), add its spans
/// (<see cref="AddSpan"/>, any order), add it (<see cref="ChunkedLayeredNav.AddPatch"/>, which joins neighbouring spans whose
/// floors are within a step and whose open directions allow it), then link it to the chunks or other patches by
/// <see cref="ChunkedLayeredNav.AddLink"/> (doors, the lift, the roof hatch). <see cref="ChunkedLayeredNav.RemovePatch"/>
/// returns it to the pool; its arrays are reused, so a patch made again and again allocates nothing once warm.
/// </summary>
public sealed class NavPatch : NavSpanGrid
{
    /// <summary>The id the world gave it (node keys and links name it), 0 while it is not added.</summary>
    public int Id { get; internal set; }
    /// <summary>A lattice span a link joins the patch to: where long routes into or out of it are planned from.</summary>
    internal ulong Anchor = NavKey.None;
    /// <summary>Lowest and highest floor, metres.</summary>
    public float Bottom { get; private set; }
    public float Top { get; private set; }

    long[] order = new long[64];
    int[] pendingIndex = new int[64];
    short[] pendingHeight = new short[64];
    byte[] pendingFlags = new byte[64], pendingOpen = new byte[64];
    byte[] counts = [];
    int[] parent = [];
    int pending;

    internal NavPatch() { }

    /// <summary>Its spans are laid out and joined (<see cref="ChunkedLayeredNav.SealPatch"/>, or the world's
    /// <see cref="ChunkedLayeredNav.AddPatch"/>): no more <see cref="AddSpan"/> until it is rented again.</summary>
    public bool Sealed { get; private set; }

    internal void Reset(int width, int length, Vector2 min, float step)
    {
        if (width <= 0 || length <= 0 || width > 65535 || length > 65535) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width; Length = length; Min = min; Step = step; pending = 0; SpanCount = 0; Id = 0; Anchor = NavKey.None; Sealed = false;
    }

    /// <summary>A floor at column (x, z) at height <paramref name="floor"/> (metres). <paramref name="open"/> has a bit per
    /// direction of <see cref="FlowDirections"/> a body may leave it by (clear the bits across a wall).</summary>
    public void AddSpan(int x, int z, float floor, NavSpanFlags flags, byte open = 0xFF)
    {
        if (Sealed) throw new InvalidOperationException("The patch is sealed.");
        if ((uint)x >= (uint)Width || (uint)z >= (uint)Length) throw new ArgumentOutOfRangeException(nameof(x));
        if (pending == order.Length)
        {
            int n = pending * 2;
            Array.Resize(ref order, n); Array.Resize(ref pendingIndex, n); Array.Resize(ref pendingHeight, n);
            Array.Resize(ref pendingFlags, n); Array.Resize(ref pendingOpen, n);
        }
        short h = (short)MathF.Round(floor * 100);
        pendingHeight[pending] = h; pendingFlags[pending] = (byte)flags; pendingOpen[pending] = open;
        order[pending] = ((long)(z * Width + x) << 17) | (uint)(h + 32768);
        pendingIndex[pending] = pending;
        pending++;
    }

    /// <summary>Lays the spans out and joins them: a walk where floors are within <paramref name="stepCm"/> (within
    /// <paramref name="stairCm"/> where either span is <see cref="NavSpanFlags.Stairs"/>: a flight's columns rise more than a
    /// step each) and both ends' open bits allow it; a diagonal only where both sides are walked to the same span.</summary>
    internal void Seal(int stepCm, int stairCm)
    {
        if (Sealed) return;
        stairCm = Math.Max(stairCm, stepCm);
        Array.Sort(order, pendingIndex, 0, pending);
        int columns = Width * Length;
        if (counts.Length < columns) counts = new byte[columns];
        else Array.Clear(counts, 0, columns);
        for (int i = 0; i < pending; i++)
        {
            int col = (int)(order[i] >> 17);
            if (counts[col] < MaxSpansPerColumn) counts[col]++;
        }
        Layout(counts);
        Allocate(SpanCount);
        ReachCm = stairCm; DropCm = 0;
        // the spans in sorted order, skipping a column's extra ones
        int s = 0, lastCol = -1, inCol = 0;
        var open = parent.Length >= SpanCount ? parent : (parent = new int[Math.Max(SpanCount, 64)]);
        float bottom = float.PositiveInfinity, top = float.NegativeInfinity;
        for (int i = 0; i < pending; i++)
        {
            int col = (int)(order[i] >> 17);
            inCol = col == lastCol ? inCol + 1 : 0; lastCol = col;
            if (inCol >= MaxSpansPerColumn) continue;
            int p = pendingIndex[i];
            Height[s] = pendingHeight[p]; SpanFlags[s] = pendingFlags[p]; open[s] = pendingOpen[p];
            bottom = Math.Min(bottom, Height[s] * .01f); top = Math.Max(top, Height[s] * .01f);
            s++;
        }
        Bottom = s > 0 ? bottom : 0; Top = s > 0 ? top : 0;
        // orthogonal walks first, then diagonals over them
        for (int pass = 0; pass < 2; pass++)
            for (int z = 0; z < Length; z++)
                for (int x = 0; x < Width; x++)
                    for (int a = First(x, z), e = End(x, z); a < e; a++)
                    {
                        if (pass == 0) { Steps[a] = 0; Targets[a] = 0xFFFFFFFF; }
                        for (int d = pass; d < 8; d += 2)
                        {
                            int nx = x + Dx[d], nz = z + Dz[d];
                            if ((uint)nx >= (uint)Width || (uint)nz >= (uint)Length || (open[a] & (1 << d)) == 0) continue;
                            int nf = First(nx, nz), n = End(nx, nz) - nf, t = ResolveWalk(Height[a], Height.AsSpan(nf, n), stairCm);
                            // (a rise over a step only onto or off stairs; else the nearest within a step)
                            if (t >= 0 && Math.Abs(Height[nf + t] - Height[a]) > stepCm && ((SpanFlags[a] | SpanFlags[nf + t]) & (byte)NavSpanFlags.Stairs) == 0)
                                t = ResolveWalk(Height[a], Height.AsSpan(nf, n), stepCm);
                            if (t < 0 || (open[nf + t] & (1 << ((d + 4) & 7))) == 0) continue;
                            if (pass == 1)
                            {
                                // both sides: a -> side -> the same span
                                if (!ViaSide(x, z, a, d, nf + t)) continue;
                            }
                            Steps[a] |= (ushort)((int)NavStep.Walk << (d * 2));
                            Targets[a] = SetTarget(Targets[a], d, t);
                        }
                    }
        LabelRegions(parent.Length >= SpanCount ? parent : (parent = new int[SpanCount]));
        Sealed = true;
    }

    /// <summary>Whether span a (column x, z) walks to <paramref name="target"/> diagonally (direction d) along both sides.</summary>
    internal bool ViaSide(int x, int z, int a, int d, int target)
    {
        int ddx = Dx[d], ddz = Dz[d];
        // side 1: along x then z; side 2: along z then x
        int dX = ddx > 0 ? 0 : 4, dZ = ddz > 0 ? 2 : 6;
        return Leg(x, z, a, dX, dZ, target) && Leg(x, z, a, dZ, dX, target);
    }

    bool Leg(int x, int z, int a, int first, int second, int target)
    {
        if ((NavStep)((Steps[a] >> (first * 2)) & 3) != NavStep.Walk) return false;
        int t = Target(Targets[a], first);
        if (t == NoTarget) return false;
        int sx = x + Dx[first], sz = z + Dz[first], side = First(sx, sz) + t;
        if ((NavStep)((Steps[side] >> (second * 2)) & 3) != NavStep.Walk) return false;
        int t2 = Target(Targets[side], second);
        return t2 != NoTarget && First(sx + Dx[second], sz + Dz[second]) + t2 == target;
    }
}
