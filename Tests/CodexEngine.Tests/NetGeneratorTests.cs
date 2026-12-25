using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using CodexECS;
using CodexNetworking.FixedPoint;
using CodexNetworking.History;
using CodexNetworking.Serialization;
using CodexNetworking.Serialization.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CodexEngine.Tests;

/// <summary>What the serializer generator is fed in its tests (public, as the generated code must reach it).</summary>
public static class NetShapes
{
    public enum Mood : byte { Calm, Angry = 200 }
    public enum Side { Left = -5, Right = 5 }
    public enum Huge : ulong { One = 1, Most = ulong.MaxValue }

    [CodexNetworking.Serialization.Replicated]
    public struct Plain : IComponent
    {
        public bool Flag;
        public byte A; public sbyte B; public short C; public ushort D; public int E; public uint F; public long G; public ulong H;
        public float I; public double J;
        public Mood K; public Side L; public Huge M;
        public char N;
        public Fix64 O;
    }

    public struct OneSignedBit { [NetBits(1)] public int Flag; }
    public struct OneBit { [NetBits(1)] public uint Flag; }

    [CodexNetworking.Serialization.Replicated(ReplicationFlags.Predicted)]
    public struct Packed : IComponent
    {
        [Quantize(-100, 100, 0.01f)] public float X;
        [Quantize(0, 50000, 0.001f)] public double Time;
        [Quantize(-20, 20, 0.01f)] public Fix64 Fixed;
        [NetBits(5)] public byte Five;
        [NetBits(9)] public int Nine;
        [NetBits(60)] public short Capped;
        [NetRange(-7, 900)] public int Ranged;
        [NetRange(0, 200)] public Mood RangedMood;
        [NetSkip] public int Skipped;
        public int Pad;
        public byte Pad2;
        public int Padding;
    }

    public struct Vec { public float X, Y, Z; }
    public struct Mixed { public float Free; [Quantize(0, 1, 0.1f)] public float Coarse; public int Count; }
    public readonly struct Sealed
    {
        public readonly int Id;
        public readonly Vec At;
        [NetSkip] public readonly byte Local;
        public Sealed(int id, Vec at, byte local) { Id = id; At = at; Local = local; }
    }

    [CodexNetworking.Serialization.Replicated]
    public struct Nested : IComponent
    {
        [Quantize(-10, 10, 0.001f)] public Vec Where;
        [Quantize(-1, 1, 0.01f)] public Mixed Mix;
        public Sealed Fixed;
        public FixRandom Random; // (its state is private: raw bytes)
        [NetEntity] public Entity Target;
        public FixVector3 Way;
    }

    [CodexNetworking.Serialization.Replicated]
    public struct Arrays : IComponent
    {
        [Quantize(-1, 1, 0.001f)] public Inline8<float> Curve;
        public Inline4<Vec> Points;
        public Inline4<Inline2<int>> Grid;
        public Buffer8<Entity> Friends;
        public Buffer16<Mixed> Things;
        public int Used;
        [NetCount("Used")] public Inline6<short> Counted;
    }

    [CodexNetworking.Serialization.Replicated]
    public struct Private : IComponent
    {
        public int Seen;
        [NetOwner] public int Ammo;
        [QuantizeForOthers(-50, 50, 1f)] public float Aim;
        public Hand Hand;
        [NetOwner] public Buffer4<int> Bag;
    }

    public struct Hand { [NetOwner] public int Cards; public int Count; }

    public struct Twelve { public int F0, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11; }
    public struct Outer { public Vec B; }
    public readonly struct Frozen { public readonly int A, B; public Frozen(int a, int b) { A = a; B = b; } }

    /// <summary>Field names that run into each other once a path is spelled as one identifier.</summary>
    [CodexNetworking.Serialization.Replicated]
    public struct Names : IComponent
    {
        public Twelve A, A1;
        public Outer X;
        public Vec X_B;
        public Frozen Y, Y1, Y_;
    }

    [CodexNetworking.Serialization.Replicated] public struct Empty : IComponent { }

    /// <summary>More fields than one word has change bits.</summary>
    [CodexNetworking.Serialization.Replicated]
    public struct Many : IComponent { public int F0, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24, F25, F26, F27, F28, F29, F30, F31, F32, F33, F34; }

