using CodexECS;
using CodexEngine.Lighting;
using CodexEngine.Numbers;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using CodexEngine.Saves;
using Foundry.Content;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>What is kept beside entities and in files: view tables, flashes, watched folders, baked light, save records, warmed methods.</summary>
static class RuntimeEntityTests
{
    [Test]
    public static void ATableFollowsItsEntities()
    {
        var world = new EcsWorld();
        var released = new List<string>();
        using var table = new EntityTable<string>(released.Add);
        var expected = new Dictionary<int, string>();
        var random = new Random(1);
        var alive = new List<int>();
        int made = 0;
        for (int i = 0; i < 4000; i++)
        {
            int what = random.Next(6);
            if (what <= 1 || alive.Count == 0) alive.Add(world.Create());
            else if (what == 2)
            {
                int at = random.Next(alive.Count), id = alive[at];
                world.Delete(id); alive.RemoveAt(at); world.Sync();
            }
            else if (what == 3) { int id = alive[random.Next(alive.Count)]; table.Remove(id); expected.Remove(id); }
            else { int id = alive[random.Next(alive.Count)]; string v = "view " + made++; table.Set(world, id, v); expected[id] = v; }
            foreach (int gone in expected.Keys.Where(id => !alive.Contains(id)).ToArray()) expected.Remove(gone);
            if (i % 50 != 0) continue;
            foreach (int id in alive) Check.That(table.Get(world, id) == expected.GetValueOrDefault(id), "each entity has what was made for it, and one in an old one's place nothing");
            table.Sweep(world);
            Check.That(table.Count == expected.Count && released.Count == made - expected.Count, $"what is gone is released once ({table.Count}, {expected.Count})");
        }
        Check.That(table.Get(world, 0) == null && table.Get(world, -1) == null && table.Get(world, 1 << 20) == null && table.Peek(1 << 20) == null, "no entity, nothing");
        table.Dispose();
        Check.That(table.Count == 0 && released.Count == made && released.Distinct().Count() == made, "all once");
    }

    [Test]
    public static void FlashesFadeAndGo()
    {
        var world = new EcsWorld(); var clock = new LightClock(); world.SetService(clock);
        var light = LocalLight.Point(default, N.Vector3.One, 5);
        int lamp = world.Spawn(light), whole = world.SpawnFlash(light, 1, .5f, false), fading = world.SpawnFlash(light, 1, 1, true), even = world.SpawnFlash(light, 1, 2, 1f);
        world.Sync();
        var system = new LightFlashSystem(world);
        foreach (float t in new[] { 1f, 1.25f, 1.49f })
        {
            Check.That(world.Get<LightFlash>(whole).Strength(t) == 1, "whole until its end");
            Check.Near(world.Get<LightFlash>(fading).Strength(t), (2 - t) * (2 - t), 1e-6f, "by the square"); Check.Near(world.Get<LightFlash>(even).Strength(t), 1 - (t - 1) / 2, 1e-6f, "evenly");
        }
        Check.Near(new LightFlash { Duration = 2, Fade = 3 }.Strength(1), .125f, 1e-6f, "by another power");
        Check.That(new LightFlash { Start = 1, Duration = 1 }.Strength(.9f) == 0 && new LightFlash { Start = 1, Duration = 1 }.Strength(2) == 0 && new LightFlash().Strength(0) == 0, "nothing beside its time, or without one");
        foreach (var (now, left) in new[] { (1f, 4), (1.4f, 4), (1.5f, 3), (2f, 2), (2.9f, 2), (3f, 1), (99f, 1) })
        {
            clock.Now = now; system.Tick(world); world.Sync();
            Check.That(new[] { lamp, whole, fading, even }.Count(id => world.IsIdValid(id)) == left, $"at {now} there are {left}");
        }
        Check.That(world.IsIdValid(lamp), "a lamp stays");
        // (a clock set back, as by another level: what is of the future goes)
        int stray = world.SpawnFlash(light, 50, 1, false); world.Sync();
        clock.Now = 3; system.Tick(world); world.Sync();
        Check.That(!world.IsIdValid(stray), "one of another time goes");
        var rows = world.Filter().With<LightFlash>().Build().Rows<LightFlash>();
        int a = world.SpawnFlash(light, 5, 1, false), b = world.SpawnFlash(light, 5, 3, false); world.Sync();
        LightFlashSystem.Sweep(world, rows, 7); world.Sync();
        Check.That(!world.IsIdValid(a) && world.IsIdValid(b), "the same without a pipeline");
        var spot = LocalLight.Spot(default, new(0, -3, 0), N.Vector3.One, 5, 60, 30);
        Check.That(spot.Direction == new N.Vector3(0, -1, 0) && spot.Traits == LightTraits.Spot && spot.ShadowChannel < 0, "a spot's axis is a unit");
    }

