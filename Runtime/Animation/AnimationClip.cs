using System.Runtime.CompilerServices;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>Something that happens at a moment of a clip: a foot comes down, a magazine leaves the hand.</summary>
public struct AnimationEvent
{
    public string Name;
    /// <summary>Seconds from the clip's start.</summary>
    public float Time;
    /// <summary>What the event says besides its name; the game gives it its meaning.</summary>
    public float Value;
    public string Text;
}

/// <summary>
/// One clip over a skeleton's bones: samples at an even rate, of the bones it moves only. What does not change over the clip is
/// held once; the rest is packed, a turn into 48 bits (its error under a hundredth of a degree), a place or a size into 48
/// bits over the span it covers (a 65535th of it). A looping clip's last frame is its first again. The samples are read only;
/// the name, the flags and the events are the editor's to change.
/// </summary>
public sealed class AnimationClip
{
    /// <summary>A bone's turn, place or size through the clip: Base alone where Offset is -1, else unpacked from the frame's words.</summary>
    internal struct Channel
    {
        public int Bone, Offset;
        public Vector4 Base;
        public Vector3 Extent;
    }

    internal readonly Channel[] Rotations, Positions, Scales;
    /// <summary>The packed samples, a frame's after another's, <see cref="Stride"/> words each.</summary>
    internal readonly ushort[] Words;
    internal readonly int Stride;
    /// <summary>The whole body's placement at each frame, taken out of the bones; null when the clip has none.</summary>
    internal readonly RigidMotion[] Root;

    public string Name;
    /// <summary>Starts again at its end (else it holds its last frame).</summary>
    public bool Loop;
    /// <summary>Off: the clip's root motion is there and not used, so the body stays on the spot.</summary>
    public bool UseRootMotion = true;
    /// <summary>The samples are differences from a reference pose, to be added to another (<see cref="Pose.Add"/>).</summary>
    public readonly bool Additive;
    public readonly int Bones, Frames;
    public readonly float Rate;
    AnimationEvent[] events = [];

    internal AnimationClip(string name, int bones, int frames, float rate, bool additive, Channel[] rotations, Channel[] positions, Channel[] scales, int stride, ushort[] words, RigidMotion[] root)
    {
        if (frames < 1 || !(rate > 0) || words.Length != stride * frames || root != null && root.Length != frames) throw new InvalidDataException($"Clip {name} is not whole");
        Name = name; Bones = bones; Frames = frames; Rate = rate; Additive = additive;
        Rotations = rotations; Positions = positions; Scales = scales; Stride = stride; Words = words; Root = root;
    }

    /// <summary>Seconds. A clip of one frame has none.</summary>
    public float Duration => (Frames - 1) / Rate;
    public bool HasRootMotion => Root != null;
    /// <summary>The samples' size in memory.</summary>
    public int Bytes => Words.Length * 2 + (Rotations.Length + Positions.Length + Scales.Length) * Unsafe.SizeOf<Channel>() + (Root?.Length ?? 0) * Unsafe.SizeOf<RigidMotion>();

    /// <summary>In the order of their times.</summary>
    public ReadOnlySpan<AnimationEvent> Events => events;
    public void SetEvents(IEnumerable<AnimationEvent> list) => events = list.OrderBy(e => e.Time).ToArray();

    /// <summary>The two frames at a time and how far it is between them.</summary>
    void FramesAt(float time, out int a, out int b, out float t)
    {
        float duration = Duration;
        if (duration <= 0) { a = b = 0; t = 0; return; }
        time = Loop ? time - MathF.Floor(time / duration) * duration : Math.Clamp(time, 0, duration);
        float at = Math.Clamp(time * Rate, 0, Frames - 1);
        a = Math.Min((int)at, Frames - 2);
        b = a + 1;
        t = at - a;
    }

    /// <summary>
    /// The pose at a time in seconds (wrapped or held at the ends). Bones the clip does not move take
    /// <paramref name="rest"/>, or no difference where the clip is additive. Allocates nothing.
    /// </summary>
    public void Sample(float time, Pose into, ReadOnlySpan<BoneTransform> rest)
    {
        FramesAt(time, out int a, out int b, out float t);
        SampleFrames(a, b, t, into, rest);
    }

    /// <summary>One frame as it was put in.</summary>
    public void SampleFrame(int frame, Pose into, ReadOnlySpan<BoneTransform> rest) => SampleFrames(frame, frame, 0, into, rest);