    public struct NoConstructor : IComponent { public readonly int A; public int B; }
    public struct Hidden : IComponent { int _a; public int B; public Hidden(int a) { _a = a; B = _a; } }
    public struct BadCount : IComponent { [NetCount("Nowhere")] public Inline4<int> Items; }
    public struct CountOnScalar : IComponent { public int N; [NetCount("N")] public int Item; }
    public struct BadRange : IComponent { [Quantize(5, 5, 1)] public Fix64 X; }
    public struct WideRange : IComponent { [Quantize(-1000000, 1000000, 0.0001f)] public Fix64 X; }
}

/// <summary>NetSerializerGenerator: its output is compiled here and its serializers round-trip random values, in full, as deltas and in both forms.</summary>
static class NetGeneratorTests
{
    const double Tick = 1 / 60.0;

    static readonly Type[] Shapes = [typeof(NetShapes.Plain), typeof(NetShapes.Packed), typeof(NetShapes.Nested), typeof(NetShapes.Arrays), typeof(NetShapes.Private), typeof(NetShapes.Names), typeof(NetShapes.Empty), typeof(NetShapes.Many)];

    /// <summary>The generated source, in the default encodings and in the compact ones, compiled once for every test.</summary>
    static readonly Lazy<Assembly> Generated = new(() => Compile("NetGenerated",
        NetSerializerGenerator.Generate(Shapes, new GeneratorOptions { Namespace = "Wide" }),
        NetSerializerGenerator.Generate(Shapes, new GeneratorOptions { Namespace = "Compact", ClassSuffix = "Codec", RegistryClass = "All", VarInts = true, TickSeconds = Tick })));

