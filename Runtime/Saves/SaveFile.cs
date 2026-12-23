using System.Runtime.InteropServices;
using System.Text;
using CodexECS;
using CodexEngine.Numbers;

namespace CodexEngine.Saves;

/// <summary>What a game's body writer is given: the records of the entities it saves, and the plain numbers between them.</summary>
public sealed class SaveWriter
{
    readonly SaveCodecs codecs;
    readonly MemoryStream stream = new();
    /// <summary>For the counts and keys between the records.</summary>
    public readonly BinaryWriter Out;
    /// <summary>Where the parts end, in bytes (<see cref="Mark"/>): their hashes tell which part of two saves differs.</summary>
    public readonly List<long> Marks = new();

    public SaveWriter(SaveCodecs codecs) { this.codecs = codecs; Out = new BinaryWriter(stream); }

    public ReadOnlySpan<byte> Bytes { get { Out.Flush(); return stream.GetBuffer().AsSpan(0, (int)stream.Length); } }
    public ulong Hash => Hashing.Bytes(Bytes);

    /// <summary>Ends a part (the players, the vehicles...).</summary>
    public void Mark() { Out.Flush(); Marks.Add(stream.Position); }

    /// <summary>Each marked part's hash.</summary>
    public ulong[] PartHashes()
    {
        var hashes = new ulong[Marks.Count];
        int from = 0;
        for (int i = 0; i < hashes.Length; i++) { hashes[i] = Hashing.Bytes(Bytes[from..(int)Marks[i]]); from = (int)Marks[i]; }
        return hashes;
    }

    /// <summary>A record: a number of the game's (a stable id; 0 none), how many components, each as its codec's index and bytes.</summary>
    public void Record(EcsWorld world, int id, ReadOnlySpan<SaveCodec> which, uint number = 0)
    {
        Out.Write(number);
        int n = 0;
        foreach (var c in which) if (c.Has(world, id)) n++;
        Out.Write(n);
        foreach (var c in which) if (c.Has(world, id)) { Out.Write((short)c.Index); c.Write(world, id, Out); }
    }

    /// <summary>The same with <paramref name="last"/> as its component of that type, whether the entity has one or not (last of all).</summary>
    public void Record<T>(EcsWorld world, int id, ReadOnlySpan<SaveCodec> which, uint number, in T last) where T : unmanaged
    {
        var own = codecs.Of<T>();
        Out.Write(number);
        int n = 1;
        foreach (var c in which) if (c != own && c.Has(world, id)) n++;
        Out.Write(n);
        foreach (var c in which) if (c != own && c.Has(world, id)) { Out.Write((short)c.Index); c.Write(world, id, Out); }
        Component(in last);
    }

    /// <summary>Begins a record made of values, not of an entity: <paramref name="components"/> calls of <see cref="Component{T}"/> follow.</summary>
    public void BeginRecord(int components, uint number = 0) { Out.Write(number); Out.Write(components); }

    public void Component<T>(in T value) where T : unmanaged
    {
        Out.Write((short)codecs.Of<T>().Index);
        SaveBytes.WriteRaw(Out, value);
    }
}

/// <summary>A record as the file holds it: its number and each component's kind (by the file's table) and where its bytes are.</summary>
public sealed class SaveRecord
{
    public uint Number;
    public readonly List<(int Kind, int At)> Parts = new();
}

/// <summary>What a game's body reader is given: the records in the order they were written. Throws <see cref="InvalidDataException"/>
/// on bytes that make no sense, as the reader may on what it knows to be wrong: <see cref="SaveFile.Parse"/> turns it into the reason.</summary>
public sealed class SaveReader
{
    readonly SaveFile file;
    readonly int end;
    public readonly BinaryReader In;

    internal SaveReader(SaveFile file, BinaryReader reader, int end) { this.file = file; In = reader; this.end = end; }

    public SaveRecord Record()
    {
        var record = new SaveRecord { Number = In.ReadUInt32() };
        int kinds = file.Table.Length, n = In.ReadInt32();
        if (n < 0 || n > kinds) throw new InvalidDataException($"a record of {n} components");
        for (int i = 0; i < n; i++)
        {
            int k = In.ReadInt16();
            if ((uint)k >= (uint)kinds) throw new InvalidDataException($"component kind {k} of {kinds}");
            int at = (int)In.BaseStream.Position;
            if (at + (long)file.Sizes[k] > end) throw new InvalidDataException("a component runs past the body");
            In.BaseStream.Position = at + file.Sizes[k];
            record.Parts.Add((k, at));
        }
        return record;
    }