    void SampleFrames(int a, int b, float t, Pose into, ReadOnlySpan<BoneTransform> rest)
    {
        if (into.Count != Bones) throw new ArgumentException($"Clip {Name} is for {Bones} bones, the pose has {into.Count}");
        if (Additive) into.SetIdentity(); else into.Set(rest);
        ReadOnlySpan<ushort> from = Words.AsSpan(a * Stride, Stride), to = Words.AsSpan(b * Stride, Stride);
        foreach (ref readonly var c in Rotations.AsSpan())
        {
            if (c.Offset < 0) { into.Rotations[c.Bone] = new Quaternion(c.Base.X, c.Base.Y, c.Base.Z, c.Base.W); continue; }
            var q = Unpack(from.Slice(c.Offset, 3));
            into.Rotations[c.Bone] = t > 0 ? BoneTransform.Nlerp(q, Unpack(to.Slice(c.Offset, 3)), t) : q;
        }
        foreach (ref readonly var c in Positions.AsSpan()) into.Positions[c.Bone] = Value(c, from, to, t);
        foreach (ref readonly var c in Scales.AsSpan()) into.Scales[c.Bone] = Value(c, from, to, t);
    }

    static Vector3 Value(in Channel c, ReadOnlySpan<ushort> from, ReadOnlySpan<ushort> to, float t)
    {
        var least = new Vector3(c.Base.X, c.Base.Y, c.Base.Z);
        if (c.Offset < 0) return least;
        var a = new Vector3(from[c.Offset], from[c.Offset + 1], from[c.Offset + 2]);
        if (t > 0) a += (new Vector3(to[c.Offset], to[c.Offset + 1], to[c.Offset + 2]) - a) * t;
        return least + a * c.Extent;
    }

    /// <summary>The clip has samples for this bone.</summary>
    public bool Moves(int bone) => Has(Rotations, bone) || Has(Positions, bone) || Has(Scales, bone);
    static bool Has(Channel[] channels, int bone) { foreach (ref readonly var c in channels.AsSpan()) if (c.Bone == bone) return true; return false; }

    // ---------------------------------------------------------------- the whole body's motion
    /// <summary>Where the clip has carried the body by a time within it, from where it started.</summary>
    public RigidMotion RootAt(float time)
    {
        if (Root == null) return RigidMotion.None;
        FramesAt(Math.Clamp(time, 0, Duration), false, out int a, out int b, out float t);
        ref readonly var from = ref Root[a]; ref readonly var to = ref Root[b];
        return new(BoneTransform.Nlerp(from.Turn, to.Turn, t), Vector3.Lerp(from.Move, to.Move, t));
    }

    void FramesAt(float time, bool wrap, out int a, out int b, out float t)
    {
        if (wrap || Frames < 2) { FramesAt(time, out a, out b, out t); return; }
        float at = Math.Clamp(time * Rate, 0, Frames - 1);
        a = Math.Min((int)at, Frames - 2); b = a + 1; t = at - a;
    }

    /// <summary>How far the clip carries the body between two moments of a clock that runs on over its loops.</summary>
    public RigidMotion RootBetween(float from, float to)
    {
        float duration = Duration;
        if (Root == null || !UseRootMotion || duration <= 0 || to == from) return RigidMotion.None;
        if (to < from) { var ahead = RootBetween(to, from); return RigidMotion.Between(ahead, RigidMotion.None); }
        if (!Loop) return RigidMotion.Between(RootAt(from), RootAt(to));
        int first = (int)MathF.Floor(from / duration), last = (int)MathF.Floor(to / duration);
        float a = from - first * duration, b = to - last * duration;
        if (first == last) return RigidMotion.Between(RootAt(a), RootAt(b));
        var whole = Root[^1];
        var motion = RigidMotion.Between(RootAt(a), whole);
        // (a step longer than many loops: no body moves so, and the time to add them up is bounded)
        for (int i = first + 1; i < Math.Min(last, first + 64); i++) motion = motion.Then(whole);
        return motion.Then(RootAt(b));
    }

    // ---------------------------------------------------------------- packing
    /// <summary>The largest of the four parts left out (two bits say which), the others 15 bits each.</summary>
    internal static void Pack(Quaternion q, Span<ushort> into)
    {
        q = Quaternion.Normalize(q);
        Span<float> v = [q.X, q.Y, q.Z, q.W];
        int most = 0;
        for (int i = 1; i < 4; i++) if (MathF.Abs(v[i]) > MathF.Abs(v[most])) most = i;
        float sign = v[most] < 0 ? -1 : 1;
        ulong bits = (ulong)most;
        for (int i = 0; i < 4; i++)
            if (i != most) bits = bits << 15 | (ulong)Math.Clamp((int)MathF.Round((v[i] * sign * Root2 + 1) * .5f * 32766), 0, 32766);
        into[0] = (ushort)(bits >> 32); into[1] = (ushort)(bits >> 16); into[2] = (ushort)bits;
    }
    const float Root2 = 1.41421356f;