    static Assembly Compile(string name, params string[] sources)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator).Where(p => Path.GetFileName(p) is var f && (f.StartsWith("System.") || f is "netstandard.dll" or "mscorlib.dll"))
            .Append(typeof(NetShapes).Assembly.Location).Append(typeof(EcsWorld).Assembly.Location).Append(typeof(BitWriter).Assembly.Location)
            .Distinct().Select(p => MetadataReference.CreateFromFile(p));
        var options = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(name, sources.Select(s => CSharpSyntaxTree.ParseText(s, options)), references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Check.That(result.Success, "it compiles: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(3)));
        stream.Position = 0;
        return AssemblyLoadContext.Default.LoadFromStream(stream);
    }

    static INetSerializer<T> Serializer<T>(bool compact) where T : unmanaged =>
        (INetSerializer<T>)Generated.Value.GetType((compact ? "Compact." : "Wide.") + "NetShapes_" + typeof(T).Name + (compact ? "Codec" : "NetSerializer")).GetField("Instance").GetValue(null);

    static T Any<T>(Random random) where T : unmanaged { T v = default; random.NextBytes(MemoryMarshal.AsBytes(new Span<T>(ref v))); return v; }
    static float Real(Random random, float min, float max) => min + random.NextSingle() * (max - min);

    /// <summary>Round-trips random pairs through every form of a shape. <paramref name="same"/> compares what was sent with what came back (the last argument: the others' form).</summary>
    static void RoundTrip<T>(Func<Random, T> make, Func<T, T, T, bool, string> same, int fields, int othersFields = -1) where T : unmanaged
    {
        foreach (bool compact in new[] { false, true })
        {
            var random = new Random(17);
            var serializer = Serializer<T>(compact);
            var forms = serializer as INetSerializerForms<T>;
            Check.That(forms != null == othersFields >= 0, "an others' form only where a field asks for it");
            var buffer = new byte[4096];
            T previous = default;
            for (int i = 0; i < 400; i++)
            {
                T value = make(random);
                for (int form = 0; form < (forms == null ? 4 : 6); form++)
                {
                    // full; delta from zero; delta from the previous value; delta from itself; the others' from zero and from the previous
                    bool others = form >= 4;
                    T sentBaseline = form is 1 or 4 ? default : form == 3 ? value : previous, baseline = sentBaseline;
                    if (form is 2 or 3 or 5)
                    {
                        // The receiver's baseline is what it received, not what was sent.
                        var before = new BitWriter(buffer);
                        if (others) forms.WriteDeltaOthers(ref before, default, sentBaseline, IdentityEntityMap.Instance); else serializer.WriteDelta(ref before, default, sentBaseline, IdentityEntityMap.Instance);
                        var first = new BitReader(buffer.AsSpan(0, before.Flush()));
                        Check.That(others ? forms.ReadDeltaOthers(ref first, default, out baseline, IdentityEntityMap.Instance) : serializer.ReadDelta(ref first, default, out baseline, IdentityEntityMap.Instance), "the baseline reads");
                    }
                    var writer = new BitWriter(buffer);
                    writer.WriteBool(true);
                    if (form == 0) serializer.Write(ref writer, value, IdentityEntityMap.Instance);
                    else if (others) forms.WriteDeltaOthers(ref writer, sentBaseline, value, IdentityEntityMap.Instance);
                    else serializer.WriteDelta(ref writer, sentBaseline, value, IdentityEntityMap.Instance);
                    int bits = writer.BitsWritten;
                    writer.WriteBits(0x2D, 6);
                    int length = writer.Flush();
                    if (form == 3) Check.That(bits == 1 + fields, $"an unchanged {typeof(T).Name} costs one bit a field, not {bits - 1}");
                    var reader = new BitReader(buffer.AsSpan(0, length));
                    reader.ReadBool(out _);
                    T back;
                    bool ok = form == 0 ? serializer.Read(ref reader, out back, IdentityEntityMap.Instance) : others ? forms.ReadDeltaOthers(ref reader, baseline, out back, IdentityEntityMap.Instance) : serializer.ReadDelta(ref reader, baseline, out back, IdentityEntityMap.Instance);
                    Check.That(ok && reader.ReadBits(6, out uint mark) && mark == 0x2D, $"{typeof(T).Name} form {form}: read as far as it was written");
                    string wrong = same(value, back, baseline, others);
                    Check.That(wrong == null, $"{typeof(T).Name}, form {form}, round {i}, compact {compact}: {wrong}");
                    if (bits > 8)
                    {
                        var cut = new BitReader(buffer.AsSpan(0, random.Next(0, (bits - 1) / 8)));
                        cut.ReadBool(out _);
                        Check.That(!(form == 0 ? serializer.Read(ref cut, out _, null) : others ? forms.ReadDeltaOthers(ref cut, baseline, out _, null) : serializer.ReadDelta(ref cut, baseline, out _, null)), "a cut stream fails");
                    }
                }
                if (random.Next(3) != 0) previous = value;
            }
            if (forms != null)
            {
                var writer = new BitWriter(buffer);
                forms.WriteDeltaOthers(ref writer, previous, previous, IdentityEntityMap.Instance);
                Check.That(writer.BitsWritten == othersFields, "the others' form has no bit for an owner's field");
            }
        }
    }

    static bool Bytes<T>(T a, T b) where T : unmanaged => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref b)));

    [Test]
    public static void PlainFieldsComeBackExactly()
    {
        RoundTrip(r =>
        {
            var v = Any<NetShapes.Plain>(r);
            v.Flag = r.Next(2) == 0;
            if (r.Next(2) == 0) v.J = r.Next(0, 1000000) * Tick;
            if (r.Next(2) == 0) { v.E >>= 20; v.C >>= 9; v.D >>= 9; v.F >>= 25; }
            return v;
        }, (a, b, _, _) =>
            a.Flag != b.Flag ? "Flag" : a.A != b.A || a.B != b.B || a.C != b.C || a.D != b.D || a.E != b.E || a.F != b.F || a.G != b.G || a.H != b.H ? "an integer" :
            !Bytes(a.I, b.I) || !Bytes(a.J, b.J) ? "a real" : a.K != b.K || a.L != b.L || a.M != b.M ? "an enum" : a.N != b.N ? "a char" : a.O != b.O ? "a fixed point" : null, 16);
    }

    [Test]
    public static void AttributesSetTheWidthAndThePrecision()
    {
        RoundTrip(r => new NetShapes.Packed
        {
            X = Real(r, -100, 100), Time = r.NextDouble() * 50000, Fixed = Fix64.FromRaw(r.NextInt64(-20L << 16, (20L << 16) + 1)), Five = (byte)r.Next(32), Nine = r.Next(-256, 256), Capped = (short)r.Next(short.MinValue, short.MaxValue),
            Ranged = r.Next(-7, 901), RangedMood = (NetShapes.Mood)r.Next(201), Skipped = r.Next(), Pad = r.Next(), Pad2 = 3, Padding = r.Next(),
        }, (a, b, _, _) =>
            Math.Abs(a.X - b.X) > 0.00501 ? "X" : Math.Abs(a.Time - b.Time) > 0.000501 ? "Time" : Math.Abs((a.Fixed - b.Fixed).ToDouble()) > 0.01 ? "Fixed" : a.Five != b.Five || a.Nine != b.Nine || a.Capped != b.Capped ? "bits" :
            a.Ranged != b.Ranged || a.RangedMood != b.RangedMood ? "a range" : a.Padding != b.Padding ? "Padding" : b.Skipped != 0 || b.Pad != 0 || b.Pad2 != 0 ? "a skipped field travelled" : null, 9);
        var writer = new BitWriter(new byte[100]);
        Serializer<NetShapes.Packed>(false).Write(ref writer, default, null);
        int expected = Quantize.BitsForPrecision(-100, 100, 0.01f) + Quantize.BitsForPrecision(0, 50000, 0.001f) + Quantize.FixedBits(-20, 20, 7) + 5 + 9 + 16 + 10 + 8 + 32;
        Check.That(writer.BitsWritten == expected, $"{writer.BitsWritten} bits, {expected} expected");
        // Compact: small numbers and whole tick times take a fraction of their size; a far step of a quantized value costs no more than it did.
        var small = new NetShapes.Plain { E = 3, F = 9, J = 1234 * Tick };
        int Size(bool compact) { var w = new BitWriter(new byte[200]); Serializer<NetShapes.Plain>(compact).WriteDelta(ref w, default, small, null); return w.BitsWritten; }
        Check.That(Size(false) == 16 + 32 + 32 + 64 && Size(true) < 16 + 5 + 5 + 30, $"{Size(false)} bits plain, {Size(true)} compact");
    }

    [Test]
    public static void NestedStructsGoFieldByField()
    {
        RoundTrip(r => new NetShapes.Nested
        {
            Where = new() { X = Real(r, -10, 10), Y = Real(r, -10, 10), Z = Real(r, -10, 10) }, Mix = new() { Free = Real(r, -1, 1), Coarse = Real(r, 0, 1), Count = r.Next() },
            Fixed = new(r.Next(), new() { X = r.NextSingle(), Y = 2, Z = -3 }, 9), Random = new FixRandom((ulong)r.Next()), Target = new Entity(r.Next()), Way = new(r.Next(100), 2, r.Next(100)),
        }, (a, b, _, _) =>
            Math.Max(Math.Abs(a.Where.X - b.Where.X), Math.Max(Math.Abs(a.Where.Y - b.Where.Y), Math.Abs(a.Where.Z - b.Where.Z))) > 0.000502 ? "Where, by the outer field's attribute" : Math.Abs(a.Mix.Free - b.Mix.Free) > 0.00501 ? "Mix.Free" :
            Math.Abs(a.Mix.Coarse - b.Mix.Coarse) > 0.0501 ? "Mix.Coarse, by its own" : a.Mix.Count != b.Mix.Count ? "Mix.Count" : a.Fixed.Id != b.Fixed.Id || !Bytes(a.Fixed.At, b.Fixed.At) || b.Fixed.Local != 0 ? "the read-only struct" :
            !Bytes(a.Random, b.Random) ? "the random state" : a.Target.Val != b.Target.Val ? "the entity" : a.Way != b.Way ? "the vector" : null, 6);
    }

    [Test]
    public static void ArraysGoElementByElement()
    {
        RoundTrip(r =>
        {
            var v = new NetShapes.Arrays { Used = r.Next(-2, 9) };
            for (int i = 0; i < 8; i++) v.Curve[i] = r.Next(3) == 0 ? 0 : Real(r, -1, 1);
            for (int i = 0; i < 4; i++) { v.Points[i] = Any<NetShapes.Vec>(r); v.Grid[i][1] = r.Next(2); }
            for (int i = r.Next(9); i > 0; i--) v.Friends.Add(new Entity(r.Next(1, 100)));
            for (int i = r.Next(17); i > 0; i--) v.Things.Add(new() { Free = r.NextSingle(), Coarse = r.NextSingle(), Count = r.Next(3) });
            for (int i = 0; i < 6; i++) v.Counted[i] = (short)r.Next();
            return v;
        }, (a, b, _, _) =>
        {
            for (int i = 0; i < 8; i++) if (Math.Abs(a.Curve[i] - b.Curve[i]) > 0.000501) return $"Curve[{i}]";
            if (!Bytes(a.Points, b.Points) || !Bytes(a.Grid, b.Grid)) return "Points or Grid";
            if (a.Friends.Count != b.Friends.Count || a.Things.Count != b.Things.Count || a.Used != b.Used) return "a count";
            for (int i = 0; i < a.Friends.Count; i++) if (a.Friends.Items[i].Val != b.Friends.Items[i].Val) return $"Friends[{i}]";
            for (int i = 0; i < a.Things.Count; i++) if (a.Things.Items[i].Count != b.Things.Items[i].Count || !Bytes(a.Things.Items[i].Free, b.Things.Items[i].Free) || Math.Abs(a.Things.Items[i].Coarse - b.Things.Items[i].Coarse) > 0.0501) return $"Things[{i}]";
            for (int i = 0; i < Math.Min(a.Used, 6); i++) if (a.Counted[i] != b.Counted[i]) return $"Counted[{i}] of {a.Used}";
            return null;
        }, 7);
        // One element changed: its bit, not the array.
        var before = new NetShapes.Arrays();
        var after = before;
        after.Points[2].Y = 1;
        var writer = new BitWriter(new byte[500]);
        Serializer<NetShapes.Arrays>(false).WriteDelta(ref writer, before, after, null);
        Check.That(writer.BitsWritten == 7 + 4 + 96, $"one point of four: {writer.BitsWritten} bits");
    }

    [Test]
    public static void OwnersAndOthersGetTheirOwnForms()
    {
        RoundTrip(r =>
        {
            var v = new NetShapes.Private { Seen = r.Next(), Ammo = r.Next(), Aim = Real(r, -50, 50), Hand = new() { Cards = r.Next(), Count = r.Next(9) } };
            for (int i = r.Next(5); i > 0; i--) v.Bag.Add(r.Next());
            return v;
        }, (a, b, baseline, others) =>
        {
            if (a.Seen != b.Seen || a.Hand.Count != b.Hand.Count) return "what all may see";
            if (others) return b.Ammo != baseline.Ammo || b.Hand.Cards != baseline.Hand.Cards || !Bytes(b.Bag, baseline.Bag) || b.Ammo != 0 ? "the owner's leaked" : Math.Abs(a.Aim - b.Aim) > 0.501 ? "Aim" : Bytes(a.Aim, b.Aim) && a.Aim != MathF.Round(a.Aim) && Math.Abs(a.Aim) > 1 ? "Aim is exact" : null;
            if (a.Ammo != b.Ammo || a.Hand.Cards != b.Hand.Cards || a.Bag.Count != b.Bag.Count || !Bytes(a.Aim, b.Aim)) return "the owner's";
            for (int i = 0; i < a.Bag.Count; i++) if (a.Bag.Items[i] != b.Bag.Items[i]) return "Bag";
            return null;
        }, 5, 3);
    }

    [Test]
    public static void FieldNamesDoNotCollideInTheGeneratedCode()
    {
        RoundTrip(r => { var v = Any<NetShapes.Names>(r); return v; }, (a, b, _, _) => Bytes(a, b) ? null : "differs", 7);
        RoundTrip(_ => default(NetShapes.Empty), (_, _, _, _) => null, 0);
    }

    [Test]
    public static void TheRegistryClassInstallsEverySerializer()
    {
        var saved = NetSerializer<NetShapes.Packed>.Instance;
        try
        {
            Generated.Value.GetType("Compact.All").GetMethod("RegisterAll").Invoke(null, null);
            Check.That(NetSerializer<NetShapes.Packed>.Instance == Serializer<NetShapes.Packed>(true) && NetSerializer<NetShapes.Names>.Instance == Serializer<NetShapes.Names>(true), "installed");
        }
        finally { NetSerializer<NetShapes.Packed>.Instance = saved; }
        var found = NetSerializerGenerator.FindReplicated(typeof(NetShapes).Assembly);
        Check.That(Shapes.All(found.Contains) && !found.Contains(typeof(NetShapes.Vec)) && found.SequenceEqual(found.OrderBy(t => t.FullName, StringComparer.Ordinal)), "found by their attribute, in name order");
        Check.That(NetSerializerGenerator.Generate(Shapes) == NetSerializerGenerator.Generate(Shapes) && NetSerializerGenerator.Generate([]).Contains("RegisterAll"), "the same input gives the same source");
    }

    [Test]
    public static void WhatCannotBeGeneratedIsSaidByName()
    {
        static string Error(Type type) { try { NetSerializerGenerator.Generate([type]); return ""; } catch (InvalidOperationException e) { return e.Message; } }
        Check.That(Error(typeof(string)).Contains("not a struct") && Error(typeof(NetShapes.Mood)).Contains("not a struct"), "classes and enums");
        Check.That(Error(typeof(NetShapes.NoConstructor)).Contains("NoConstructor") && Error(typeof(NetShapes.Hidden)).Contains("_a is not public"), "read-only fields without a constructor; private ones");
        Check.That(Error(typeof(NetShapes.BadCount)).Contains("NetCount") && Error(typeof(NetShapes.CountOnScalar)).Contains("NetCount"), "a count that names nothing, or is on no array");
        Check.That(Error(typeof(NetShapes.BadRange)).Contains("max must exceed min") && Error(typeof(NetShapes.WideRange)).Contains("too wide"), "impossible ranges");
        Check.That(Error(typeof(NetShapes.OneSignedBit)).Contains("value.Flag") && Error(typeof(NetShapes.OneBit)) == "", "one bit of a signed number is only 0 and -1");
        Check.That(NetSerializerGenerator.CSharpName(typeof(Dictionary<int, Buffer8<NetShapes.Vec>>)) == "global::System.Collections.Generic.Dictionary<int, global::CodexNetworking.Serialization.Buffer8<global::CodexEngine.Tests.NetShapes.Vec>>"
            && NetSerializerGenerator.CSharpName(typeof(double*)) == "double*", "names in full");
    }

    /// <summary>A mark on the wrong type is an error at registration, not a silent omission.</summary>
    [Test]
    public static void WrongSimulationStateIsRefused()
    {
        static string Error(string name, string body)
        {
            var assembly = Compile(name, "using CodexECS; using CodexNetworking.History; public class Thing {} " + body);
            try { new SimulationRegistry().RegisterFromAttributes(assembly); return ""; }
            catch (InvalidOperationException e) { return e.Message; }
        }
        Check.That(Error("NetWrongA", "[SimulationState] public struct Loose { public int X; }").Contains("does not implement IComponent"), "not a component");
        Check.That(Error("NetWrongB", "[SimulationState] public struct Holds : IComponent { public Thing X; }").Contains("holds references"), "not unmanaged");
        Check.That(Error("NetWrongC", "[SimulationState] public struct Fine : IComponent { public int X; } public struct Unmarked : IComponent { public Thing X; }") == "", "a good one is taken, an unmarked one left");
    }

    /// <summary>codex-netgen on this very assembly: what it writes compiles and is found current, and a change is noticed.</summary>
    [Test]
    public static void TheCommandWritesAndChecksAFile() => RenderingTextureTests.InFolder(folder =>
    {
        string dll = typeof(NetShapes).Assembly.Location, file = Path.Combine(folder, "made", "Net.cs");
        (int Code, string Said) Run(params string[] args) { var to = new StringWriter(); int code = CodexEngine.Tools.NetSerializerCommand.Run(args, to); return (code, to.ToString()); }
        Check.That(Run(dll, file, "--check").Code == 1 && !File.Exists(file), "nothing is there yet, and a check writes nothing");
        string[] options = ["--namespace", "FromTool", "--class", "All", "--suffix", "Wire", "--tick-seconds", "0.05", "--var-ints"];
        var (code, said) = Run([dll, file, .. options]);
        Check.That(code == 0 && said.Contains("wrote"), "written: " + said);
        string source = File.ReadAllText(file);
        Check.That(source == NetSerializerGenerator.Generate(NetSerializerGenerator.FindReplicated(typeof(NetShapes).Assembly), new GeneratorOptions { Namespace = "FromTool", RegistryClass = "All", ClassSuffix = "Wire", TickSeconds = .05, VarInts = true }).ReplaceLineEndings("\n"),
            "read from a copy of the assembly it is what the generator gives for the one that runs");
        Check.That(Compile("NetFromTool", source).GetType("FromTool.All") != null, "and it compiles");
        File.WriteAllText(file, source.ReplaceLineEndings("\r\n"));
        Check.That(Run([dll, file, "--check", .. options]).Code == 0, "other line ends are no difference");
        Check.That(Run(dll, file, "--check").Code == 1, "other options are");
        Check.That(Run([dll, file, "--empty", .. options]).Code == 0 && Compile("NetEmpty", File.ReadAllText(file)).GetType("FromTool.All").GetMethod("RegisterAll") != null, "an empty one, to build again after a change");
        foreach (string[] wrong in new string[][] { [], [dll], [dll, file, "--what"], [dll, file, "--namespace"], [dll, file, "--tick-seconds", "none"], [file, dll], [Path.Combine(folder, "none.dll"), file], [file, Path.Combine(folder, "x.cs")] })
            Check.That(Run(wrong) is (2, var why) && why.Length > 5, string.Join(" ", wrong.Select(Path.GetFileName)));
    });

    /// <summary>A change in any one of 35 fields comes back, and costs a bit for each field and the value.</summary>
    [Test]
    public static void ChangeBitsBeyondOneWord()
    {
        var serializer = Serializer<NetShapes.Many>(false);
        for (int field = 0; field < 35; field++)
        {
            NetShapes.Many before = default, after = default; before.F3 = 9; after.F3 = 9;
            MemoryMarshal.Cast<NetShapes.Many, int>(new Span<NetShapes.Many>(ref after))[field] = -77 - field;
            var bytes = new byte[400]; var w = new BitWriter(bytes);
            serializer.WriteDelta(ref w, before, after, null); w.Flush();
            var r = new BitReader(bytes);
            Check.That(w.BitsWritten == 35 + 32 && r.ReadBits(32, out uint low) && r.ReadBits(3, out uint high) && (low | (ulong)high << 32) == 1UL << field, $"field {field}: its bit alone, the first field's first");
            var back = new BitReader(bytes);
            Check.That(serializer.ReadDelta(ref back, before, out var got, null) && MemoryMarshal.AsBytes(new Span<NetShapes.Many>(ref got)).SequenceEqual(MemoryMarshal.AsBytes(new Span<NetShapes.Many>(ref after))), $"field {field} comes back");
            var cut = new BitReader(bytes.AsSpan(0, 4));
            Check.That(!serializer.ReadDelta(ref cut, before, out _, null), "cut off between the words");
        }
    }

    /// <summary>What a delta of generated serializers costs, a few bytes changed. Run by name only.</summary>
    [Test]
    public static void BenchGeneratedDelta()
    {
        Bench<NetShapes.Plain>(); Bench<NetShapes.Names>(); Bench<NetShapes.Nested>();
        static void Bench<T>() where T : unmanaged
        {
            const int count = 1000;
            var random = new Random(4);
            var serializer = Serializer<T>(false);
            var before = new T[count]; var after = new T[count]; var bytes = new byte[count * 400];
            for (int i = 0; i < count; i++)
            {
                after[i] = before[i];
                for (int k = 0; k < 2; k++) { int at = random.Next(System.Runtime.CompilerServices.Unsafe.SizeOf<T>() / 4) * 4; MemoryMarshal.AsBytes(new Span<T>(ref after[i]))[at] = 1; }
            }
            int bits = 0;
            void Write() { var w = new BitWriter(bytes); for (int i = 0; i < count; i++) serializer.WriteDelta(ref w, in before[i], in after[i], IdentityEntityMap.Instance); w.Flush(); bits = w.BitsWritten; }
            void Read() { var r = new BitReader(bytes); for (int i = 0; i < count; i++) if (!serializer.ReadDelta(ref r, in before[i], out _, IdentityEntityMap.Instance)) throw new TestFailure("read"); }
            Write();
            string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.AsSpan(0, (bits + 7) / 8)))[..12];
            foreach (var (name, body) in new (string, Action)[] { ("WriteDelta", Write), ("ReadDelta", Read) })
            {
                for (int round = 0; round < 4; round++) { for (int i = 0; i < 40; i++) body(); Thread.Sleep(120); }
                double best = double.MaxValue;
                for (int i = 0; i < 1000; i++) { long at = System.Diagnostics.Stopwatch.GetTimestamp(); body(); best = Math.Min(best, System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalNanoseconds); }
                Console.WriteLine($"     {name} of {typeof(T).Name}, {bits / count} bits, digest {digest} {best / count,8:F2} ns");
            }
        }
    }
}
