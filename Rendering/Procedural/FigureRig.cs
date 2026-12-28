using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>The bones of a skeleton that a procedural figure is posed by. The rest go with the one they hang under.</summary>
public enum FigureBone
{
    LeftUpperArm, LeftLowerArm, LeftHand, RightUpperArm, RightLowerArm, RightHand,
    LeftUpperLeg, LeftLowerLeg, LeftFoot, RightUpperLeg, RightLowerLeg, RightFoot,
    /// <summary>What both legs and the trunk hang under.</summary>
    Hips,
    /// <summary>The first bone up from the hips: the upper body is all that hangs under it.</summary>
    Spine,
    /// <summary>What both arms hang under.</summary>
    Chest,
    Neck,
}

/// <summary>
/// Any two-armed, two-legged <see cref="Skeleton"/> as a <see cref="ProceduralFigure"/> poses it. The limbs' bones are told by
/// their names, whatever tool they come from (Mixamo, Unity, Unreal, Blender, 3ds Max), the trunk's by what hangs under what;
/// names the guess misses are given. The body may face either way along x or z, be in centimetres, and be of any size: it is
/// posed turned and scaled to a grown adult, and <see cref="Apply"/> gives the pose back in the skeleton's own space.
/// </summary>
public sealed class FigureRig
{
    /// <summary>Hip to ankle of the body the gait's numbers are for (metres). Legs between <see cref="LeastLeg"/> and <see cref="MostLeg"/> keep their size.</summary>
    const float AdultLeg = .86f, LeastLeg = .65f, MostLeg = 1.1f;

    public readonly Skeleton Skeleton;
    /// <summary>What <see cref="ProceduralFigure.Pose"/> takes.</summary>
    public readonly BodyRig Rig;
    /// <summary>Metres of the figure to a unit of the skeleton: a speed of the figure's is this times one of the skeleton's.</summary>
    public readonly float Scale;
    /// <summary>From the skeleton's model space to the figure's (facing -Z, x right, the feet at y 0, metres), and back.</summary>
    public readonly Matrix ToFigure, FromFigure;

    readonly int[] bones;
    // A bone's place in the skeleton's model space is before * posed * FromFigure.
    readonly Matrix[] before, model;
    readonly bool[] moved;

    /// <summary>Which bone of the skeleton has a role.</summary>
    public int this[FigureBone role] => bones[(int)role];
    /// <summary>The figure moves this bone: the hips and all under them. The others keep their rest pose.</summary>
    public bool Moves(int bone) => moved[bone];