    /// <summary>A count of records, checked for sense.</summary>
    public int Count() { int n = In.ReadInt32(); if (n < 0 || n > 1 << 20) throw new InvalidDataException($"a count of {n}"); return n; }

    /// <summary>Whether the file's component of this type can be read here (its type exists with the same size) and the record has it.</summary>
    public bool Has(SaveRecord record, SaveCodec codec)
    {
        foreach (var (k, _) in record.Parts) if (file.Table[k] == codec) return true;
        return false;
    }
}

/// <summary>
/// A save file, written whole (<see cref="Write"/>) and read whole and checked before anything of it is applied
/// (<see cref="Parse"/>): a damaged one leaves the world as it was. In order: magic, version, the game's header, the table of
/// components (name, size), the body's length and hash, the body (<see cref="SaveWriter"/>), the services (key, length, hash,
/// bytes), and the hash of all of it. What is saved, the header, and what a version means are the game's. For rare moments: it
/// allocates freely.
/// </summary>
public sealed class SaveFile
{
    public byte[] All { get; private set; }
    /// <summary>The body's hash (the components', not the services').</summary>
    public ulong Hash { get; private set; }
    /// <summary>The file's component kinds; null where the type has gone or has another size now.</summary>
    public SaveCodec[] Table { get; private set; }
    public int[] Sizes { get; private set; }
    /// <summary>The names of the kinds not read (<see cref="Table"/> null).</summary>
    public readonly List<string> Skipped = new();
    /// <summary>The components of today the file can speak of: one it knows and an entity lacks was not there when saved.</summary>
    public readonly HashSet<SaveCodec> Known = new();
    public readonly List<(string Key, int At, int Length)> Services = new();

    SaveFile() { }

    /// <summary>The file's bytes.</summary>
    /// <param name="header">Writes what the game wants before the body (a seed, a tick, a <see cref="ContentHash"/>).</param>
    public static byte[] Write(EcsWorld world, SaveCodecs codecs, uint magic, int version, Action<BinaryWriter> header, SaveWriter body, IReadOnlyList<ISaved> services)
    {
        var file = new MemoryStream();
        using var w = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        w.Write(magic); w.Write(version);
        header?.Invoke(w);
        w.Write(codecs.All.Length);
        foreach (var c in codecs.All) { w.Write(c.Name); w.Write(c.Size); }
        var bytes = body.Bytes;
        w.Write(bytes.Length);
        w.Write(Hashing.Bytes(bytes));
        w.Write(bytes);
        w.Write(services.Count);
        for (int i = 0; i < services.Count; i++)
        {
            var part = new MemoryStream();
            var pen = new BinaryWriter(part);
            services[i].Save(world, pen);
            pen.Flush();
            var span = part.GetBuffer().AsSpan(0, (int)part.Length);
            w.Write(services[i].SaveKey); w.Write(span.Length); w.Write(Hashing.Bytes(span));
            w.Write(span);
        }
        w.Flush();
        w.Write(Hashing.Bytes(file.GetBuffer().AsSpan(0, (int)file.Length)));
        w.Flush();
        return file.ToArray();
    }

