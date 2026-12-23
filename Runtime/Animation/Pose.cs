namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Every bone of a body in its parent's space, an array each for turns, places and sizes. Made once and written again and
/// again; nothing here allocates after that.
/// </summary>
public sealed class Pose
{
    public readonly Quaternion[] Rotations;
    public readonly Vector3[] Positions, Scales;

    public Pose(int bones)
    {
        Rotations = new Quaternion[bones]; Positions = new Vector3[bones]; Scales = new Vector3[bones];
        SetIdentity();
    }
    public Pose(Skeleton skeleton) : this(skeleton.Count) => Set(skeleton.Rest);

    public int Count => Rotations.Length;

    public BoneTransform this[int bone]
    {
        get => new(Rotations[bone], Positions[bone], Scales[bone]);
        set { Rotations[bone] = value.Rotation; Positions[bone] = value.Position; Scales[bone] = value.Scale; }
    }

    public void SetIdentity() { Array.Fill(Rotations, Quaternion.Identity); Array.Clear(Positions); Array.Fill(Scales, Vector3.One); }

    public void Set(ReadOnlySpan<BoneTransform> bones)
    {
        for (int i = 0; i < Count; i++) this[i] = bones[i];
    }

    public void CopyFrom(Pose other)
    {
        Array.Copy(other.Rotations, Rotations, Count); Array.Copy(other.Positions, Positions, Count); Array.Copy(other.Scales, Scales, Count);
    }

    /// <summary>The bones in model space, parents before children.</summary>
    public void ToModel(ReadOnlySpan<int> parents, Span<Matrix4x4> model)
    {
        for (int i = 0; i < Count; i++)
        {
            var local = this[i].ToMatrix();
            model[i] = parents[i] < 0 ? local : local * model[parents[i]];
        }
    }

    /// <summary>The same for bones held as transforms.</summary>
    public static void Compose(ReadOnlySpan<int> parents, ReadOnlySpan<BoneTransform> local, Span<Matrix4x4> model)
    {
        for (int i = 0; i < local.Length; i++)
        {
            var m = local[i].ToMatrix();
            model[i] = parents[i] < 0 ? m : m * model[parents[i]];
        }
    }

    /// <summary>Takes a pose given in model space (a ragdoll's, an IK pass's).</summary>
    public void FromModel(ReadOnlySpan<int> parents, ReadOnlySpan<Matrix4x4> model)
    {
        for (int i = 0; i < Count; i++)
        {
            var local = model[i];
            if (parents[i] >= 0) local = Matrix4x4.Invert(model[parents[i]], out var up) ? local * up : Matrix4x4.Identity;
            this[i] = BoneTransform.FromMatrix(local);
        }
    }

    // ---------------------------------------------------------------- blending
    /// <summary>Moves this pose toward another by <paramref name="weight"/>, each bone by its share of the mask (none: all of it).</summary>
    public void Blend(Pose to, float weight, BoneMask mask = null)
    {
        if (weight <= 0) return;
        if (weight >= 1 && mask == null) { CopyFrom(to); return; }
        for (int i = 0; i < Count; i++)
        {
            float w = mask == null ? weight : weight * mask.Weights[i];
            if (w <= 0) continue;
            if (w >= 1) { this[i] = to[i]; continue; }
            Rotations[i] = BoneTransform.Nlerp(Rotations[i], to.Rotations[i], w);
            Positions[i] = Vector3.Lerp(Positions[i], to.Positions[i], w);
            Scales[i] = Vector3.Lerp(Scales[i], to.Scales[i], w);
        }
    }

    /// <summary>Adds an additive pose (differences from a reference, <see cref="AnimationClip.Additive"/>).</summary>
    public void Add(Pose difference, float weight, BoneMask mask = null)
    {
        for (int i = 0; i < Count; i++)
        {
            float w = mask == null ? weight : weight * mask.Weights[i];
            if (w == 0) continue;
            var bone = this[i];
            bone.Add(difference[i], w);
            this[i] = bone;
        }
    }

    /// <summary>Makes this pose the difference of itself from a reference.</summary>
    public void Subtract(Pose reference)
    {
        for (int i = 0; i < Count; i++) this[i] = BoneTransform.Difference(reference[i], this[i]);
    }
}

/// <summary>How much of a layer each bone takes, 0 to 1.</summary>
public sealed class BoneMask
{
    public readonly float[] Weights;

    public BoneMask(int bones, float weight = 0) { Weights = new float[bones]; Array.Fill(Weights, weight); }

    /// <summary>Gives a bone and all below it a weight. Called for a branch and then for one inside it, the inner one's holds.</summary>
    public BoneMask Branch(Skeleton skeleton, string bone, float weight)
    {
        int top = skeleton.Find(bone);
        for (int i = top; i < Weights.Length; i++) if (skeleton.IsUnder(i, top)) Weights[i] = Math.Clamp(weight, 0, 1);
        return this;
    }
}

/// <summary>Poses lent and given back: scratch for one thread, kept for the next time.</summary>
public sealed class PosePool
{
    readonly List<Pose> free = new();

    public Pose Take(int bones)
    {
        for (int i = free.Count - 1; i >= 0; i--)
            if (free[i].Count == bones) { var pose = free[i]; free[i] = free[^1]; free.RemoveAt(free.Count - 1); return pose; }
        return new Pose(bones);
    }

    public void Give(Pose pose) { if (pose != null) free.Add(pose); }
}
