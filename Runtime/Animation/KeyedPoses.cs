namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;

/// <summary>One sample of an animation atlas: the two neighbouring frames, the blend between them and the atlas row.</summary>
public readonly record struct AtlasSample(int First, int Next, float Blend, float Row);

/// <summary>
/// A clip held whole, every bone at every key, for bodies skinned on the GPU from an animation atlas: a texture whose rows are
/// frames of three matrix rows per joint, stacked clip after clip, so an instance names the row it shows and a crowd costs
/// no pose work at all. The keys are cut into frames (<see cref="FrameCount"/>) that the texture's filter can blend
/// straight; the CPU makes one when it needs it (<see cref="Model"/>) rather than keeping them.
/// <para>Its clock differs from <see cref="AnimationClip"/>'s: a loop's keys are spread over the whole duration and the last one
/// blends into the first, so a loop has no closing key.</para>
/// </summary>
public sealed class KeyedPoses
{
    readonly int[] parents;
    readonly BoneTransform[] samples;
    readonly int keys, divisions;
    public readonly float Duration;
    /// <summary>Every key, cut into subframes no more than a frame of the asked rate apart, and finer where something spins.</summary>
    public readonly int FrameCount;
    public readonly bool Loop;

    /// <param name="samples">Key after key, <paramref name="parents"/>.Length bones each (kept, not copied).</param>
    /// <param name="framesPerSecond">The atlas has at least this many rows a second.</param>
    public KeyedPoses(BoneTransform[] samples, int[] parents, int keys, float duration, bool loop, float framesPerSecond = 60)
    {
        if (keys < 1 || samples.Length != keys * parents.Length) throw new ArgumentException($"{keys} keys of {parents.Length} bones are not {samples.Length} samples");
        this.samples = samples; this.parents = parents; this.keys = keys; Duration = duration; Loop = loop;
        divisions = keys == 1 ? 1 : Math.Max(1, (int)MathF.Ceiling(Duration * framesPerSecond / keys));
        divisions = Math.Max(divisions, SpinDivisions(divisions));
        FrameCount = keys * divisions;
    }

    /// <summary>Most degrees a spinning bone may turn between two atlas rows (see <see cref="SpinDivisions"/>).</summary>
    const float SpinRowDegrees = 15f;
    const int MaxSpinDivisions = 16;

    /// <summary>
    /// The shader blends two neighbouring atlas rows linearly (the atlas sampler's filter): matrices, not rotations, so a part that
    /// turns far between rows is drawn smaller in between, by the cosine of half the turn: a wheel that turns 50 to 165 degrees a
    /// key shrinks by up to a quarter and grows back every row. A clip with a spinning bone, one that turns more than
    /// <see cref="SpinRowDegrees"/> a row on at least half of its key steps (wheels, rotors), gets subdivisions enough to keep its
    /// fastest step under that; a single jump elsewhere does not.
    /// </summary>
    int SpinDivisions(int current)
    {
        if (keys < 3) return 1;
        int nodes = parents.Length;
        float fastest = 0;
        for (int j = 0; j < nodes; j++)
        {
            int fast = 0;
            float most = 0;
            for (int k = 0; k + 1 < keys; k++)
            {
                float dot = MathF.Min(1f, MathF.Abs(Quaternion.Dot(samples[k * nodes + j].Rotation, samples[(k + 1) * nodes + j].Rotation)));
                float degrees = 2f * MathF.Acos(dot) * (180f / MathF.PI);
                if (degrees / current > SpinRowDegrees) fast++;
                most = MathF.Max(most, degrees);
            }
            if (fast * 2 >= keys - 1) fastest = MathF.Max(fastest, most);
        }
        return Math.Min(MaxSpinDivisions, (int)MathF.Ceiling(fastest / SpinRowDegrees));
    }

    public int Bones => parents.Length;
    public int Keys => keys;
    public int Parent(int bone) => parents[bone];
    public ReadOnlySpan<int> Parents => parents;
    /// <summary>The keys' size in memory.</summary>
    public long Bytes => samples.Length * 40L;

