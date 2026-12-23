namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// The bones of a body: their names, each one's parent (always an earlier bone; -1: none) and the rest pose. Read only once
/// made, so any thread may read it.
/// </summary>
public sealed class Skeleton
{
    readonly string[] names;
    readonly int[] parents;
    readonly BoneTransform[] rest;
    readonly Matrix4x4[] restModel, restInverse;
    readonly Dictionary<string, int> byName;

    /// <param name="names">Unique names; where two are alike the later ones get a number.</param>
    public Skeleton(ReadOnlySpan<string> names, ReadOnlySpan<int> parents, ReadOnlySpan<BoneTransform> rest)
    {
        if (names.Length == 0 || names.Length != parents.Length || names.Length != rest.Length)
            throw new ArgumentException($"A skeleton needs as many names ({names.Length}) as parents ({parents.Length}) and rest transforms ({rest.Length}), and one at least.");
        this.names = names.ToArray(); this.parents = parents.ToArray(); this.rest = rest.ToArray();
        restModel = new Matrix4x4[names.Length]; restInverse = new Matrix4x4[names.Length];
        byName = new(names.Length, StringComparer.Ordinal);
        for (int i = 0; i < this.names.Length; i++)
        {
            if (this.parents[i] >= i || this.parents[i] < -1) throw new ArgumentException($"Bone {i} ({this.names[i]}) stands before its parent {this.parents[i]}.");
            string name = this.names[i] ??= "bone";
            for (int n = 2; !byName.TryAdd(this.names[i], i); n++) this.names[i] = name + "_" + n;
        }
        Pose.Compose(this.parents, this.rest, restModel);
        for (int i = 0; i < restModel.Length; i++)
            if (!Matrix4x4.Invert(restModel[i], out restInverse[i])) restInverse[i] = Matrix4x4.CreateTranslation(-restModel[i].Translation);
    }

    /// <summary>A skeleton from its rest pose in model space (where a mesh was bound).</summary>
    public static Skeleton FromModel(ReadOnlySpan<string> names, ReadOnlySpan<int> parents, ReadOnlySpan<Matrix4x4> restModel)
    {
        var rest = new BoneTransform[restModel.Length];
        for (int i = 0; i < rest.Length; i++)
        {
            var local = restModel[i];
            if (parents[i] >= 0) local = Matrix4x4.Invert(restModel[parents[i]], out var up) ? local * up : Matrix4x4.Identity;
            rest[i] = BoneTransform.FromMatrix(local);
        }
        return new(names, parents, rest);
    }

    public int Count => names.Length;
    public ReadOnlySpan<string> Names => names;
    public ReadOnlySpan<int> Parents => parents;
    /// <summary>The rest pose, each bone in its parent's space.</summary>
    public ReadOnlySpan<BoneTransform> Rest => rest;
    /// <summary>The rest pose in model space, and its inverses (a mesh bound in the rest pose has these as its bind matrices).</summary>
    public ReadOnlySpan<Matrix4x4> RestModel => restModel;
    public ReadOnlySpan<Matrix4x4> RestInverse => restInverse;

    /// <summary>A bone by name; -1: there is none.</summary>
    public int IndexOf(string name) => name != null && byName.TryGetValue(name, out int i) ? i : -1;

    /// <summary>A bone by name, which must be there.</summary>
    public int Find(string name) => IndexOf(name) is >= 0 and var i ? i : throw new InvalidDataException($"The skeleton has no bone {name}");

    /// <summary><paramref name="bone"/> is <paramref name="above"/> or hangs under it.</summary>
    public bool IsUnder(int bone, int above)
    {
        while (bone > above) bone = parents[bone];
        return bone == above;
    }

    /// <summary>The same bones by name in the same order with the same parents: clips of one play on the other.</summary>
    public bool Matches(Skeleton other) => other == this || other != null && names.AsSpan().SequenceEqual(other.names) && parents.AsSpan().SequenceEqual(other.parents);
}