    internal static Quaternion Unpack(ReadOnlySpan<ushort> from)
    {
        ulong bits = (ulong)from[0] << 32 | (ulong)from[1] << 16 | from[2];
        static float Part(ulong bits) => ((bits & 32767) / 32766f * 2 - 1) * (1 / Root2);
        float a = Part(bits >> 30), b = Part(bits >> 15), c = Part(bits);
        float d = MathF.Sqrt(Math.Max(0, 1 - a * a - b * b - c * c));
        return (int)(bits >> 45) switch { 0 => new(d, a, b, c), 1 => new(a, d, b, c), 2 => new(a, b, d, c), _ => new(a, b, c, d) };
    }
}

/// <summary>What of the body's motion is taken out of the bones into the root track.</summary>
[Flags]
public enum RootMotionParts { None = 0, Ground = 1, Height = 2, Turn = 4, GroundAndTurn = Ground | Turn }

/// <summary>
/// Puts a clip together from poses: a content tool's, an importer's. Give each frame's bones (<see cref="Set"/>), then
/// <see cref="Build"/>. Bones never given are ones the clip does not move.
/// </summary>
public sealed class AnimationClipBuilder
{
    readonly BoneTransform[] samples;
    readonly bool[] given;
    readonly int bones, frames;
    readonly float rate;
    readonly string name;
    bool additive;
    RigidMotion[] root;
    public bool Loop;
    public readonly List<AnimationEvent> Events = new();

