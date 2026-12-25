using System.Buffers.Binary;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>What the tests load through the reflective reader.</summary>
public class ContentThing
{
    public int Count { get; set; }
    public string Name;
    public List<int> Numbers { get; } = new();
    [ContentSerializer] private Vector2 hidden;
    [ContentSerializerIgnore] public int Ignored = 7;
    public Vector2 Hidden => hidden;
    public int Computed => Count * 2;
}

public class ContentPart : ContentThing
{
    [ContentSerializer(SharedResource = true)] public ContentThing Shared;
    public BlendFunction Function;
    public float? Maybe;
}

/// <summary>The content pipeline's files, written here byte by byte and read by the framework.</summary>
static class FrameworkContentTests
{
    /// <summary>An .xnb: its readers, its objects.</summary>
    sealed class Xnb
    {
        readonly List<string> readers = new();
        readonly MemoryStream body = new();
        public readonly BinaryWriter Out;
        public int Shared, Version = 5;
        public char Platform = 'w';

        public Xnb(params string[] readers) { this.readers.AddRange(readers.Select(Name)); Out = new BinaryWriter(body); }

        public static string Name(string reader) => reader.StartsWith("Microsoft.") ? reader : "Microsoft.Xna.Framework.Content." + reader;

        /// <summary>What stands before an object: which reader reads it, from 1; 0 is null.</summary>
        public Xnb Object(int reader) { Out.Write7BitEncodedInt(reader); return this; }
        public Xnb Write(params object[] values)
        {
            foreach (object value in values)
                switch (value)
                {
                    case int v: Out.Write(v); break;
                    case float v: Out.Write(v); break;
                    case byte v: Out.Write(v); break;
                    case bool v: Out.Write(v); break;
                    case string v: Out.Write(v); break;
                    default: throw new ArgumentException($"{value}");
                }
            return this;
        }

        public byte[] Plain()
        {
            Out.Flush();
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write7BitEncodedInt(readers.Count);
            foreach (string r in readers) { w.Write(r); w.Write(0); }
            w.Write7BitEncodedInt(Shared);
            w.Write(body.ToArray());
            return stream.ToArray();
        }

        public byte[] File()
        {
            byte[] plain = Plain();
            return [(byte)'X', (byte)'N', (byte)'B', (byte)Platform, (byte)Version, 0, .. BitConverter.GetBytes(plain.Length + 10), .. plain];
        }

        public byte[] Packed(Func<byte[], byte[]> pack)
        {
            byte[] plain = Plain(), packed = pack(plain);
            return [(byte)'X', (byte)'N', (byte)'B', (byte)Platform, (byte)Version, 0x80, .. BitConverter.GetBytes(packed.Length + 14), .. BitConverter.GetBytes(plain.Length), .. packed];
        }
    }