    /// <summary>
    /// Reads a file whole and checks it: the magic, the version, the file's hash and the body's, every component's size, every record
    /// (its kinds in the table, its bytes in the body), every service's length and hash, nothing after the end. False with the reason
    /// on the first fault. Never throws for what the bytes hold.
    /// </summary>
    /// <param name="header">Reads what the writer's header wrote.</param>
    /// <param name="body">Reads the body's records in the order they were written, keeping them for later.</param>
    public static bool Parse(byte[] all, SaveCodecs codecs, uint magic, int version, Action<BinaryReader> header, Action<SaveFile, SaveReader> body, out SaveFile file, out string why)
    {
        file = null;
        why = null;
        try
        {
            if (all.Length < 8 + 8) { why = "too short"; return false; }
            int end = all.Length - 8;
            if (BitConverter.ToUInt64(all, end) != Hashing.Bytes(all.AsSpan(0, end))) { why = "its hash does not match: cut short or changed"; return false; }
            var r = new BinaryReader(new MemoryStream(all, 0, end, writable: false));
            if (r.ReadUInt32() != magic) { why = "not a save"; return false; }
            int found = r.ReadInt32();
            if (found != version) { why = $"version {found}, this game reads {version}"; return false; }
            var f = new SaveFile { All = all };
            header?.Invoke(r);
            int kinds = r.ReadInt32();
            if (kinds < 0 || kinds > 4096) { why = $"{kinds} component kinds"; return false; }
            f.Table = new SaveCodec[kinds];
            f.Sizes = new int[kinds];
            for (int i = 0; i < kinds; i++)
            {
                string name = r.ReadString();
                f.Sizes[i] = r.ReadInt32();
                if (f.Sizes[i] < 0 || f.Sizes[i] > 1 << 20) { why = $"{name} of {f.Sizes[i]} bytes"; return false; }
                // (a type gone, or of another size: its bytes skipped, the live component left alone)
                f.Table[i] = codecs.TryFind(name, out var c) && c.Size == f.Sizes[i] ? c : null;
                if (f.Table[i] == null) f.Skipped.Add(name); else f.Known.Add(f.Table[i]);
            }
            int length = r.ReadInt32();
            f.Hash = r.ReadUInt64();
            int start = (int)r.BaseStream.Position;
            if (length < 0 || start + (long)length > end) { why = "the body runs past the end"; return false; }
            if (Hashing.Bytes(all.AsSpan(start, length)) != f.Hash) { why = "the body's hash does not match"; return false; }
            var reader = new SaveReader(f, r, start + length);
            body(f, reader);
            if (r.BaseStream.Position != start + length) { why = "the body's records do not fill it"; return false; }
            for (int i = 0, n = reader.Count(); i < n; i++)
            {
                string key = r.ReadString();
                int size = r.ReadInt32();
                ulong hash = r.ReadUInt64();
                int at = (int)r.BaseStream.Position;
                if (size < 0 || at + (long)size > end) { why = $"service {key} runs past the end"; return false; }
                if (Hashing.Bytes(all.AsSpan(at, size)) != hash) { why = $"service {key}'s hash does not match"; return false; }
                f.Services.Add((key, at, size));
                r.BaseStream.Position = at + size;
            }
            if (r.BaseStream.Position != end) { why = "bytes after the services"; return false; }
            file = f;
            return true;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or ArgumentException or FormatException or IOException
                                   or OverflowException or IndexOutOfRangeException or OutOfMemoryException)
        {
            why = e.Message;
            return false;
        }
    }

    /// <summary>The header alone, for a list of saves: false when there is no such file or it is not a save of this version. The file is
    /// not checked further.</summary>
    public static bool Peek(string path, uint magic, int version, Action<BinaryReader> header)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var r = new BinaryReader(File.OpenRead(path));
            if (r.ReadUInt32() != magic || r.ReadInt32() != version) return false;
            header(r);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public ReadOnlySpan<byte> Bytes(int kind, int at) => All.AsSpan(at, Sizes[kind]);

    /// <summary>The record's component of a type (false: none, or the file's has another size).</summary>
    public bool Find<T>(SaveRecord record, out T value) where T : unmanaged
    {
        value = default;
        foreach (var (k, at) in record.Parts)
            if (Table[k]?.Type == typeof(T)) { Bytes(k, at).CopyTo(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))); return true; }
        return false;
    }

    /// <summary>A record onto an entity (0: nothing): each component of a kind known here, but those <paramref name="skip"/> names and
    /// those the game's check refuses (<see cref="SaveCodecs"/>), whose short names go to <paramref name="refused"/>, the first 16.
    /// <paramref name="handled"/> gets every kind the record holds that is known here.</summary>
    public void Apply(EcsWorld world, SaveRecord record, int id, HashSet<SaveCodec> handled = null, Predicate<SaveCodec> skip = null, List<string> refused = null)
    {
        if (id == 0) return;
        foreach (var (k, at) in record.Parts)
        {
            var c = Table[k];
            if (c == null) continue;
            handled?.Add(c);
            if (skip != null && skip(c)) continue;
            if (!c.Read(world, id, Bytes(k, at)) && refused is { Count: < 16 }) refused.Add(c.Name[(c.Name.LastIndexOf('.') + 1)..]);
        }
    }

    /// <summary>Each saved service's part to the service of its key, in the file's order; a part nobody asks for is left out.</summary>
    public void LoadServices(EcsWorld world, IReadOnlyList<ISaved> services, int tick)
    {
        foreach (var (key, at, length) in Services)
            for (int i = 0; i < services.Count; i++)
                if (services[i].SaveKey == key) services[i].Load(world, new BinaryReader(new MemoryStream(All, at, length, writable: false)), tick);
    }
}