    [Test]
    public static void ChangedFilesAreToldOnceAndWhole()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "models"));
            using var watch = new FolderWatch([folder, Path.Combine(folder, "none")], 60);
            var changed = new List<string>();
            Check.That(!watch.Poll(changed), "at first nothing");
            string file = Path.Combine(folder, "models", "a.mdl");
            for (int i = 0; i < 5; i++) File.AppendAllText(file, "part");
            void Until(Func<bool> done, Action poll) { for (int i = 0; i < 300 && !done(); i++) { poll(); Thread.Sleep(5); } }
            Until(() => changed.Contains(file), () => watch.Poll(changed));
            Check.That(changed.Count(c => c == file) == 1, "a file written five times is told once");
            changed.Clear();
            File.Move(file, file + "2");
            Until(() => changed.Count >= 2, () => watch.Poll(changed));
            Check.That(changed.Contains(file) && changed.Contains(file + "2"), "a new name: both");
            using var content = new AssetWatch(folder);
            var world = new EcsWorld(); world.SetService(content);
            var told = new List<string>(); content.AssetChanged += told.Add;
            var system = new AssetWatchSystem(world);
            File.WriteAllText(file, "x");
            Until(() => told.Count > 0, () => system.Tick(world));
            Check.That(told.Contains("models/a.mdl"), "as components name it");
            new AssetWatchSystem(new EcsWorld()).Tick(world);
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- files
    [Test]
    public static void BakedLightComesBackAndDamageIsRefused()
    {
        var random = new Random(2);
        uint[] Colours(int n) => Enumerable.Range(0, n).Select(_ => (uint)random.NextInt64(1L << 32)).ToArray();
        var mesh = new Geometry([0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 0, 1, 0, 0, 1, 0, 0, 1], [1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1], [0, 0, 1, 0, 0, 1], Colours(3), [0, 1, 2], []);
        var light = new BakedSceneLight(mesh, Colours(3), new(1, 2, 3), .5f, 2, 3, 4, Colours(2 * 3 * 4 * 6));
        string path = Path.GetTempFileName();
        byte[] hash = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        try
        {
            light.Write(path, hash);
            var back = BakedSceneLight.Read(path);
            Check.That(back.SurfaceLight.AsSpan().SequenceEqual(light.SurfaceLight) && back.ProbeLight.AsSpan().SequenceEqual(light.ProbeLight) && back.Mesh.Positions.AsSpan().SequenceEqual(mesh.Positions) && back.Mesh.Colors.AsSpan().SequenceEqual(mesh.Colors), "its light");
            Check.That(back.Origin == light.Origin && back.Step == .5f && (back.Width, back.Height, back.Depth) == (2, 3, 4), "its grid");
            var bytes = File.ReadAllBytes(path);
            bool Matches(byte[] file, byte[] of) => BakedSceneLight.Matches(new BinaryReader(new MemoryStream(file)), of);
            Check.That(Matches(bytes, hash) && !Matches(bytes, new byte[32]) && !Matches(bytes[..^1], hash) && !Matches(bytes[..20], hash) && !Matches([], hash), "whose it is");
            int grid = bytes.Length - 2 * 3 * 4 * 24 - 12;
            void Refused(byte[] file, string what)
            {
                File.WriteAllBytes(path, file);
                try { BakedSceneLight.Read(path); } catch (Exception e) when (e is InvalidDataException or EndOfStreamException or OverflowException) { return; }
                throw new TestFailure(what);
            }
            for (int cut = 0; cut < bytes.Length; cut += 37) Refused(bytes[..cut], $"cut at {cut}");
            byte[] With(int at, int value) { var copy = (byte[])bytes.Clone(); BitConverter.TryWriteBytes(copy.AsSpan(at), value); return copy; }
            Refused(With(grid, 1), "one wide"); Refused(With(grid, 3), "wider than its lights"); Refused(With(grid, int.MaxValue), "far wider"); Refused(With(grid - 4, 0), "no step"); Refused(With(0, 0), "another file");
        }
        finally { File.Delete(path); }
    }

    static readonly SaveCodecs Codecs = new((_, _) => true, typeof(RuntimeEntityTests).Assembly);

    [Test]
    public static void SaveRecordsAreMadeOfEntitiesAndOfValues()
    {
        var world = new EcsWorld();
        int id = world.Create(), bare = world.Create();
        world.Add(id, new SavedPurse { Coins = 3 }); world.Add(id, new SavedPlace { X = 1 });
        var writer = new SaveWriter(Codecs);
        writer.Out.Write(5);
        writer.Record(world, id, Codecs.All, 1, new SavedPlace { X = 8, Z = 9 });   // its place told, not taken
        writer.Mark();
        writer.Record(world, bare, Codecs.All, 2, new SavedPurse { Coins = 4 });
        writer.BeginRecord(2, 3); writer.Component(new SavedPlace { X = 6 }); writer.Component(new SavedPurse { Coins = 7 });
        writer.Mark();
        var parts = writer.PartHashes();
        var bytes = writer.Bytes.ToArray();
        Check.That(parts.Length == 2 && parts[0] == Hashing.Bytes(bytes.AsSpan(0, (int)writer.Marks[0])) && parts[1] == Hashing.Bytes(bytes.AsSpan((int)writer.Marks[0])) && writer.Hash == Hashing.Bytes(bytes), "a hash for each part");
        var all = SaveFile.Write(world, Codecs, 77, 1, null, writer, []);
        var records = new List<SaveRecord>(); int plain = 0;
        Check.That(SaveFile.Parse(all, Codecs, 77, 1, null, (_, r) => { plain = r.In.ReadInt32(); for (int i = 0; i < 3; i++) records.Add(r.Record()); }, out var file, out string why), "read: " + why);
        Check.That(plain == 5 && records.Select(r => r.Number).SequenceEqual(new uint[] { 1, 2, 3 }) && records.Select(r => r.Parts.Count).SequenceEqual(new[] { 2, 1, 2 }), "three records and a number");
        Check.That(file.Find<SavedPlace>(records[0], out var place) && place is { X: 8, Z: 9 } && file.Find<SavedPurse>(records[0], out var purse) && purse.Coins == 3, "the value told goes before the entity's own");
        Check.That(!file.Find<SavedPlace>(records[1], out _) && file.Find<SavedPurse>(records[1], out purse) && purse.Coins == 4, "one the entity has not"); Check.That(file.Find<SavedPlace>(records[2], out place) && place.X == 6, "of values alone");
        // What does not fit is refused with its reason, its hashes being right.
        void Refused(Action<SaveFile, SaveReader> body, string what) => Check.That(!SaveFile.Parse(all, Codecs, 77, 1, null, body, out _, out string reason) && !string.IsNullOrEmpty(reason), what);
        Refused((_, r) => r.In.ReadInt32(), "a body half read"); Refused((_, r) => { r.In.ReadInt32(); for (int i = 0; i < 4; i++) r.Record(); }, "one record too many");
        Refused((_, r) => r.In.BaseStream.Position = 1 << 20, "out of the file");
        Check.That(!SaveFile.Parse(all, Codecs, 78, 1, null, (_, _) => { }, out _, out why) && !SaveFile.Parse(all, Codecs, 77, 2, null, (_, _) => { }, out _, out why) && why.Contains("version"), "another game's, or another version's");
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, all);
            int kinds = 0;
            Check.That(SaveFile.Peek(path, 77, 1, r => kinds = r.ReadInt32()) && kinds == Codecs.All.Length && !SaveFile.Peek(path, 78, 1, _ => { }) && !SaveFile.Peek(path + "x", 77, 1, _ => { }) && !SaveFile.Peek(path, 77, 1, r => { r.ReadBytes(1 << 20); r.ReadInt32(); }), "its header alone");
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void MethodsAreWarmed()
    {
        var found = JitWarmup.WithReferences(typeof(RuntimeEntityTests).Assembly, "CodexECS", "CodexEngine.Runtime");
        Check.That(found.Length >= 3 && found.Contains(typeof(EcsWorld).Assembly) && found.Contains(typeof(JitWarmup).Assembly) && !found.Contains(typeof(object).Assembly), "an assembly and its own kind's");
        // (a small assembly: the tests' runner has a few seconds, not a minute)
        var small = typeof(CodexEngine.EditorApi.IEditor).Assembly;
        int count = JitWarmup.Prepare([small]);
        Check.That(count > 5 && JitWarmup.Prepare([small]) == count, $"{count} are prepared");
        int told = 0, calls = 0; using var done = new ManualResetEventSlim();
        JitWarmup.Start([small], (n, _) => { told = n; Interlocked.Increment(ref calls); done.Set(); });
        Check.That(done.Wait(5000) && told == count, "the same on a thread of its own");
        JitWarmup.Start([small], (_, _) => Interlocked.Increment(ref calls));
        Check.That(calls == 1, "once");
    }
}
