using CodexECS;
using CodexEngine.Saves;

namespace CodexEngine.Tests;

[Saved] public struct SavedPurse : IComponent { public int Coins; public Entity Owner; }
[Saved] public struct SavedPlace : IComponent { public float X, Z; }

/// <summary>Saves: what is written comes back, what is damaged is refused, what a file does not know is left alone.</summary>
static class SaveTests
{
    const uint Magic = 0x54534554;

    sealed class Book : ISaved
    {
        public int Value;
        public string SaveKey => "book";
        public void Save(EcsWorld world, BinaryWriter w) => w.Write(Value);
        public void Load(EcsWorld world, BinaryReader r, int tick) => Value = r.ReadInt32() + tick;
    }

    static readonly SaveCodecs Codecs = new((_, value) => value is not SavedPurse { Coins: < 0 }, typeof(SaveTests).Assembly);

    static byte[] Written(EcsWorld world, int id, Book book)
    {
        var body = new SaveWriter(Codecs);
        body.Record(world, id, Codecs.All, 7);
        body.Mark();
        return SaveFile.Write(world, Codecs, Magic, 3, w => w.Write(42), body, [book]);
    }

    static bool Read(byte[] bytes, out SaveFile file, out SaveRecord record, out int seed, out string why)
    {
        SaveRecord found = null;
        int header = 0;
        bool good = SaveFile.Parse(bytes, Codecs, Magic, 3, r => header = r.ReadInt32(), (_, body) => found = body.Record(), out file, out why);
        record = found; seed = header;
        return good;
    }

    [Test]
    public static void RoundTrip()
    {
        var world = new EcsWorld();
        int id = world.Create(), other = world.Create();
        world.Add(id, new SavedPurse { Coins = 12, Owner = world.GetById(id) });
        world.Add(id, new SavedPlace { X = 1.5f, Z = -2 });
        world.Add(other, new SavedPlace { X = 9 });
        var bytes = Written(world, id, new Book { Value = 5 });
        Check.That(Read(bytes, out var file, out var record, out int seed, out string why), "read: " + why);
        Check.That(seed == 42 && record.Number == 7 && record.Parts.Count == 2 && file.Skipped.Count == 0, "the header and the record");
        file.Apply(world, record, other);
        Check.That(world.Get<SavedPurse>(other).Coins == 12 && world.Get<SavedPurse>(other).Owner.IsNull(), "the purse, its handle cleared");
        Check.That(world.Get<SavedPlace>(other).X == 1.5f && world.Get<SavedPlace>(other).Z == -2, "the place replaced");
        var book = new Book();
        file.LoadServices(world, [book], 100);
        Check.That(book.Value == 105, "the service, with the tick");
    }

    [Test]
    public static void DamageIsRefused()
    {
        var world = new EcsWorld();
        int id = world.Create();
        world.Add(id, new SavedPurse { Coins = 1 });
        var bytes = Written(world, id, new Book());
        for (int at = 0; at < bytes.Length; at += 5)
        {
            var hurt = (byte[])bytes.Clone();
            hurt[at] ^= 0x40;
            Check.That(!Read(hurt, out _, out _, out _, out string why) && why != null, $"byte {at} changed");
        }
        Check.That(!Read(bytes[..^3], out _, out _, out _, out _) && !Read([], out _, out _, out _, out _), "cut short");
    }

    [Test]
    public static void RefusedValuesStay()
    {
        var world = new EcsWorld();
        int from = world.Create(), to = world.Create();
        world.Add(from, new SavedPurse { Coins = -1 });
        world.Add(to, new SavedPurse { Coins = 3 });
        Read(Written(world, from, new Book()), out var file, out var record, out _, out _);
        var refused = new List<string>();
        file.Apply(world, record, to, refused: refused);
        Check.That(world.Get<SavedPurse>(to).Coins == 3 && refused.Count == 1 && refused[0] == nameof(SavedPurse), "left as it was, and named");
    }

    [Test]
    public static void SlotKeepsTheOneBefore()
    {
        string folder = Path.Combine(Path.GetTempPath(), "codex-save-" + Guid.NewGuid().ToString("N")), path = Path.Combine(folder, "a.sav");
        try
        {
            SaveSlot.Write(path, [1]);
            SaveSlot.Write(path, [2]);
            Check.That(File.ReadAllBytes(path)[0] == 2 && File.ReadAllBytes(SaveSlot.BackupOf(path))[0] == 1 && !File.Exists(path + ".new"), "the save and its backup");
            Check.That(SaveSlot.SetAside(path) == SaveSlot.BadOf(path) && !File.Exists(path) && File.Exists(SaveSlot.BadOf(path)), "set aside");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