    sealed class Memory() : ContentManager(new GameServiceContainer(), "root")
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public int Opened;
        protected override Stream OpenStream(string assetName)
        {
            Opened++;
            byte[] data = Files.TryGetValue(assetName, out var file) ? file : throw new ContentLoadException("no " + assetName);
            return new MemoryStream(data, 0, data.Length, true, true);
        }
    }

    static T Load<T>(Xnb file)
    {
        using var content = new Memory { Files = { ["it"] = file.File() } };
        return content.Load<T>("it");
    }

    static Exception Thrown(Action call)
    {
        try { call(); return null; }
        catch (TargetInvocationException e) { return e.InnerException; }
        catch (Exception e) { return e; }
    }

    static byte[] Bytes(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();
        write(new BinaryWriter(stream));
        return stream.ToArray();
    }

    static void One<T>(string reader, T value, Action<BinaryWriter> write)
    {
        var file = new Xnb(reader).Object(1);
        file.Out.Write(Bytes(write));
        T got = Load<T>(file);
        Check.That(got.Equals(value), $"{reader}: {got}, not {value}");
    }

    [Test]
    public static void SingleValues()
    {
        One("BooleanReader", true, w => w.Write(true));
        One("ByteReader", (byte)200, w => w.Write((byte)200));
        One("SByteReader", (sbyte)-5, w => w.Write((sbyte)-5));
        One("Int16Reader", (short)-300, w => w.Write((short)-300));
        One("UInt16Reader", (ushort)60000, w => w.Write((ushort)60000));
        One("Int32Reader", -70000, w => w.Write(-70000));
        One("UInt32Reader", 4000000000u, w => w.Write(4000000000u));
        One("Int64Reader", -5000000000L, w => w.Write(-5000000000L));
        One("UInt64Reader", ulong.MaxValue, w => w.Write(ulong.MaxValue));
        One("SingleReader", 1.5f, w => w.Write(1.5f));
        One("DoubleReader", 2.25, w => w.Write(2.25));
        One("DecimalReader", 12.34m, w => w.Write(12.34m));
        One("CharReader", 'ß', w => w.Write('ß'));
        One("StringReader", "words — and more", w => w.Write("words — and more"));
        One("TimeSpanReader", TimeSpan.FromSeconds(90), w => w.Write(TimeSpan.FromSeconds(90).Ticks));
        var at = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        One("DateTimeReader", at, w => w.Write((ulong)at.Ticks | (ulong)at.Kind << 62));
    }

    [Test]
    public static void MathematicalValues()
    {
        Action<BinaryWriter> Floats(params float[] f) => w => { foreach (float x in f) w.Write(x); };
        Action<BinaryWriter> Whole(params int[] f) => w => { foreach (int x in f) w.Write(x); };
        One("Vector2Reader", new Vector2(1, 2), Floats(1, 2));
        One("Vector3Reader", new Vector3(1, 2, 3), Floats(1, 2, 3));
        One("Vector4Reader", new Vector4(1, 2, 3, 4), Floats(1, 2, 3, 4));
        One("QuaternionReader", new Quaternion(1, 2, 3, 4), Floats(1, 2, 3, 4));
        One("PlaneReader", new Plane(1, 2, 3, 4), Floats(1, 2, 3, 4));
        One("RayReader", new Ray(new(1, 2, 3), new(4, 5, 6)), Floats(1, 2, 3, 4, 5, 6));
        One("BoundingBoxReader", new BoundingBox(new(1, 2, 3), new(4, 5, 6)), Floats(1, 2, 3, 4, 5, 6));
        One("BoundingSphereReader", new BoundingSphere(new(1, 2, 3), 4), Floats(1, 2, 3, 4));
        var m = Matrix.CreateLookAt(Vector3.One, Vector3.Zero, Vector3.Up) * Matrix.CreatePerspectiveFieldOfView(1, 1, 1, 9);
        float[] parts = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        One("MatrixReader", m, Floats(parts));
        One("BoundingFrustumReader", new BoundingFrustum(m), Floats(parts));
        One("PointReader", new Point(1, -2), Whole(1, -2));
        One("RectangleReader", new Rectangle(1, 2, 3, 4), Whole(1, 2, 3, 4));
        One("ColorReader", new Color(1, 2, 3, 4), w => w.Write([1, 2, 3, 4]));
        var curve = Load<Curve>(new Xnb("CurveReader").Object(1).Write((int)CurveLoopType.Cycle, (int)CurveLoopType.Linear, 2, 1f, 2f, 3f, 4f, (int)CurveContinuity.Step, 5f, 6f, 7f, 8f, 0));
        Check.That(curve.PreLoop == CurveLoopType.Cycle && curve.PostLoop == CurveLoopType.Linear && curve.Keys[0] == new CurveKey(1, 2, 3, 4, CurveContinuity.Step) && curve.Keys[1] == new CurveKey(5, 6, 7, 8), "a curve");
        var layout = Load<VertexDeclaration>(new Xnb("VertexDeclarationReader").Object(1).Write(24, 1, 4, (int)VertexElementFormat.Vector3, (int)VertexElementUsage.Normal, 2));
        Check.That(layout.VertexStride == 24 && layout.GetVertexElements().Single() == new VertexElement(4, VertexElementFormat.Vector3, VertexElementUsage.Normal, 2), "a vertex layout");
    }

    const string Mscorlib = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    const string Xna = "Microsoft.Xna.Framework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";

    [Test]
    public static void ListsArraysAndDictionaries()
    {
        // The names as XNA's own pipeline writes them, with its assemblies' versions and keys.
        string ints = $"Microsoft.Xna.Framework.Content.ListReader`1[[System.Int32, {Mscorlib}]], {Xna}";
        Check.That(Load<List<int>>(new Xnb(ints, "Int32Reader").Object(1).Write(3, 7, 8, 9)).SequenceEqual([7, 8, 9]), "a list of numbers");
        string words = $"ArrayReader`1[[System.String, {Mscorlib}]]";
        Check.That(Load<string[]>(new Xnb(words, "StringReader").Object(1).Write(3, (byte)2, "a", (byte)0, (byte)2, "c")).SequenceEqual(["a", null, "c"]), "an array of words, one of them null");
        string points = $"Microsoft.Xna.Framework.Content.ArrayReader`1[[Microsoft.Xna.Framework.Vector2, {Xna}]]";
        Check.That(Load<Vector2[]>(new Xnb(points, "Vector2Reader").Object(1).Write(2, 1f, 2f, 3f, 4f)).SequenceEqual([new(1, 2), new(3, 4)]), "an array of values");
        string lists = $"ListReader`1[[System.String, {Mscorlib}]]";
        Check.That(Load<List<string>>(new Xnb(lists, "StringReader").Object(1).Write(2, (byte)2, "x", (byte)0)).SequenceEqual(["x", null]), "a list of words");
        string map = $"DictionaryReader`2[[System.String, {Mscorlib}],[System.Int32, {Mscorlib}]]";
        var read = Load<Dictionary<string, int>>(new Xnb(map, "StringReader", "Int32Reader").Object(1).Write(2, (byte)2, "one", 1, (byte)2, "two", 2));
        Check.That(read.Count == 2 && read["one"] == 1 && read["two"] == 2, "a dictionary");
        string back = $"DictionaryReader`2[[System.Int32, {Mscorlib}],[System.String, {Mscorlib}]]";
        Check.That(Load<Dictionary<int, string>>(new Xnb(back, "StringReader", "Int32Reader").Object(1).Write(1, 5, (byte)2, "five"))[5] == "five", "one the other way");
        string blend = $"Microsoft.Xna.Framework.Content.EnumReader`1[[Microsoft.Xna.Framework.Graphics.BlendFunction, {Xna.Replace("Framework,", "Framework.Graphics,")}]]";
        Check.That(Load<BlendFunction>(new Xnb(blend, "Int32Reader").Object(1).Write((int)BlendFunction.Max)) == BlendFunction.Max, "one of an enumeration");
        Check.That(Load<string>(new Xnb().Object(0)) == null, "null");
    }

    static Xnb Things()
    {
        string own = typeof(ContentThing).Assembly.GetName().Name;
        return new Xnb($"ReflectiveReader`1[[CodexEngine.Tests.ContentThing, {own}]]", $"ReflectiveReader`1[[CodexEngine.Tests.ContentPart, {own}]]", "Int32Reader", "StringReader", "Vector2Reader",
            $"ListReader`1[[System.Int32, {Mscorlib}]]", $"EnumReader`1[[Microsoft.Xna.Framework.Graphics.BlendFunction, {Xna}]]", $"NullableReader`1[[System.Single, {Mscorlib}]]", "SingleReader");
    }

    /// <summary>A thing's fields: values bare, what a class holds behind its reader's number.</summary>
    static Xnb Thing(Xnb to, int count, string name, params int[] numbers)
    {
        to.Write(count).Object(6).Write(numbers.Length);
        foreach (int n in numbers) to.Write(n);
        return to.Object(4).Write(name).Write((float)count, 1f);
    }

    [Test]
    public static void AClassIsReadByItsMembers()
    {
        var thing = Load<ContentThing>(Thing(Things().Object(1), 5, "five", 1, 2, 3));
        Check.That(thing.Count == 5 && thing.Name == "five" && thing.Hidden == new Vector2(5, 1) && thing.Ignored == 7, "its properties, fields, one private that is marked, and none it is told to leave");
        Check.That(thing.Numbers.SequenceEqual([1, 2, 3]), $"a list that can only be got is filled: {thing.Numbers.Count}");
    }

    [Test]
    public static void SharedResourcesAreFilledInAfterwards()
    {
        var file = Things();
        file.Shared = 1;
        Thing(file.Object(2), 1, "part", 4);
        file.Object(1).Write((int)BlendFunction.Subtract).Write(true, 2.5f);
        Thing(file.Object(1), 2, "shared");
        var part = Load<ContentPart>(file);
        Check.That(part is { Count: 1, Name: "part", Function: BlendFunction.Subtract, Maybe: 2.5f }, "its base's members and its own");
        Check.That(part.Shared is { Count: 2, Name: "shared" }, "and the shared one");
        file = Things();
        file.Shared = 1;
        Thing(file.Object(2), 1, "part");
        file.Object(1).Write(0).Write(false).Object(4).Write("a word");
        Check.That(Thrown(() => Load<ContentPart>(file)) is ContentLoadException, "one of another type is refused");
    }

    [Test]
    public static void AssetsAreKeptSharedAndLetGo()
    {
        var content = new Memory();
        content.Files["dir/a"] = new Xnb("StringReader").Object(1).Write("text").File();
        content.Files["dir/reference"] = new Xnb("ExternalReferenceReader").Object(1).Write("../dir/a").File();
        content.Files["none"] = new Xnb("ExternalReferenceReader").Object(1).Write("").File();
        content.Files["declaration"] = new Xnb("VertexDeclarationReader").Object(1).Write(4, 1, 0, (int)VertexElementFormat.Single, 0, 0).File();
        string first = content.Load<string>("dir/a");
        Check.That(first == "text" && ReferenceEquals(content.Load<string>("dir\\A"), first) && content.Opened == 1, "read once, whatever the slashes and case");
        Check.That(ReferenceEquals(content.Load<object>("dir/reference"), first) && content.Opened == 2, "a reference finds the same one");
        Check.That(content.Load<object>("none") == null, "a reference to nothing");
        Check.That(Thrown(() => content.Load<List<int>>("dir/a")) is ContentLoadException, "asked for as another type");
        Check.That(Thrown(() => content.RootDirectory = "other") is InvalidOperationException && content.RootDirectory == "root", "the root stays while assets are loaded");
        var declaration = content.Load<VertexDeclaration>("declaration");
        Check.That(declaration.Name == "declaration", "a graphics resource gets its asset's name");
        content.Unload();
        Check.That(declaration.IsDisposed, "unloading disposes");
        content.RootDirectory = "other";
        Check.That(content.Load<string>("dir/a") == "text" && content.Opened == 5, "and reads again");
        content.Dispose();
        Check.That(Thrown(() => content.Load<string>("dir/a")) is ObjectDisposedException, "a disposed one loads nothing");
        Check.That(Thrown(() => new ContentManager(null)) is ArgumentNullException && Thrown(() => new ContentManager(new GameServiceContainer(), null)) is ArgumentNullException && Thrown(() => new Memory().Load<string>("")) is ArgumentNullException && Thrown(() => new Memory().RootDirectory = null) is ArgumentNullException, "null is refused");
    }

    [Test]
    public static void BrokenFilesAreRefused()
    {
        Exception Of(byte[] file)
        {
            using var content = new Memory { Files = { ["it"] = file } };
            return Thrown(() => content.Load<string>("it"));
        }
        Xnb Word() => new Xnb("StringReader").Object(1).Write("text");
        Check.That(Of(Word().File()) == null, "a good one");
        var old = Word(); old.Version = 4;
        Check.That(Of(old.File()) == null, "version 4");
        old.Version = 3;
        Check.That(Of(old.File()) is ContentLoadException, "version 3");
        var strange = Word(); strange.Platform = '?';
        Check.That(Of(strange.File()) is ContentLoadException, "a platform nobody knows");
        Check.That(Of([1, 2, 3, 4, 5]) is ContentLoadException, "no such file at all");
        Check.That(Of(new Xnb("NoSuchReader").Object(1).File()) is ContentLoadException { Message: var m } && m.Contains("NoSuchReader"), "a reader nobody has, by its name");
        Check.That(Of(new Xnb("StringReader").Object(5).File()) is ContentLoadException, "a reader's number past the last");
        Check.That(Thrown(() => new Memory().Load<string>("missing")) is ContentLoadException { InnerException: not null }, "a missing one");
    }

    [Test]
    public static void FilesAreFoundUnderTheRoot()
    {
        Headless.Ready();
        string dir = Path.Combine(Path.GetTempPath(), "codex-content-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "sub", "word.xnb"), new Xnb("StringReader").Object(1).Write("from disk").File());
            using var content = new ContentManager(new GameServiceContainer(), dir);
            Check.That(content.Load<string>("sub\\word") == "from disk", "by either slash");
            Check.That(Thrown(() => content.Load<string>("sub/other")) is ContentLoadException && Thrown(() => content.Load<string>("nowhere/word")) is ContentLoadException, "and none where there is none");
            using (var stream = TitleContainer.OpenStream(Path.Combine(dir, "sub", "word.xnb"))) Check.That(stream.ReadByte() == 'X', "an absolute path");
            Check.That(Thrown(() => TitleContainer.OpenStream("")) is ArgumentNullException && Thrown(() => TitleContainer.OpenStream("no/such/file")) is IOException, "refused");
            using (var stream = TitleContainer.OpenStream("CodexEngine.Tests.dll")) Check.That(stream.ReadByte() == 'M', "a relative one starts at the program");
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------------------------------------------------------------- compression
    /// <summary>
    /// A small LZX compressor for the tests: random literals, matches and repeated offsets, in blocks of all three kinds, each
    /// with a random complete set of codes up to 16 bits long. What it says and what it wrote are kept side by side.
    /// </summary>
    sealed class Lzx(int seed)
    {
        readonly Random random = new(seed);
        readonly List<byte> frame = new(), packed = new(), plain = new();
        uint word;
        int bits;
        byte[] mainLengths = new byte[512], lengthLengths = new byte[249];
        readonly int[] recent = [1, 1, 1];
        static readonly int[] extra = [.. Enumerable.Range(0, 32).Select(i => i < 4 ? 0 : i / 2 - 1)];
        static readonly int[] first = Bases();

        static int[] Bases() { var b = new int[32]; for (int i = 1; i < 32; i++) b[i] = b[i - 1] + (1 << extra[i - 1]); return b; }

        void Bits(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                word = word << 1 | (uint)(value >> i & 1);
                if (++bits == 16) { frame.Add((byte)word); frame.Add((byte)(word >> 8)); word = 0; bits = 0; }
            }
        }

        void Align(bool always) { if (bits > 0 || always) Bits(0, 16 - bits); }

        /// <summary>A frame's end: its length before it, the frame's own size too when it is not the usual one.</summary>
        void EndFrame(int size)
        {
            Align(false);
            if (size != 0x8000) packed.AddRange([0xFF, (byte)(size >> 8), (byte)size]);
            packed.AddRange([(byte)(frame.Count >> 8), (byte)frame.Count]);
            packed.AddRange(frame);
            frame.Clear();
        }

        /// <summary>The lengths of a random complete code for the symbols asked, no longer than <paramref name="most"/>.</summary>
        byte[] Code(IEnumerable<int> used, int symbols, int most)
        {
            var set = used.ToHashSet();
            for (int i = 0; set.Count < 2; i++) set.Add(i);
            var leaves = new List<int> { 0 };
            while (leaves.Count < set.Count)
            {
                int at = random.Next(leaves.Count);
                if (random.Next(3) > 0) at = leaves.IndexOf(leaves.Min());
                if (leaves[at] == most) continue;
                leaves[at]++; leaves.Add(leaves[at]);
            }
            var lengths = new byte[symbols];
            int next = 0;
            foreach (int s in set) lengths[s] = (byte)leaves[next++];
            return lengths;
        }

        static int[] Codes(byte[] lengths)
        {
            var codes = new int[lengths.Length];
            int code = 0;
            for (int length = 1; length <= 16; length++, code <<= 1)
                for (int s = 0; s < lengths.Length; s++) if (lengths[s] == length) codes[s] = code++;
            return codes;
        }

        void Lengths(byte[] before, byte[] now, int from, int to)
        {
            // All twenty symbols have a code: twelve of four bits, eight of five.
            byte[] pre = [.. Enumerable.Range(0, 20).Select(i => (byte)(i < 12 ? 4 : 5))];
            var codes = Codes(pre);
            foreach (byte l in pre) Bits(l, 4);
            void Symbol(int s) => Bits(codes[s], pre[s]);
            for (int x = from; x < to;)
            {
                int run = 1;
                while (x + run < to && now[x + run] == now[x]) run++;
                if (now[x] == 0 && run >= 20) { run = Math.Min(run, 51); Symbol(18); Bits(run - 20, 5); }
                else if (now[x] == 0 && run >= 4) { run = Math.Min(run, 19); Symbol(17); Bits(run - 4, 4); }
                else if (run >= 4) { run = Math.Min(run, 5); Symbol(19); Bits(run - 4, 1); Symbol((before[x] - now[x] + 17) % 17); }
                else { run = 1; Symbol((before[x] - now[x] + 17) % 17); }
                x += run;
            }
        }

        void Header(int kind, int size) { Bits(kind, 3); Bits(size >> 8, 16); Bits(size & 255, 8); }

        void Raw(int size, bool last, int total)
        {
            Header(3, size);
            Align(true);
            foreach (int r in recent) for (int i = 0; i < 4; i++) frame.Add((byte)(r >> 8 * i));
            for (int i = 0; i < size; i++)
            {
                byte b = (byte)random.Next(256);
                frame.Add(b); plain.Add(b);
                if (plain.Count % 0x8000 == 0 && plain.Count < total) EndFrame(0x8000);
            }
            if (size % 2 == 1 && !last) frame.Add(0);
        }

        void Block(int kind, int size, int total)
        {
            // What it says first, for the codes to be made of what is used.
            var steps = new List<(int Main, int Length, int Footer, int Bits)>();
            int start = plain.Count, letters = random.Next(1, 256);
            while (plain.Count - start < size)
            {
                int left = Math.Min(size - (plain.Count - start), 0x8000 - plain.Count % 0x8000), reach = Math.Min(plain.Count, 65536 - 3);
                if (left < 2 || reach < 1 || random.Next(3) == 0) { byte b = (byte)random.Next(letters); steps.Add((b, -1, 0, 0)); plain.Add(b); continue; }
                int length = Math.Min(left, random.Next(4) == 0 ? random.Next(2, 258) : random.Next(2, 12)), slot = random.Next(5), offset;
                if (slot < 3 && recent[slot] <= reach) { offset = recent[slot]; recent[slot] = recent[0]; recent[0] = offset; }
                else
                {
                    offset = random.Next(3) == 0 ? random.Next(1, Math.Min(reach, 8) + 1) : random.Next(1, reach + 1);
                    slot = Array.FindLastIndex(first, f => f <= offset + 2);
                    (recent[2], recent[1], recent[0]) = (recent[1], recent[0], offset);
                }
                steps.Add((256 + slot * 8 + Math.Min(length - 2, 7), length >= 9 ? length - 9 : -1, slot < 3 ? 0 : offset + 2 - first[slot], slot < 3 ? 0 : extra[slot]));
                for (int i = 0; i < length; i++) plain.Add(plain[^offset]);
            }
            byte[] main = Code(steps.Select(s => s.Main), 512, 16), lengths = Code(steps.Where(s => s.Length >= 0).Select(s => s.Length), 249, 16), aligned = Code(Enumerable.Range(0, 8), 8, 7);
            int[] mainCodes = Codes(main), lengthCodes = Codes(lengths), alignedCodes = Codes(aligned);

            Header(kind, size);
            if (kind == 2) foreach (byte l in aligned) Bits(l, 3);
            Lengths(mainLengths, main, 0, 256); Lengths(mainLengths, main, 256, 512); Lengths(lengthLengths, lengths, 0, 249);
            (mainLengths, lengthLengths) = (main, lengths);
            int at = start;
            foreach (var step in steps)
            {
                Bits(mainCodes[step.Main], main[step.Main]);
                if (step.Length >= 0) Bits(lengthCodes[step.Length], lengths[step.Length]);
                if (kind == 2 && step.Bits >= 3) { Bits(step.Footer >> 3, step.Bits - 3); Bits(alignedCodes[step.Footer & 7], aligned[step.Footer & 7]); }
                else Bits(step.Footer, step.Bits);
                at += step.Main < 256 ? 1 : (step.Main & 7) + 2 + Math.Max(0, step.Length);
                if (at % 0x8000 == 0 && at < total) EndFrame(0x8000);
            }
        }

        /// <summary>The size of the program whose calls it says were made absolute; 0: none.</summary>
        public int Program;

        public (byte[] Plain, byte[] Packed) Make(int total, params int[] kinds)
        {
            Bits(Program != 0 ? 1 : 0, 1);
            if (Program != 0) { Bits(Program >> 16, 16); Bits(Program & 0xffff, 16); }
            for (int i = 0; plain.Count < total; i++)
            {
                int left = total - plain.Count, size = Math.Min(left, random.Next(1, 30000)), kind = kinds[i % kinds.Length];
                // (the byte after an odd raw block must stand in the same frame)
                if (kind == 3 && size % 2 == 1 && size > 1 && size < left) size--;
                if (kind == 3 && size % 2 == 1 && size < left) kind = 1;
                if (kind == 3) Raw(size, size == left, total); else Block(kind, size, total);
            }
            EndFrame(total % 0x8000 == 0 ? 0x8000 : total % 0x8000);
            return (plain.ToArray(), packed.ToArray());
        }
    }

    /// <summary>Frames unpacked by the framework's decoder, as its content manager does it.</summary>
    static byte[] Unpack(byte[] packed, int size)
    {
        var type = typeof(ContentManager).Assembly.GetType("Microsoft.Xna.Framework.Content.LzxDecoder", true);
        object decoder = Activator.CreateInstance(type, 16);
        var decompress = type.GetMethod("Decompress").CreateDelegate<Func<Stream, int, Stream, int, int>>(decoder);
        var to = new MemoryStream();
        for (int at = 0; at < packed.Length;)
        {
            int length = 0x8000;
            if (packed[at] == 0xFF) { length = packed[at + 1] << 8 | packed[at + 2]; at += 3; }
            int block = packed[at] << 8 | packed[at + 1];
            var from = new MemoryStream(packed) { Position = at + 2 };
            Check.That(decompress(from, block, to, length) == 0, $"the frame at {at} is read");
            at += 2 + block;
        }
        Check.That(to.Length == size, "all of it");
        return to.ToArray();
    }

    [Test]
    public static void CompressedBlocksOfEachKindUnpack()
    {
        foreach (var (name, kinds) in new (string, int[])[] { ("verbatim", [1]), ("aligned", [2]), ("raw", [3]), ("mixed", [1, 3, 2, 2, 1, 3]) })
            for (int seed = 0; seed < 6; seed++)
            {
                int total = seed switch { 0 => 1, 1 => 100, 2 => 0x8000, 3 => 0x8000 * 3, _ => 90000 + seed * 1111 };
                var (plain, packed) = new Lzx(120 + seed).Make(total, kinds);
                var got = Unpack(packed, total);
                int wrong = Enumerable.Range(0, total).FirstOrDefault(i => got[i] != plain[i], -1);
                Check.That(wrong < 0, $"{name}, seed {seed}: byte {wrong} of {total}");
            }
    }

    /// <summary>A file with x86 code in it: the calls' targets come back relative.</summary>
    [Test]
    public static void CallsOfPackedProgramsAreMadeRelative()
    {
        foreach (int kind in new[] { 1, 2, 3 })
            for (int seed = 0; seed < 4; seed++)
            {
                int total = seed == 0 ? 9 : 80000 + seed * 5000, program = seed == 3 ? int.MaxValue : 0x40000000, calls = 0;
                var (plain, packed) = new Lzx(220 + seed) { Program = program }.Make(total, kind);
                for (int frame = 0; frame < total; frame += 0x8000)
                    for (int at = frame, end = Math.Min(total, frame + 0x8000) - 10; at < end; at++)
                    {
                        if (plain[at] != 0xE8) continue;
                        long to = BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(at + 1));
                        if (to >= -at && to < program) { BinaryPrimitives.WriteInt32LittleEndian(plain.AsSpan(at + 1), (int)(to < 0 ? to + program : to - at)); calls++; }
                        at += 4;
                    }
                Check.That(seed == 0 || kind != 3 || calls > 20, $"{calls} calls");
                Check.That(Unpack(packed, total).AsSpan().SequenceEqual(plain), $"kind {kind}, seed {seed}");
            }
    }

    [Test]
    public static void ADamagedFileIsRefusedByName()
    {
        // Frames whose first block is of a kind there is not.
        byte[] Pack(byte[] plain) { byte[] block = new byte[40]; block[1] = 0x70; return [0xFF, (byte)(plain.Length >> 8), (byte)plain.Length, 0, 40, .. block]; }
        using var content = new Memory { Files = { ["bad"] = new Xnb("StringReader").Object(1).Write("a word").Packed(Pack) } };
        Check.That(Thrown(() => content.Load<string>("bad")) is ContentLoadException e && e.Message.Contains("bad failed: its data is damaged"), "it says which, and that it is not the way in that failed");
    }

    [Test]
    public static void ACompressedFileLoads()
    {
        // Raw blocks only, around the bytes of a real file.
        static byte[] Pack(byte[] plain)
        {
            var frames = new List<byte>();
            for (int at = 0; at < plain.Length; at += 0x8000)
            {
                int size = Math.Min(0x8000, plain.Length - at);
                // One block over all the frames: only the first has its header, whose 28 bits are padded to 32.
                byte[] head = [];
                if (at == 0)
                {
                    uint bits = 3u << 28 | (uint)plain.Length << 4;
                    head = [(byte)(bits >> 16), (byte)(bits >> 24), (byte)bits, (byte)(bits >> 8), 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
                }
                if (size != 0x8000) frames.AddRange([0xFF, (byte)(size >> 8), (byte)size]);
                int block = head.Length + size;
                frames.AddRange([(byte)(block >> 8), (byte)block, .. head, .. plain.AsSpan(at, size)]);
            }
            return [.. frames];
        }
        string words = string.Concat(Enumerable.Range(0, 20000).Select(i => i + " "));
        using var content = new Memory();
        content.Files["long"] = new Xnb("StringReader").Object(1).Write(words).Packed(Pack);
        content.Files["short"] = new Xnb("StringReader").Object(1).Write("few").Packed(Pack);
        Check.That(content.Load<string>("long") == words && content.Load<string>("short") == "few", "four frames, and a part of one");
        content.Files["broken"] = new Xnb("StringReader").Object(1).Write("few").Packed(p => [0xFF, 0, (byte)p.Length, 0, 4, 0, 0, 0, 0]);
        Check.That(Thrown(() => content.Load<string>("broken")) is ContentLoadException, "one that does not unpack is refused");
    }
}