    /// <param name="frames">Both ends included: a clip of a second at 30 a second has 31. A loop's last is its first again.</param>
    public AnimationClipBuilder(string name, int bones, int frames, float rate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bones, 1); ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        if (!(rate > 0)) throw new ArgumentOutOfRangeException(nameof(rate));
        this.name = name; this.bones = bones; this.frames = frames; this.rate = rate;
        samples = new BoneTransform[bones * frames]; given = new bool[bones];
        Array.Fill(samples, BoneTransform.Identity);
    }

    /// <summary>A clip taken apart again, to change and build anew.</summary>
    public AnimationClipBuilder(AnimationClip clip, ReadOnlySpan<BoneTransform> rest) : this(clip.Name, clip.Bones, clip.Frames, clip.Rate)
    {
        var pose = new Pose(bones);
        for (int f = 0; f < frames; f++)
        {
            clip.SampleFrame(f, pose, rest);
            for (int b = 0; b < bones; b++) samples[f * bones + b] = pose[b];
        }
        for (int b = 0; b < bones; b++) given[b] = clip.Moves(b);
        additive = clip.Additive; root = (RigidMotion[])clip.Root?.Clone(); Loop = clip.Loop;
        foreach (var e in clip.Events) Events.Add(e);
    }

    public void Set(int frame, int bone, in BoneTransform local) { samples[frame * bones + bone] = local; given[bone] = true; }

    public BoneTransform this[int frame, int bone] => samples[frame * bones + bone];

    /// <summary>Makes every sample the difference from a reference pose (the clip's own first frame, a stance).</summary>
    public AnimationClipBuilder MakeAdditive(Pose reference)
    {
        if (additive) throw new InvalidOperationException($"{name} is additive already");
        additive = true;
        for (int i = 0; i < samples.Length; i++) samples[i] = BoneTransform.Difference(reference[i % bones], samples[i]);
        return this;
    }

    /// <summary>
    /// Takes the motion of <paramref name="bone"/> (the hips) out of the bones and into the root track: along the ground, up and
    /// down, and its turn about the vertical, as asked. The bones then play on the spot, and the clip says how far the whole
    /// body goes. <paramref name="skeleton"/> gives the rest of bones the clip does not move.
    /// </summary>
    public AnimationClipBuilder ExtractRoot(Skeleton skeleton, int bone, RootMotionParts parts)
    {
        if (parts == RootMotionParts.None) { root = null; return this; }
        root = new RigidMotion[frames];
        var local = new BoneTransform[bones]; var model = new Matrix4x4[bones];
        BoneTransform first = default;
        for (int f = 0; f < frames; f++)
        {
            for (int b = 0; b < bones; b++) local[b] = given[b] ? samples[f * bones + b] : skeleton.Rest[b];
            Pose.Compose(skeleton.Parents, local, model);
            var at = BoneTransform.FromMatrix(model[bone]);
            if (f == 0) first = at;
            // The turn since the first frame, about the vertical alone.
            var turn = Quaternion.Identity;
            if ((parts & RootMotionParts.Turn) != 0)
            {
                var since = at.Rotation * Quaternion.Conjugate(first.Rotation);
                var twist = new Quaternion(0, since.Y, 0, since.W);
                turn = twist.LengthSquared() > 1e-8f ? Quaternion.Normalize(twist) : f > 0 ? root[f - 1].Turn : Quaternion.Identity;
                if (f > 0 && Quaternion.Dot(turn, root[f - 1].Turn) < 0) turn = Quaternion.Negate(turn);
            }
            var move = at.Position - Vector3.Transform(first.Position, turn);
            if ((parts & RootMotionParts.Ground) == 0) move.X = move.Z = 0;
            if ((parts & RootMotionParts.Height) == 0) move.Y = 0;
            root[f] = new(turn, move);
            // Everything that hangs under nothing goes back by as much.
            var back = Quaternion.Conjugate(turn);
            for (int b = 0; b < bones; b++)
            {
                if (skeleton.Parents[b] >= 0) continue;
                var top = local[b];
                top.Position = Vector3.Transform(top.Position - move, back);
                top.Rotation = Quaternion.Normalize(back * top.Rotation);
                samples[f * bones + b] = top;
            }
        }
        for (int b = 0; b < bones; b++) if (skeleton.Parents[b] < 0) given[b] = true;
        return this;
    }

    /// <summary>The root track given as it is (from a file that has one).</summary>
    public AnimationClipBuilder SetRoot(ReadOnlySpan<RigidMotion> placements)
    {
        if (placements.Length != frames) throw new ArgumentException($"{name} has {frames} frames, not {placements.Length}");
        root = placements.ToArray();
        return this;
    }

    /// <param name="still">A channel that stays within this of its first sample is held once (metres, shares of size, parts of a quaternion).</param>
    public AnimationClip Build(float still = 1e-5f)
    {
        var rotations = new List<AnimationClip.Channel>(); var positions = new List<AnimationClip.Channel>(); var scales = new List<AnimationClip.Channel>();
        int stride = 0;
        for (int b = 0; b < bones; b++)
        {
            if (!given[b]) continue;
            ref readonly var first = ref samples[b];
            var q = Quaternion.Normalize(first.Rotation);
            bool turns = false;
            Vector3 low = first.Position, high = low, small = first.Scale, big = small;
            for (int f = 1; f < frames; f++)
            {
                ref readonly var s = ref samples[f * bones + b];
                var off = Quaternion.Normalize(s.Rotation);
                off = Quaternion.Dot(off, q) < 0 ? off + q : off - q;
                turns |= off.LengthSquared() > still * still;
                low = Vector3.Min(low, s.Position); high = Vector3.Max(high, s.Position);
                small = Vector3.Min(small, s.Scale); big = Vector3.Max(big, s.Scale);
            }
            rotations.Add(new() { Bone = b, Offset = Take(turns), Base = new(q.X, q.Y, q.Z, q.W) });
            positions.Add(Spanned(b, low, high)); scales.Add(Spanned(b, small, big));
        }
        int Take(bool moves) { if (!moves) return -1; stride += 3; return stride - 3; }
        AnimationClip.Channel Spanned(int bone, Vector3 low, Vector3 high)
        {
            var span = high - low;
            bool moves = Math.Max(span.X, Math.Max(span.Y, span.Z)) > still;
            var at = moves ? low : (low + high) * .5f;
            return new() { Bone = bone, Offset = Take(moves), Base = new(at, 0), Extent = span / 65535f };
        }
        var words = new ushort[stride * frames];
        for (int f = 0; f < frames; f++)
        {
            var frame = words.AsSpan(f * stride, stride);
            foreach (var c in rotations) if (c.Offset >= 0) AnimationClip.Pack(samples[f * bones + c.Bone].Rotation, frame.Slice(c.Offset, 3));
            foreach (var c in positions) if (c.Offset >= 0) Put(c, samples[f * bones + c.Bone].Position, frame);
            foreach (var c in scales) if (c.Offset >= 0) Put(c, samples[f * bones + c.Bone].Scale, frame);
        }
        static void Put(in AnimationClip.Channel c, Vector3 v, Span<ushort> frame)
        {
            for (int i = 0; i < 3; i++) frame[c.Offset + i] = c.Extent[i] > 0 ? (ushort)Math.Clamp(MathF.Round((v[i] - c.Base[i]) / c.Extent[i]), 0, 65535) : (ushort)0;
        }
        var clip = new AnimationClip(name, bones, frames, rate, additive, rotations.ToArray(), positions.ToArray(), scales.ToArray(), stride, words, root) { Loop = Loop };
        clip.SetEvents(Events);
        return clip;
    }
}