    /// <param name="named">Bones by name for the roles the guess gets wrong or misses.</param>
    /// <param name="limits">What the body can do without its parts meeting; null: those of an adult's proportions on these bones.</param>
    /// <exception cref="InvalidDataException">The skeleton is not of a body with two arms and two legs, or its bones' names do not tell (the message says which).</exception>
    public FigureRig(Skeleton skeleton, IReadOnlyDictionary<FigureBone, string> named = null, BodyLimits limits = null)
    {
        Skeleton = skeleton;
        bones = Find(skeleton, named);
        int n = skeleton.Count;
        Vector3 At(FigureBone role) => skeleton.RestModel[bones[(int)role]].Translation.ToFramework();
        // Which way the body stands: up from the feet to the neck, right from the left limbs to the right ones.
        var up = Axis(At(FigureBone.Neck) * 2 - At(FigureBone.LeftFoot) - At(FigureBone.RightFoot), "feet and neck are");
        var across = At(FigureBone.RightUpperLeg) - At(FigureBone.LeftUpperLeg) + At(FigureBone.RightUpperArm) - At(FigureBone.LeftUpperArm);
        var right = Axis(across - up * Vector3.Dot(across, up), "left and right limbs are");
        // Toes that point back say that left and right were named from in front of the body.
        if (Toes(right, up) < 0)
        {
            for (int i = 0; i < 12; i += i % 6 == 2 ? 4 : 1) (bones[i], bones[i + 3]) = (bones[i + 3], bones[i]);
            right = -right;
        }
        var back = Vector3.Cross(right, up);
        float leg = 0;
        for (int side = 0; side < 6; side += 3)
            leg += .5f * (Vector3.Distance(At(FigureBone.LeftUpperLeg + side), At(FigureBone.LeftLowerLeg + side)) + Vector3.Distance(At(FigureBone.LeftLowerLeg + side), At(FigureBone.LeftFoot + side)));
        if (!(leg > 1e-6f)) throw new InvalidDataException("The skeleton's legs have no length in its rest pose");
        Scale = leg is >= LeastLeg and <= MostLeg ? 1 : AdultLeg / leg;
        var turn = new Matrix(right.X, up.X, back.X, 0, right.Y, up.Y, back.Y, 0, right.Z, up.Z, back.Z, 0, 0, 0, 0, 1);
        var to = turn * Matrix.CreateScale(Scale);
        // A body that does not stand about the origin is brought there.
        var hips = Vector3.Transform((At(FigureBone.LeftUpperLeg) + At(FigureBone.RightUpperLeg)) * .5f, to);
        float floor = float.MaxValue;
        for (int b = 0; b < n; b++)
            if (skeleton.IsUnder(b, bones[(int)FigureBone.LeftFoot]) || skeleton.IsUnder(b, bones[(int)FigureBone.RightFoot]))
                floor = Math.Min(floor, Vector3.Transform(skeleton.RestModel[b].Translation.ToFramework(), to).Y);
        to.Translation = new(Math.Abs(hips.X) > .02f ? -hips.X : 0, floor is > -.03f and < .15f ? 0 : .03f - floor, Math.Abs(hips.Z) > .15f ? -hips.Z : 0);
        ToFigure = to; FromFigure = Matrix.Invert(to);

        // The figure's bones are turned and placed only: a size the skeleton's have stays outside.
        var rest = new Matrix[n];
        before = new Matrix[n]; model = new Matrix[n]; moved = new bool[n];
        for (int b = 0; b < n; b++)
        {
            var whole = skeleton.RestModel[b].ToFramework() * to;
            rest[b] = Matrix.CreateFromQuaternion(BoneTransform.FromMatrix(whole.ToNumerics()).Rotation.ToFramework());
            rest[b].Translation = whole.Translation;
            before[b] = whole * Matrix.Invert(rest[b]);
            moved[b] = skeleton.IsUnder(b, bones[(int)FigureBone.Hips]);
        }
        int[] Under(FigureBone top, FigureBone? but = null)
        {
            var list = new List<int>();
            for (int b = 0; b < n; b++)
                if (skeleton.IsUnder(b, bones[(int)top]) && (but is not { } cut || !skeleton.IsUnder(b, bones[(int)cut]))) list.Add(b);
            return list.ToArray();
        }
        CharacterIkRig.Limb Limb(FigureBone first) => new() { Upper = Under(first, first + 1), Lower = Under(first + 1, first + 2), End = Under(first + 2) };
        var ik = new CharacterIkRig
        {
            Arms = [Limb(FigureBone.LeftUpperArm), Limb(FigureBone.RightUpperArm)],
            Legs = [Limb(FigureBone.LeftUpperLeg), Limb(FigureBone.RightUpperLeg)],
            Pitch = [[bones[(int)FigureBone.Spine]], Under(FigureBone.Chest), Under(FigureBone.Neck)],
            Parents = skeleton.Parents.ToArray(),
        };
        var upper = new bool[n];
        foreach (int b in Under(FigureBone.Spine)) upper[b] = true;
        Rig = new BodyRig { Rest = rest, Upper = upper, Spine = bones[(int)FigureBone.Spine], Ik = ik };
        ik.Bind(rest);
        Rig.Limits = limits ?? BodyLimits.Measure(BodyColliders.Fit(Rig, []));

        // How far the feet's bones reach to the front, the front being away from right x up.
        float Toes(Vector3 right, Vector3 up)
        {
            var ahead = Vector3.Cross(up, right);
            float far = 0;
            foreach (var role in new[] { FigureBone.LeftFoot, FigureBone.RightFoot })
                for (int b = 0; b < n; b++)
                    if (skeleton.IsUnder(b, bones[(int)role]) && Vector3.Dot(skeleton.RestModel[b].Translation.ToFramework() - At(role), ahead) is var reach && Math.Abs(reach) > Math.Abs(far)) far = reach;
            return far;
        }
        static Vector3 Axis(Vector3 v, string what)
        {
            var most = new Vector3(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z));
            float longest = Math.Max(most.X, Math.Max(most.Y, most.Z));
            if (!(longest > 1e-6f)) throw new InvalidDataException($"The skeleton's {what} in one place in its rest pose");
            return longest == most.X ? new(MathF.Sign(v.X), 0, 0) : longest == most.Y ? new(0, MathF.Sign(v.Y), 0) : new(0, 0, MathF.Sign(v.Z));
        }
    }

    /// <summary>
    /// Puts a pose the figure made (<see cref="ProceduralFigure.Bones"/>) into the skeleton's own terms: each bone in its parent's
    /// space, as clips and animators have it. Bones the figure does not move are left as they are in <paramref name="into"/>. Allocates nothing.
    /// </summary>
    public void Apply(ReadOnlySpan<Matrix> posed, Pose into)
    {
        var parents = Skeleton.Parents;
        for (int b = 0; b < model.Length; b++)
        {
            if (!moved[b]) { model[b] = Skeleton.RestModel[b].ToFramework(); continue; }
            model[b] = before[b] * posed[b] * FromFigure;
            into[b] = BoneTransform.FromMatrix((parents[b] >= 0 ? model[b] * Matrix.Invert(model[parents[b]]) : model[b]).ToNumerics());
        }
    }

    // ---------------------------------------------------------------- which bone is which
    // Words a bone's name may have around what it says, and those that say it is not the limb's own bone.
    static readonly HashSet<string> Noise = ["mixamorig", "bip", "bip001", "bip01", "biped", "def", "org", "jnt", "joint", "bone", "bn", "b", "j", "sk", "skel", "valvebiped", "character", "rig", "armature"];
    static readonly string[][] ArmWords =
    [
        ["upperarm", "uparm", "arm", "humerus", "shoulder"], ["lowerarm", "loarm", "forearm", "elbow", "arm"], ["hand", "wrist", "palm"],
    ];
    static readonly string[][] LegWords =
    [
        ["upperleg", "upleg", "thigh", "femur", "hip"], ["lowerleg", "loleg", "calf", "shin", "knee", "tibia", "leg"], ["foot", "ankle"],
    ];

    /// <summary>A name's side (-1 left, 1 right, 0 none) and what is left of it: <c>mixamorig:LeftUpLeg</c>, <c>upper_leg.L</c>, <c>thigh_l</c>, <c>Bip01 L Thigh</c>.</summary>
    static (int Side, string Word) Read(string name)
    {
        name = name[(name.LastIndexOfAny([':', '|']) + 1)..];
        var words = new List<string>();
        int start = 0;
        void Cut(int end) { if (end > start) words.Add(name[start..end].ToLowerInvariant()); }
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (!char.IsLetterOrDigit(c)) { Cut(i); start = i + 1; }
            else if (i > start && (char.IsUpper(c) && (!char.IsUpper(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1])) || char.IsDigit(c) != char.IsDigit(name[i - 1]))) { Cut(i); start = i; }
        }
        Cut(name.Length);
        int side = 0;
        var word = "";
        foreach (string w in words)
        {
            if (char.IsDigit(w[0]) || Noise.Contains(w)) continue;
            if (w is "l" or "left" && side == 0) side = -1;
            else if (w is "r" or "right" && side == 0) side = 1;
            else if (side == 0 && w.StartsWith("left", StringComparison.Ordinal)) { side = -1; word += w[4..]; }
            else if (side == 0 && w.StartsWith("right", StringComparison.Ordinal)) { side = 1; word += w[5..]; }
            else word += w;
        }
        return (side, word);
    }

    /// <summary>What most of the names begin with, up to a mark: the character's own name, put before every bone.</summary>
    static string Shared(ReadOnlySpan<string> names)
    {
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in names)
            if (name.IndexOfAny(['_', ':', '.', '-', ' ']) is > 0 and var mark) count[name[..(mark + 1)]] = count.GetValueOrDefault(name[..(mark + 1)]) + 1;
        foreach (var (start, times) in count) if (times * 10 > names.Length * 7) return start;
        return "";
    }

    /// <summary>The bones of each <see cref="FigureBone"/>, in its order; <paramref name="named"/> goes before the guess.</summary>
    public static int[] Find(Skeleton skeleton, IReadOnlyDictionary<FigureBone, string> named = null)
    {
        int n = skeleton.Count;
        var found = new int[Enum.GetValues<FigureBone>().Length];
        Array.Fill(found, -1);
        if (named != null) foreach (var (role, name) in named) found[(int)role] = skeleton.Find(name);
        var read = new (int Side, string Word)[n];
        string shared = Shared(skeleton.Names);
        for (int b = 0; b < n; b++) read[b] = Read(skeleton.Names[b].StartsWith(shared, StringComparison.Ordinal) ? skeleton.Names[b][shared.Length..] : skeleton.Names[b]);
        var missing = new List<string>();
        for (int limb = 0; limb < 4; limb++)
        {
            var words = limb < 2 ? ArmWords : LegWords;
            int side = limb % 2 == 0 ? -1 : 1, first = limb * 3;
            // From the end up: each joint above the one found, so a word that fits two bones of a limb goes to the right one.
            for (int k = 2; k >= 0; k--)
            {
                if (found[first + k] >= 0) continue;
                int below = k < 2 ? found[first + k + 1] : -1;
                foreach (string word in words[k])
                {
                    for (int b = 0; b < n && found[first + k] < 0; b++)
                        if (read[b].Side == side && read[b].Word == word && (k == 2 || below >= 0 && b != below && skeleton.IsUnder(below, b))) found[first + k] = b;
                    if (found[first + k] >= 0) break;
                }
                if (found[first + k] < 0) missing.Add(((FigureBone)(first + k)).ToString());
            }
        }
        if (missing.Count > 0)
            throw new InvalidDataException($"The skeleton's bones do not say by their names which are {string.Join(", ", missing)}: name them. It has {string.Join(", ", skeleton.Names.ToArray())}");
        int Together(int a, int b) { while (a >= 0 && !skeleton.IsUnder(b, a)) a = skeleton.Parents[a]; return a; }
        // The next bone from one down to another.
        int Toward(int top, int below) { while (below >= 0 && skeleton.Parents[below] != top) below = skeleton.Parents[below]; return below; }
        ref int Of(FigureBone role) => ref found[(int)role];
        if (Of(FigureBone.Chest) < 0) Of(FigureBone.Chest) = Together(Of(FigureBone.LeftUpperArm), Of(FigureBone.RightUpperArm));
        int chest = Of(FigureBone.Chest);
        if (chest < 0) throw new InvalidDataException("The skeleton's arms hang under no bone in common");
        if (Of(FigureBone.Hips) < 0) Of(FigureBone.Hips) = Together(Together(Of(FigureBone.LeftUpperLeg), Of(FigureBone.RightUpperLeg)), chest);
        int hips = Of(FigureBone.Hips);
        if (hips < 0) throw new InvalidDataException("The skeleton's legs and trunk hang under no bone in common");
        if (Of(FigureBone.Spine) < 0) Of(FigureBone.Spine) = Toward(hips, chest);
        int spine = Of(FigureBone.Spine);
        if (spine < 0 || !skeleton.IsUnder(chest, spine)) throw new InvalidDataException($"The skeleton has no spine between {skeleton.Names[hips]} and {skeleton.Names[chest]}: the arms and the legs hang under the same bone");
        if (Of(FigureBone.Neck) < 0)
        {
            int neck = -1;
            foreach (string word in new[] { "neck", "head" })
                for (int b = 0; b < n && neck < 0; b++) if (b != chest && read[b].Word == word && skeleton.IsUnder(b, chest)) neck = word == "neck" ? b : Toward(chest, b);
            // (else the highest thing on the chest that carries no arm)
            if (neck < 0)
                for (int b = 0; b < n; b++)
                    if (skeleton.Parents[b] == chest && !skeleton.IsUnder(found[(int)FigureBone.LeftUpperArm], b) && !skeleton.IsUnder(found[(int)FigureBone.RightUpperArm], b)
                        && (neck < 0 || Height(b) > Height(neck))) neck = b;
            if (neck < 0) throw new InvalidDataException($"The skeleton has no neck or head on {skeleton.Names[chest]}");
            Of(FigureBone.Neck) = neck;
        }
        for (int limb = 0; limb < 4; limb++)
            for (int k = 0; k < 2; k++)
                if (found[limb * 3 + k] == found[limb * 3 + k + 1] || !skeleton.IsUnder(found[limb * 3 + k + 1], found[limb * 3 + k]))
                    throw new InvalidDataException($"The skeleton's {skeleton.Names[found[limb * 3 + k + 1]]} ({(FigureBone)(limb * 3 + k + 1)}) does not hang under {skeleton.Names[found[limb * 3 + k]]} ({(FigureBone)(limb * 3 + k)})");
        return found;

        float Height(int b)
        {
            var feet = skeleton.RestModel[found[(int)FigureBone.LeftFoot]].Translation;
            return System.Numerics.Vector3.Dot(skeleton.RestModel[b].Translation - feet, skeleton.RestModel[chest].Translation - feet);
        }
    }
}
