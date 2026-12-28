using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Impostors;

/// <summary>
/// Which rigid piece each joint of a skeleton belongs to. A game that knows its rig (a ragdoll's bodies, a table) fills it in;
/// <see cref="FromPoses"/> finds it from how the body moves.
/// </summary>
public sealed class ImpostorSplit
{
    /// <summary>For each joint of the palette, its piece: 0 to <see cref="Count"/> - 1.</summary>
    public readonly int[] PieceOf;
    public readonly int Count;
    /// <summary>For each piece the joint its cards move with, or null: in each part, the one that carries most of the piece's triangles.</summary>
    public readonly int[] Anchors;

    public ImpostorSplit(int[] pieceOf, int[] anchors = null)
    {
        PieceOf = pieceOf; Anchors = anchors;
        foreach (int p in pieceOf)
        {
            if (p < 0) throw new ArgumentException("A joint belongs to no piece.", nameof(pieceOf));
            Count = Math.Max(Count, p + 1);
        }
        if (anchors != null && anchors.Length != Count) throw new ArgumentException($"{anchors.Length} anchors for {Count} pieces.", nameof(anchors));
    }

    /// <summary>The joint that weighs most on a vertex.</summary>
    public static int Dominant(int a, int b, int c, int d, Vector4 weights)
    {
        int best = a; float most = weights.X;
        if (weights.Y > most) { most = weights.Y; best = b; }
        if (weights.Z > most) { most = weights.Z; best = c; }
        return weights.W > most ? d : best;
    }

    /// <summary>
    /// Joins joints that move alike, needing no hierarchy: two pieces are joined for as long as some joint of theirs carries both
    /// within <paramref name="tolerance"/> metres of where they belong in every pose, and further, the closest first, until there are no
    /// more than <paramref name="most"/>. Same input, same pieces.
    /// </summary>
    /// <param name="positions">The mesh in its bind pose.</param>
    /// <param name="joints">Each vertex's <see cref="Dominant"/> joint.</param>
    /// <param name="poses">Palettes of skinning matrices, three rows a joint (<see cref="SkinnedPose.Pack(in Matrix, Span{Vector4}, int)"/>):
    /// a dozen from walking, fighting and falling do.</param>
    public static ImpostorSplit FromPoses(ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> joints, IReadOnlyList<Vector4[]> poses, int most = 12, float tolerance = .03f)
    {
        if (poses.Count == 0) throw new ArgumentException("A split needs poses.", nameof(poses));
        if (most < 1) throw new ArgumentOutOfRangeException(nameof(most));
        int count = poses[0].Length / 3;
        // What a joint carries stands as the corners of its box.
        var low = new Vector3[count]; var high = new Vector3[count]; var weight = new int[count];
        Array.Fill(low, new(float.MaxValue)); Array.Fill(high, new(float.MinValue));
        for (int i = 0; i < positions.Length; i++)
        {
            int j = joints[i];
            low[j] = Vector3.Min(low[j], positions[i]); high[j] = Vector3.Max(high[j], positions[i]); weight[j]++;
        }
        var used = new List<int>();
        for (int j = 0; j < count; j++) if (weight[j] > 0) used.Add(j);
        if (used.Count == 0) throw new ArgumentException("No vertex follows a joint.", nameof(joints));
        // error[a, b]: how far what joint a carries strays, at worst, when joint b carries it.
        int n = used.Count;
        var error = new float[n, n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++)
            {
                if (a == b) continue;
                float worst = 0;
                foreach (var pose in poses)
                    for (int c = 0; c < 8; c++)
                    {
                        var p = new Vector4((c & 1) == 0 ? low[used[a]].X : high[used[a]].X, (c & 2) == 0 ? low[used[a]].Y : high[used[a]].Y, (c & 4) == 0 ? low[used[a]].Z : high[used[a]].Z, 1);
                        worst = MathF.Max(worst, Vector3.DistanceSquared(Carried(pose, used[a], p), Carried(pose, used[b], p)));
                    }
                error[a, b] = MathF.Sqrt(worst);
            }
        var pieces = new List<(List<int> Members, int Anchor)>();
        for (int i = 0; i < n; i++) pieces.Add(([i], i));
        while (pieces.Count > 1)
        {
            float least = float.MaxValue; int first = 0, second = 0, by = 0;
            for (int a = 0; a < pieces.Count; a++)
                for (int b = a + 1; b < pieces.Count; b++)
                {
                    var (cost, anchor) = Joined(pieces[a].Members, pieces[b].Members, error, least);
                    if (cost < least) (least, first, second, by) = (cost, a, b, anchor);
                }
            if (least > tolerance && pieces.Count <= most) break;
            // (nothing measurable, a pose that is not a number: the first two)
            if (least == float.MaxValue) (first, second, by) = (0, 1, pieces[0].Anchor);
            pieces[first].Members.AddRange(pieces[second].Members);
            pieces[first] = (pieces[first].Members, by);
            pieces.RemoveAt(second);
        }
        var pieceOf = new int[count]; var anchors = new int[pieces.Count];
        for (int p = 0; p < pieces.Count; p++)
        {
            anchors[p] = used[pieces[p].Anchor];
            foreach (int m in pieces[p].Members) pieceOf[used[m]] = p;
        }
        return new(pieceOf, anchors);
    }

    static (float Cost, int Anchor) Joined(List<int> a, List<int> b, float[,] error, float least)
    {
        int best = -1;
        for (int k = 0; k < a.Count + b.Count; k++)
        {
            int anchor = k < a.Count ? a[k] : b[k - a.Count];
            float worst = 0;
            foreach (int m in a) worst = MathF.Max(worst, error[m, anchor]);
            foreach (int m in b) worst = MathF.Max(worst, error[m, anchor]);
            if (worst < least) { least = worst; best = anchor; }
        }
        return (best < 0 ? float.MaxValue : least, best);
    }

    static Vector3 Carried(Vector4[] pose, int joint, Vector4 p) =>
        new(Vector4.Dot(pose[joint * 3], p), Vector4.Dot(pose[joint * 3 + 1], p), Vector4.Dot(pose[joint * 3 + 2], p));
}
