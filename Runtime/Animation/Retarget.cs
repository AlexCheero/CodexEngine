namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>Which bone of one skeleton stands for which of another: per target bone the source's, or -1.</summary>
public static class BoneMap
{
    /// <summary>By name, big and small letters alike; <paramref name="renamed"/> gives the source's name for a target's where they differ.</summary>
    public static int[] ByName(Skeleton source, Skeleton target, IReadOnlyDictionary<string, string> renamed = null)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < source.Count; i++) names.TryAdd(source.Names[i], i);
        var map = new int[target.Count];
        for (int i = 0; i < map.Length; i++)
            map[i] = names.TryGetValue(renamed != null && renamed.TryGetValue(target.Names[i], out var other) ? other : target.Names[i], out int at) ? at : -1;
        return map;
    }

    /// <summary>
    /// By place, for skeletons of the same make whose names are not to be had, top down: each target bone takes the source bone
    /// whose rest offset in its (already matched) parent's frame is nearest its own. Bones without a parent are not matched.
    /// </summary>
    /// <param name="tolerance">The largest mismatch taken (metres).</param>
    /// <param name="worst">The largest that was.</param>
    public static int[] ByPlace(ReadOnlySpan<Matrix4x4> sourceRest, ReadOnlySpan<Matrix4x4> targetRest, ReadOnlySpan<int> targetParents, float tolerance, out float worst)
    {
        var map = new int[targetRest.Length];
        var used = new bool[sourceRest.Length];
        Array.Fill(map, -1);
        worst = 0;
        for (int b = 0; b < map.Length; b++)
        {
            int p = targetParents[b];
            if (p < 0) continue;
            int sp = map[p], best = -1;
            float bestD = tolerance;
            // No matched parent (the pelvis under the root): the nearest source bone in model space, if close.
            Vector3 want = targetRest[b].Translation;
            var parent = Matrix4x4.Identity;
            if (sp >= 0)
            {
                Matrix4x4.Invert(targetRest[p], out var toParent);
                want = Vector3.Transform(want, toParent);
                Matrix4x4.Invert(sourceRest[sp], out parent);
            }
            for (int a = 0; a < sourceRest.Length; a++)
            {
                if (used[a] || a == sp) continue;
                var at = sourceRest[a].Translation;
                float d = Vector3.Distance(sp >= 0 ? Vector3.Transform(at, parent) : at, want);
                if (d < bestD) { bestD = d; best = a; }
            }
            if (best < 0) continue;
            map[b] = best; used[best] = true;
            worst = MathF.Max(worst, bestD);
        }
        return map;
    }
}

/// <summary>
/// Copies a pose from one skeleton onto another of the same make: the same bone frames, and only the rest poses differ (one's
/// arms hang, the other's are spread), so a bone's posed matrix carries over as it is, bit for bit. A target bone without a
/// match follows its parent as at rest. Allocates nothing once made.
/// </summary>
public sealed class PoseCopy
{
    /// <summary>Per target bone: the source bone it copies (-1: it follows its parent).</summary>
    public readonly int[] Source;
    readonly int[] parents;
    /// <summary>Per target bone: its rest relative to its parent (for those that follow).</summary>
    readonly Matrix4x4[] local;
    /// <summary>The target's root from its first matched bone (the root follows the pelvis).</summary>
    readonly Matrix4x4 rootFromFirst = Matrix4x4.Identity;
    readonly int first;

    public PoseCopy(int[] map, ReadOnlySpan<Matrix4x4> targetRest, ReadOnlySpan<int> targetParents)
    {
        Source = map; parents = targetParents.ToArray(); local = new Matrix4x4[map.Length];
        first = Array.FindIndex(map, s => s >= 0);
        for (int b = 0; b < map.Length; b++)
            local[b] = parents[b] >= 0 && Matrix4x4.Invert(targetRest[parents[b]], out var up) ? targetRest[b] * up : targetRest[b];
        if (first >= 0) Matrix4x4.Invert(targetRest[first], out rootFromFirst);
    }

    /// <summary>How many target bones copy a source bone.</summary>
    public int Matched { get { int m = 0; foreach (int s in Source) if (s >= 0) m++; return m; } }

    /// <summary>The target skeleton's bones (in the space <paramref name="source"/> is in: model or world) from the source's.</summary>
    public void Apply(ReadOnlySpan<Matrix4x4> source, Span<Matrix4x4> target)
    {
        for (int b = 0; b < target.Length; b++)
        {
            int s = Source[b], p = parents[b];
            if (s >= 0) target[b] = source[s];
            else if (p >= 0) target[b] = local[b] * target[p];
            else target[b] = first >= 0 ? local[b] * rootFromFirst * source[Source[first]] : local[b];
        }
    }
}

/// <summary>
/// Plays one skeleton's poses on another of other proportions, bone axes and rest pose. Each bone turns in model space from its
/// rest as its source does, the target's rest first bent to stand as the source's does (an A-pose played on a T-pose), and
/// the hips move as far as their height above the ground is to the source's. Both must face the same way and stand on
/// height 0 at rest. One a thread (it keeps scratch); allocates nothing once made, but for <see cref="Convert"/>.
/// </summary>
public sealed class PoseRetarget
{
    public readonly Skeleton Source, Target;
    readonly int[] map;
    /// <summary>The source's rest turned back, and the target's as the source stands, per target bone in model space.</summary>
    readonly Quaternion[] sourceBack, targetRest, sourceNow, targetNow;
    readonly int hips;
    readonly float scale;

