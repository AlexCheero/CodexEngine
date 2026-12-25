using System.Diagnostics;
using CodexNetworking.Serialization;

namespace CodexEngine.Tests;

/// <summary>What the bit streams and the default serializer cost for one component; run by name only.</summary>
static class NetSerializerBench
{
    struct Pose { public float X, Y, Z, Qx, Qy, Qz, Qw, Vx, Vy, Vz; public int Tick; public ushort Kind; public byte A, B; }

    [Test]
    public static void BenchNetSerializers()
    {
        const int count = 1000;
        var before = new Pose[count]; var after = new Pose[count]; var bytes = new byte[count * 80];
        for (int i = 0; i < count; i++) { before[i] = new Pose { X = i, Qw = 1, Kind = 3 }; after[i] = before[i]; after[i].X += .5f; after[i].Vz = i; after[i].Tick = i; }
        var blit = BlitSerializer<Pose>.Default; int bits = 0;
        void Delta() { var w = new BitWriter(bytes); for (int i = 0; i < count; i++) blit.WriteDelta(ref w, in before[i], in after[i], null); w.Flush(); bits = w.BitsWritten; }
        void ReadDelta() { var r = new BitReader(bytes); for (int i = 0; i < count; i++) if (!blit.ReadDelta(ref r, in before[i], out var _, null)) throw new TestFailure("read"); }
        void Words() { var w = new BitWriter(bytes); w.WriteBool(true); for (int i = 0; i < count * 12; i++) w.WriteBits((uint)i, 32); }
        void ReadWords() { var r = new BitReader(bytes); r.ReadBool(out _); for (int i = 0; i < count * 12; i++) r.ReadBits(32, out _); }
        void Mixed() { var w = new BitWriter(bytes); for (int i = 0; i < count * 12; i++) w.WriteBits((uint)i, 13); }
        void ReadMixed() { var r = new BitReader(bytes); for (int i = 0; i < count * 12; i++) r.ReadBits(13, out _); }
        void Ranges() { var w = new BitWriter(bytes); for (int i = 0; i < count * 12; i++) w.WriteRange(i & 1023, 0, 1023); }
        foreach (var (name, each, body) in new (string, int, Action)[] { ("WriteDelta, 48 bytes, 3 words changed", count, Delta), ("ReadDelta of it", count, () => { Delta(); ReadDelta(); }),
            ("WriteBits(32)", count * 12, Words), ("ReadBits(32)", count * 12, ReadWords), ("WriteBits(13)", count * 12, Mixed), ("ReadBits(13)", count * 12, ReadMixed), ("WriteRange(0..1023)", count * 12, Ranges) })
        {
            for (int round = 0; round < 4; round++) { for (int i = 0; i < 40; i++) body(); Thread.Sleep(120); }
            double best = double.MaxValue;
            for (int i = 0; i < 600; i++) { long at = Stopwatch.GetTimestamp(); body(); best = Math.Min(best, Stopwatch.GetElapsedTime(at).TotalNanoseconds); }
            Console.WriteLine($"     {name,-42} {best / each,8:F2} ns");
        }
        Console.WriteLine($"     {bits / count} bits a component");
    }
}