    // ---------------------------------------------------------------- the atlas
    /// <summary>A frame of the atlas in model space.</summary>
    public void Model(int frame, Span<Matrix4x4> model)
    {
        int key = frame / divisions, next = Loop ? (key + 1) % keys : Math.Min(key + 1, keys - 1);
        float blend = (frame % divisions) / (float)divisions;
        for (int j = 0; j < parents.Length; j++)
        {
            var local = LocalBetween(j, key, next, blend).ToMatrix();
            model[j] = parents[j] < 0 ? local : local * model[parents[j]];
        }
    }

    /// <summary>The atlas frames shown at a time; <paramref name="firstRow"/>: where this clip starts in the atlas.</summary>
    public AtlasSample Sample(float time, int firstRow = 0)
    {
        float phase = MathF.Max(0, time) / Duration;
        float position = Loop ? (phase - MathF.Floor(phase)) * FrameCount : Math.Min(phase * FrameCount, FrameCount - 1);
        int first = Math.Min((int)position, FrameCount - 1);
        int next = first + 1 < FrameCount ? first + 1 : Loop ? 0 : first;
        return new(first, next, position - first, firstRow + position);
    }

    // ---------------------------------------------------------------- single bones, and whole poses for layering
    /// <summary>The two keys and the blend between them at a time, on the atlas's own clock (a frame of key k covers phase k / keys).</summary>
    public void KeysAt(float time, out int key, out int next, out float blend)
    {
        float phase = MathF.Max(0, time) / Duration;
        float position = keys == 1 ? 0 : Loop ? (phase - MathF.Floor(phase)) * keys : Math.Min(phase * keys, keys - 1);
        key = Math.Min((int)position, keys - 1); next = Loop ? (key + 1) % keys : Math.Min(key + 1, keys - 1);
        blend = position - key;
    }

    /// <summary>The two keys and the blend between them at a fractional key, held at the ends.</summary>
    public void KeysAtKey(float position, out int key, out int next, out float blend)
    {
        position = Math.Clamp(position, 0, keys - 1);
        key = Math.Min((int)position, keys - 1); next = Math.Min(key + 1, keys - 1);
        blend = position - key;
    }

    /// <summary>A bone's local transform between two keys.</summary>
    public BoneTransform LocalBetween(int bone, int key, int next, float blend) =>
        BoneTransform.Slerp(samples[key * parents.Length + bone], samples[next * parents.Length + bone], blend);

    /// <summary>A bone's local transform at a time.</summary>
    public BoneTransform LocalAt(int bone, float time)
    {
        KeysAt(time, out int key, out int next, out float blend);
        return LocalBetween(bone, key, next, blend);
    }

    /// <summary>A bone's local transform at a fractional key, held at the ends.</summary>
    public BoneTransform LocalAtKey(int bone, float position)
    {
        KeysAtKey(position, out int key, out int next, out float blend);
        return LocalBetween(bone, key, next, blend);
    }

    /// <summary>A bone's model matrix at a time, its parents composed: where a marker is.</summary>
    public Matrix4x4 ModelAt(int bone, float time)
    {
        KeysAt(time, out int key, out int next, out float blend);
        var m = Matrix4x4.Identity;
        for (int j = bone; j >= 0; j = parents[j]) m *= LocalBetween(j, key, next, blend).ToMatrix();
        return m;
    }

    /// <summary>An engine clip as atlas keys: one a frame, a loop's closing frame left out.</summary>
    public static KeyedPoses From(AnimationClip clip, Skeleton skeleton, float framesPerSecond = 60)
    {
        int bones = skeleton.Count, keys = clip.Loop && clip.Frames > 1 ? clip.Frames - 1 : clip.Frames;
        var samples = new BoneTransform[keys * bones];
        var pose = new Pose(bones);
        for (int k = 0; k < keys; k++)
        {
            clip.SampleFrame(k, pose, skeleton.Rest);
            for (int b = 0; b < bones; b++) samples[k * bones + b] = pose[b];
        }
        // (one that ends spreads its keys over keys / rate seconds; the last is held)
        return new(samples, skeleton.Parents.ToArray(), keys, keys / clip.Rate, clip.Loop, framesPerSecond);
    }
}
