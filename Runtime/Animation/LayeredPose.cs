using System.Runtime.InteropServices;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>A clip of some bones only, at an even rate, both ends frames: every frame's turns and places after the one's before.</summary>
public class SparseClip
{
    public float Seconds;
    public int Frames;
    /// <summary>The bones it has samples of.</summary>
    public int[] Bones;
    /// <summary>Per bone of the skeleton, its index in <see cref="Bones"/>, or -1.</summary>
    public int[] SampleOf;
    /// <summary>Frames x <see cref="Bones"/>.</summary>
    public Quaternion[] Rotations;
    public Vector3[] Positions;

    /// <summary>The clip's own time for a clock's: started again past its end, or held there.</summary>
    public float TimeOf(float seconds, bool wrap) => wrap && seconds > Seconds ? seconds % Seconds : Math.Min(seconds, Seconds);

    /// <summary>The two frames at a clock's time and the way between them.</summary>
    public void FramesAt(float seconds, bool wrap, out int first, out int second, out float fraction)
    {
        float frame = Frames <= 1 ? 0 : TimeOf(seconds, wrap) / Seconds * (Frames - 1);
        first = Math.Clamp((int)MathF.Floor(frame), 0, Math.Max(0, Frames - 1));
        second = Math.Min(first + 1, Frames - 1);
        fraction = frame - first;
    }
}

/// <summary>
/// Motions stacked over a reference pose, each a set of sparse clips: a vehicle's hull, turret and tracks, a walker's legs and
/// arms, played side by side. In their order each takes what weight the ones before it on that bone have left; a motion that is
/// fading out (outgoing) is held back and blended with the next one that comes in, so a change between two on the same bones
/// never sinks through the reference pose. A bone no motion moves stands in the reference.
/// <see cref="Begin"/>, then <see cref="Motion"/> and its <see cref="Clip"/>s for each, then <see cref="Bone"/> for each bone.
/// Allocates nothing once warm; not for two threads at once.
/// </summary>
public sealed class LayeredPose
{
    struct Sampled { public SparseClip Clip; public int First, Second; public float Fraction; }
    struct Layer { public float Weight; public bool Outgoing; public int Start; }

    readonly List<Sampled> samples = new();
    readonly List<Layer> layers = new();

    public void Begin() { samples.Clear(); layers.Clear(); }

    /// <summary>The next motion; the clips given after it are its.</summary>
    public void Motion(float weight, bool outgoing) => layers.Add(new() { Weight = weight, Outgoing = outgoing, Start = samples.Count });

    public void Clip(SparseClip clip, float seconds, bool wrap)
    {
        clip.FramesAt(seconds, wrap, out int first, out int second, out float fraction);
        samples.Add(new() { Clip = clip, First = first, Second = second, Fraction = fraction });
    }

    /// <summary>One bone in its parent's space.</summary>
    public void Bone(int bone, Quaternion refRotation, Vector3 refPosition, out Quaternion rotation, out Vector3 position)
    {
        var refInverse = Quaternion.Inverse(refRotation);
        rotation = refRotation; position = refPosition;
        var pendingRotation = Quaternion.Identity; var pendingPosition = Vector3.Zero;
        float remaining = 1f, pendingWeight = 0f;
        bool firstLayer = true, pending = false;
        var motions = CollectionsMarshal.AsSpan(layers); var all = CollectionsMarshal.AsSpan(samples);
        for (int a = 0; a < motions.Length && remaining > 0f; a++)
        {
            ref readonly var motion = ref motions[a];
            if (motion.Weight == 0) continue;
            float effective = motion.Weight * remaining;
            int end = a + 1 < motions.Length ? motions[a + 1].Start : all.Length;
            for (int s = motion.Start; s < end && remaining > 0f; s++)
            {
                ref readonly var sample = ref all[s];
                var clip = sample.Clip;
                int at = clip.SampleOf[bone];
                if (at < 0) continue;
                int ia = sample.First * clip.Bones.Length + at, ib = sample.Second * clip.Bones.Length + at;
                var localRotation = Quaternion.Slerp(clip.Rotations[ia], clip.Rotations[ib], sample.Fraction);
                var localPosition = Vector3.Lerp(clip.Positions[ia], clip.Positions[ib], sample.Fraction);
                var deltaRotation = refInverse * localRotation;
                var deltaPosition = localPosition - refPosition;
                if (motion.Outgoing) { pending = true; pendingRotation = deltaRotation; pendingPosition = deltaPosition; pendingWeight = effective; }
                else
                {
                    if (pending)
                    {
                        if (firstLayer) firstLayer = false;
                        else { pendingRotation = Quaternion.Slerp(Quaternion.Identity, pendingRotation, pendingWeight); pendingPosition *= pendingWeight; }
                        var paired = Quaternion.Slerp(refRotation * pendingRotation, localRotation, 1f - pendingWeight);
                        deltaRotation = refInverse * paired;
                        deltaPosition = Vector3.Lerp(refPosition + pendingPosition, localPosition, 1f - pendingWeight) - refPosition;
                        pending = false;
                    }
                    else if (firstLayer) firstLayer = false;
                    else { deltaRotation = Quaternion.Slerp(Quaternion.Identity, deltaRotation, effective); deltaPosition *= effective; }
                    rotation *= deltaRotation;
                    position += deltaPosition;
                }
                remaining *= 1f - effective;
            }
        }
        if (pending) { rotation *= pendingRotation; position += pendingPosition; }
        rotation = Quaternion.Normalize(rotation);
    }
}

/// <summary>
/// Bones that follow the turn they are told with a delay: two followers in a row, so a part starts and stops turning softly.
/// For a part one motion turns and the others do not have, which would jump where the motions change.
/// </summary>
public sealed class TurnEase
{
    Quaternion[] middle = [], shown = [];

    /// <summary>The turn to draw. A bone asked for the first time starts at its target; another number of bones starts anew.</summary>
    /// <param name="seconds">How long the follower takes to close 95 % of a sudden change.</param>
    public Quaternion Follow(int bone, int bones, Quaternion target, float seconds, float delta)
    {
        if (middle.Length != bones) { middle = new Quaternion[bones]; shown = new Quaternion[bones]; }
        if (shown[bone] == default) { middle[bone] = shown[bone] = target; return target; }
        // Two equal followers reach 95 % of a step after 4.74 of their time constants.
        float step = 1f - MathF.Exp(-Math.Max(0f, delta) * 4.74f / seconds);
        middle[bone] = Quaternion.Slerp(middle[bone], target, step);
        return shown[bone] = Quaternion.Slerp(shown[bone], middle[bone], step);
    }
}

/// <summary>Keeps one phase (0..1, a walk's place in its stride) in step with another that runs elsewhere.</summary>
public static class PhaseLock
{
    /// <summary>Eases <paramref name="phase"/> toward <paramref name="lead"/> the short way round the loop, closing the gap at <paramref name="rate"/> (1/s).</summary>
    public static float Follow(float phase, float lead, float dt, float rate)
    {
        float d = lead - phase;
        d -= MathF.Floor(d + .5f);
        float next = phase + d * (1f - MathF.Exp(-rate * Math.Max(0f, dt)));
        return next - MathF.Floor(next);
    }
}
