using System.IO.Compression;
using System.Runtime.InteropServices;

namespace CodexEngine.Runtime.Animation;

/// <summary>A skeleton and its clips, as one file (<c>*.cxanim</c>, its layout in Docs/Animation.md) has them.</summary>
public sealed class AnimationSet
{
    public const string Extension = ".cxanim";
    const uint Magic = 0x4E415843;   // "CXAN"
    /// <summary>What this code writes, and the newest it reads.</summary>
    public const ushort Version = 1;

    public readonly Skeleton Skeleton;
    public readonly List<AnimationClip> Clips = new();

    public AnimationSet(Skeleton skeleton) => Skeleton = skeleton;

    /// <summary>A clip's place in the list; -1: there is none of that name.</summary>
    public int IndexOf(string clip)
    {
        for (int i = 0; i < Clips.Count; i++) if (Clips[i].Name == clip) return i;
        return -1;
    }
    public AnimationClip Find(string clip) => IndexOf(clip) is >= 0 and var i ? Clips[i] : null;

    /// <summary>Reads a set with what the <see cref="ClipNotes"/> beside it say.</summary>
    public static AnimationSet Load(string path)
    {
        var set = LoadPlain(path);
        if (ClipNotes.PathOf(path) is var notes && File.Exists(notes)) ClipNotes.Load(notes).Apply(set);
        return set;
    }

    /// <summary>The set as its own file has it.</summary>
    public static AnimationSet LoadPlain(string path)
    {
        using var file = new BufferedStream(File.OpenRead(path), 65536);
        try { return Read(file); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException) { throw new InvalidDataException($"{path}: {e.Message}", e); }
    }

    /// <summary>Writes the file: all of it or, when that fails, nothing.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var temporary = path + ".tmp";
        using (var file = File.Create(temporary)) Write(file);
        File.Move(temporary, path, true);
    }

    public void Write(Stream to)
    {
        using (var head = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true)) { head.Write(Magic); head.Write(Version); head.Write((ushort)0); }
        using var w = new BinaryWriter(new DeflateStream(to, CompressionLevel.Optimal, leaveOpen: true));
        w.Write(Skeleton.Count);
        for (int i = 0; i < Skeleton.Count; i++) { w.Write(Skeleton.Names[i]); w.Write(Skeleton.Parents[i]); }
        w.Write(MemoryMarshal.AsBytes(Skeleton.Rest));
        w.Write(Clips.Count);
        foreach (var c in Clips)
        {
            if (c.Bones != Skeleton.Count) throw new InvalidDataException($"Clip {c.Name} is for {c.Bones} bones, the skeleton has {Skeleton.Count}");
            w.Write(c.Name);
            w.Write((byte)((c.Loop ? 1 : 0) | (c.Additive ? 2 : 0) | (c.HasRootMotion ? 4 : 0) | (c.UseRootMotion ? 8 : 0)));
            w.Write(c.Rate); w.Write(c.Frames); w.Write(c.Stride);
            Channels(w, c.Rotations, 4, false); Channels(w, c.Positions, 3, true); Channels(w, c.Scales, 3, true);
            w.Write(MemoryMarshal.AsBytes(c.Words.AsSpan()));
            if (c.HasRootMotion) w.Write(MemoryMarshal.AsBytes(c.Root.AsSpan()));
            w.Write(c.Events.Length);
            foreach (ref readonly var e in c.Events) { w.Write(e.Name ?? ""); w.Write(e.Time); w.Write(e.Value); w.Write(e.Text ?? ""); }
        }
    }

    static void Channels(BinaryWriter w, AnimationClip.Channel[] channels, int parts, bool spans)
    {
        w.Write(channels.Length);
        foreach (var c in channels)
        {
            w.Write((ushort)c.Bone); w.Write(c.Offset);
            for (int i = 0; i < parts; i++) w.Write(c.Base[i]);
            if (spans && c.Offset >= 0) for (int i = 0; i < 3; i++) w.Write(c.Extent[i]);
        }
    }

    public static AnimationSet Read(Stream from)
    {
        using (var head = new BinaryReader(from, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            if (head.ReadUInt32() != Magic) throw new InvalidDataException("not an animation file");
            int version = head.ReadUInt16();
            if (version is 0 or > Version) throw new InvalidDataException($"an animation file of version {version}; this engine reads up to {Version}");
            head.ReadUInt16();
        }
        using var r = new BinaryReader(new BufferedStream(new DeflateStream(from, CompressionMode.Decompress, leaveOpen: true), 65536));
        int bones = Within(r.ReadInt32(), 1, 65535, "bones");
        var names = new string[bones]; var parents = new int[bones]; var rest = new BoneTransform[bones];
        for (int i = 0; i < bones; i++) { names[i] = r.ReadString(); parents[i] = r.ReadInt32(); }
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(rest.AsSpan()));
        var set = new AnimationSet(new Skeleton(names, parents, rest));
        int count = Within(r.ReadInt32(), 0, 1 << 20, "clips");
        for (int i = 0; i < count; i++)
        {
            var name = r.ReadString();
            int flags = r.ReadByte();
            float rate = r.ReadSingle();
            int frames = Within(r.ReadInt32(), 1, 1 << 24, "frames"), stride = Within(r.ReadInt32(), 0, bones * 9, "words a frame");
            var rotations = Channels(r, 4, false, bones, stride); var positions = Channels(r, 3, true, bones, stride); var scales = Channels(r, 3, true, bones, stride);
            var words = new ushort[checked(frames * stride)];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(words.AsSpan()));
            RigidMotion[] root = null;
            if ((flags & 4) != 0) { root = new RigidMotion[frames]; r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(root.AsSpan())); }
            var clip = new AnimationClip(name, bones, frames, rate, (flags & 2) != 0, rotations, positions, scales, stride, words, root) { Loop = (flags & 1) != 0, UseRootMotion = (flags & 8) != 0 };
            var events = new AnimationEvent[Within(r.ReadInt32(), 0, 1 << 16, "events")];
            for (int e = 0; e < events.Length; e++) events[e] = new() { Name = r.ReadString(), Time = r.ReadSingle(), Value = r.ReadSingle(), Text = r.ReadString() };
            clip.SetEvents(events);
            set.Clips.Add(clip);
        }
        return set;
    }

    static AnimationClip.Channel[] Channels(BinaryReader r, int parts, bool spans, int bones, int stride)
    {
        var channels = new AnimationClip.Channel[Within(r.ReadInt32(), 0, bones, "channels")];
        for (int n = 0; n < channels.Length; n++)
        {
            ref var c = ref channels[n];
            c.Bone = Within(r.ReadUInt16(), 0, bones - 1, "a channel's bone"); c.Offset = Within(r.ReadInt32(), -1, Math.Max(-1, stride - 3), "a channel's place");
            for (int i = 0; i < parts; i++) c.Base[i] = r.ReadSingle();
            if (spans && c.Offset >= 0) for (int i = 0; i < 3; i++) c.Extent[i] = r.ReadSingle();
        }
        return channels;
    }

    static int Within(int value, int least, int most, string what) =>
        value >= least && value <= most ? value : throw new InvalidDataException($"{what}: {value} is not between {least} and {most}");
}