    /// <param name="map">Per target bone the source's, or -1 (<see cref="BoneMap"/>).</param>
    /// <param name="matchRest">Off: the two rest poses are already the same stance.</param>
    public PoseRetarget(Skeleton source, Skeleton target, int[] map, bool matchRest = true)
    {
        if (map.Length != target.Count) throw new ArgumentException($"The map is for {map.Length} bones, the target has {target.Count}");
        Source = source; Target = target; this.map = map;
        sourceBack = new Quaternion[target.Count]; targetRest = new Quaternion[target.Count];
        sourceNow = new Quaternion[source.Count]; targetNow = new Quaternion[target.Count];
        // The hips: the first bone of the map that stands off the ground in both (a root on it carries nothing).
        static bool Stands(Skeleton body, int bone)
        {
            float top = 0;
            foreach (ref readonly var m in body.RestModel) top = Math.Max(top, m.M42);
            return body.RestModel[bone].M42 > top * .1f;
        }
        for (int b = map.Length - 1; b >= 0; b--) if (map[b] >= 0 && Stands(target, b) && Stands(source, map[b])) hips = b;
        if (map[hips] < 0) hips = Array.FindIndex(map, s => s >= 0);
        if (hips < 0) throw new ArgumentException("No bone of the target has one of the source");
        var stand = target.RestModel.ToArray();
        if (matchRest)
            for (int b = 0; b < target.Count; b++)
            {
                int child = map[b] >= 0 ? NextMapped(b) : -1;
                if (child < 0) continue;
                Vector3 want = source.RestModel[map[child]].Translation - source.RestModel[map[b]].Translation, now = stand[child].Translation - stand[b].Translation;
                if (want.LengthSquared() < 1e-8f || now.LengthSquared() < 1e-8f) continue;
                var pivot = stand[b].Translation;
                BoneTurns.Move(target, stand, b, BoneTurns.About(pivot, BoneTurns.Between(Vector3.Normalize(now), Vector3.Normalize(want)), pivot));
            }
        for (int b = 0; b < target.Count; b++)
        {
            targetRest[b] = BoneTransform.FromMatrix(stand[b]).Rotation;
            if (map[b] >= 0) sourceBack[b] = Quaternion.Conjugate(BoneTransform.FromMatrix(source.RestModel[map[b]]).Rotation);
        }
        float from = source.RestModel[map[hips]].M42, to = target.RestModel[hips].M42;
        scale = from > 1e-3f && to > 1e-3f ? to / from : 1;
    }

    /// <summary>The bone a bone points at: its only mapped branch. One with several (hips, a chest, a hand) has no one way to point.</summary>
    int NextMapped(int bone)
    {
        int found = -1;
        for (int i = bone + 1; i < map.Length; i++)
        {
            if (map[i] < 0) continue;
            int up = Target.Parents[i];
            while (up > bone && map[up] < 0) up = Target.Parents[up];
            if (up != bone) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    /// <summary>The target's hips' height to the source's: what root motion is multiplied by too.</summary>
    public float Scale => scale;

    public void Apply(Pose from, Pose to)
    {
        for (int i = 0; i < Source.Count; i++)
            sourceNow[i] = Source.Parents[i] < 0 ? from.Rotations[i] : Quaternion.Normalize(sourceNow[Source.Parents[i]] * from.Rotations[i]);
        to.Set(Target.Rest);
        for (int b = 0; b < Target.Count; b++)
        {
            int p = Target.Parents[b], s = map[b];
            var up = p < 0 ? Quaternion.Identity : targetNow[p];
            if (s < 0) { targetNow[b] = Quaternion.Normalize(up * to.Rotations[b]); continue; }
            targetNow[b] = Quaternion.Normalize(sourceNow[s] * sourceBack[b] * targetRest[b]);
            to.Rotations[b] = Quaternion.Normalize(Quaternion.Conjugate(up) * targetNow[b]);
        }
        // The hips' way from their rest, in the target's size.
        int top = map[hips];
        var place = Place(Source, from, top) - Source.RestModel[top].Translation;
        var goal = Target.RestModel[hips].Translation + place * scale;
        int parent = Target.Parents[hips];
        to.Positions[hips] = parent < 0 ? goal : Matrix4x4.Invert(ModelOf(Target, to, parent), out var back) ? Vector3.Transform(goal, back) : goal;
    }

    static Matrix4x4 ModelOf(Skeleton skeleton, Pose pose, int bone)
    {
        var m = Matrix4x4.Identity;
        for (int i = bone; i >= 0; i = skeleton.Parents[i]) m *= pose[i].ToMatrix();
        return m;
    }
    static Vector3 Place(Skeleton skeleton, Pose pose, int bone) => ModelOf(skeleton, pose, bone).Translation;

    /// <summary>A whole clip made anew for the target, its events and root motion with it. Not for additive clips: they are made from a retargeted one.</summary>
    public AnimationClip Convert(AnimationClip clip, string name = null)
    {
        if (clip.Additive) throw new InvalidDataException($"{clip.Name} is additive: retarget what it was made from");
        if (clip.Bones != Source.Count) throw new InvalidDataException($"{clip.Name} is for {clip.Bones} bones, the source has {Source.Count}");
        var build = new AnimationClipBuilder(name ?? clip.Name, Target.Count, clip.Frames, clip.Rate) { Loop = clip.Loop };
        Pose from = new(Source.Count), to = new(Target.Count);
        for (int f = 0; f < clip.Frames; f++)
        {
            clip.SampleFrame(f, from, Source.Rest);
            Apply(from, to);
            for (int b = 0; b < Target.Count; b++) if (map[b] >= 0) build.Set(f, b, to[b]);
        }
        foreach (var e in clip.Events) build.Events.Add(e);
        if (clip.Root != null) build.SetRoot(Array.ConvertAll(clip.Root, r => new RigidMotion(r.Turn, r.Move * scale)));
        var made = build.Build();
        made.UseRootMotion = clip.UseRootMotion;
        return made;
    }
}
