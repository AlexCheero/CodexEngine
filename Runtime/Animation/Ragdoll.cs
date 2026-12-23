namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// A body gone limp after a <see cref="RagdollProfile"/>: started from the pose it had with the speed each part had, read back
/// after every solver step, blended with an animation, or pulled toward one by its joints' motors (a body that braces, or
/// staggers under its own muscles). When it has lain still a moment the physics ends and the pose stays. One object serves
/// body after body of a skeleton; nothing but the first start allocates.
/// Main thread, outside a physics step.
/// </summary>
public sealed class Ragdoll : IDisposable
{
    readonly RagdollProfile profile;
    readonly Skeleton skeleton;
    readonly ushort layer;
    readonly JointedParts parts;
    readonly int[] bone, parent, owner;
    readonly (int A, int B)[] apart;
    /// <summary>Each body in its bone's space, unscaled; the bodies in the world; each bone in its part's body.</summary>
    readonly Matrix4x4[] place, body, carried;
    readonly bool[] driven;
    float quiet;

    public float SettleSpeed = .25f, SettleTime = .8f, TimeLimit = 12;
    /// <summary>How the parts move: their friction and how fast they come to rest.</summary>
    public DynamicBodyMotion Motion = new(false, 1, .7f, .15f, .3f);

    /// <param name="layer">The collision layer its parts are on.</param>
    public Ragdoll(CollisionWorld physics, RagdollProfile profile, Skeleton skeleton, ushort layer)
    {
        this.profile = profile; this.skeleton = skeleton; this.layer = layer;
        int n = profile.Parts.Count;
        if (n == 0) throw new InvalidDataException("a ragdoll without parts");
        parts = new(physics, n);
        bone = profile.Parts.Select(p => skeleton.Find(p.Bone)).ToArray();
        int PartOf(string name) => profile.Parts.FindIndex(p => p.Bone == name) is >= 0 and var i ? i : throw new InvalidDataException($"no ragdoll part on {name}");
        parent = profile.Parts.Select((p, i) => i == 0 ? -1 : PartOf(string.IsNullOrEmpty(p.Parent) ? profile.Parts[0].Bone : p.Parent)).ToArray();
        for (int i = 1; i < n; i++) if (parent[i] >= i) throw new InvalidDataException($"the part {profile.Parts[i].Bone} stands before the one it hangs on");
        apart = profile.Apart.Select(p => p.Length == 2 ? (PartOf(p[0]), PartOf(p[1])) : throw new InvalidDataException("Apart is pairs of bones")).ToArray();
        place = new Matrix4x4[n]; body = new Matrix4x4[n]; driven = new bool[n];
        for (int i = 0; i < n; i++)
        {
            var p = profile.Parts[i];
            var way = p.To - p.From;
            var turn = p.Shape == RagdollShape.Capsule && way.LengthSquared() > 1e-10f ? BoneTurns.Between(Vector3.UnitY, Vector3.Normalize(way)) : Quaternion.Identity;
            place[i] = Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(p.Shape == RagdollShape.Capsule ? (p.From + p.To) * .5f : p.From);
        }
        carried = new Matrix4x4[skeleton.Count]; owner = new int[skeleton.Count];
        for (int b = 0; b < owner.Length; b++)
        {
            int own = Array.IndexOf(bone, b);
            owner[b] = own >= 0 ? own : skeleton.Parents[b] >= 0 ? owner[skeleton.Parents[b]] : 0;
        }
    }

    public int Parts => parts.Count;
    /// <summary>The solver has the parts. Off, and <see cref="Built"/>: it lies as it came to rest.</summary>
    public bool Active => parts.Active;
    public bool Built { get; private set; }
    public float Age { get; private set; }
    /// <summary>The part that carries a bone.</summary>
    public int PartOf(int bone) => owner[bone];
    /// <summary>A part's body, for what this class does not do (water, a push); only while <see cref="Active"/>.</summary>
    public RigidBody Body(int part) => parts[part];
    /// <summary>Where a part is in the world, its shape's middle.</summary>
    public ref readonly Matrix4x4 PlaceOf(int part) => ref body[part];

    /// <summary>
    /// Lets go of the animation. <paramref name="previous"/> is the pose <paramref name="dt"/> seconds earlier: each part goes on
    /// as it was moving between the two (empty: all with <paramref name="velocity"/> alone).
    /// </summary>
    /// <param name="world">Where the model stands, with an even size.</param>
    /// <param name="velocity">Added to every part.</param>
    public void Start(ReadOnlySpan<Matrix4x4> model, in Matrix4x4 world, Vector3 velocity, ReadOnlySpan<Matrix4x4> previous = default, in Matrix4x4 previousWorld = default, float dt = 0)
    {
        parts.Begin();
        Age = quiet = 0;
        float size = new Vector3(world.M11, world.M12, world.M13).Length();
        for (int i = 0; i < parts.Count; i++)
        {
            var p = profile.Parts[i];
            body[i] = Unscaled(place[i], size) * Rigid(model[bone[i]] * world);
            var speed = velocity; var spin = Vector3.Zero;
            var rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(body[i]));
            if (previous.Length > 0 && dt > 0)
            {
                var was = Unscaled(place[i], size) * Rigid(previous[bone[i]] * previousWorld);
                speed += (body[i].Translation - was.Translation) / dt;
                spin = Spin(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(was)), rotation) / dt;
            }
            var shape = p.Shape switch
            {
                RagdollShape.Box => CollisionShape.Box(Runtime.Vector3.FromNumerics(p.Size * (size * .5f))),
                RagdollShape.Sphere => CollisionShape.Sphere(p.Radius * size),
                _ => CollisionShape.Capsule(Math.Max((Vector3.Distance(p.From, p.To) + p.Radius * 2) * size, p.Radius * 2 * size + .01f), p.Radius * size),
            };
            var made = parts.Add(i, shape, body[i].Translation, rotation, p.Mass, layer, speed, Motion);
            if (spin != Vector3.Zero) made.SetAngularVelocity(Runtime.Vector3.FromNumerics(spin));
            // Thrown hard, a limb must not pass through a wall in one step.
            if (speed.LengthSquared() > 36) made.SetContinuous(true);
        }
        foreach (var (a, b) in apart) parts.Apart(a, b);
        for (int i = 1; i < parts.Count; i++)
        {
            var p = profile.Parts[i];
            // The joint's zero is the rest pose: the child's axes there, carried by the parent as it is now.
            var now = Rigid(model[bone[i]] * world); var above = Rigid(model[bone[parent[i]]] * world);
            var rest = Rigid(skeleton.RestModel[bone[i]] * skeleton.RestInverse[bone[parent[i]]]) * above;
            Vector3 line = Vector3.Normalize(p.Twist), plane = BoneTurns.Square(p.Plane, line);
            parts.Join(parent[i], i, now.Translation, Vector3.TransformNormal(line, rest), Vector3.TransformNormal(plane, rest), Vector3.TransformNormal(line, now), Vector3.TransformNormal(plane, now),
                p.TwistMin, p.TwistMax, p.Swing, p.SwingAcross);
        }
        for (int b = 0; b < carried.Length; b++) carried[b] = Matrix4x4.Invert(body[owner[b]], out var back) ? model[b] * world * back : Matrix4x4.Identity;
        Array.Clear(driven);
        Built = true;
    }

    /// <summary>After the solver's step: takes the parts' places, and ends the physics once the body has settled. False: nothing moves any more.</summary>
    public bool Update(float dt)
    {
        if (!Active) return false;
        Age += dt;
        bool asleep = parts.Read(body, out float fastest);
        quiet = fastest < SettleSpeed ? quiet + dt : 0;
        if (!asleep && quiet < SettleTime && Age < TimeLimit) return true;
        Stop();
        return false;
    }

    /// <summary>The bones as the parts carry them, in the space of a model standing at <paramref name="world"/>.</summary>
    public void ToModel(in Matrix4x4 world, Span<Matrix4x4> model)
    {
        if (!Matrix4x4.Invert(world, out var back)) return;
        for (int b = 0; b < carried.Length; b++) model[b] = carried[b] * body[owner[b]] * back;
    }

    /// <summary>Moves an animated pose toward the limp one, each bone by its share of <paramref name="mask"/> (none: all alike).</summary>
    public void BlendInto(in Matrix4x4 world, Span<Matrix4x4> model, float weight, BoneMask mask = null)
    {
        if (!Built || weight <= 0 || !Matrix4x4.Invert(world, out var back)) return;
        for (int b = 0; b < carried.Length; b++)
        {
            float w = Math.Min(1, mask == null ? weight : weight * mask.Weights[b]);
            if (w <= 0) continue;
            var limp = carried[b] * body[owner[b]] * back;
            model[b] = w >= 1 ? limp : BoneTransform.Slerp(BoneTransform.FromMatrix(model[b]), BoneTransform.FromMatrix(limp), w).ToMatrix();
        }
    }

    // ---------------------------------------------------------------- muscles
    /// <summary>
    /// Pulls the joints toward a pose with <paramref name="strength"/> (0 to 1) of each part's <see cref="RagdollPart.Torque"/>.
    /// The body still falls: nothing holds it up but what its legs do. Give it each tick; 0 lets go.
    /// </summary>
    /// <param name="frequency">How stiff the spring is (1/s): 3 a tired body, 10 a tense one.</param>
    public void Drive(ReadOnlySpan<Matrix4x4> model, float strength, float frequency = 6)
    {
        if (!Active) return;
        for (int i = 1; i < parts.Count; i++)
        {
            var joint = parts.Joints[i - 1];
            if (strength <= 0) { if (driven[i]) joint.Drive(0, 1, 0); driven[i] = false; continue; }
            joint.DriveTo(Runtime.Quaternion.FromNumerics(Quaternion.Normalize(Quaternion.Conjugate(Aim(model, parent[i])) * Aim(model, i))));
            joint.Drive(frequency, 1, profile.Parts[i].Torque * Math.Min(1, strength));
            driven[i] = true;
        }
    }
    Quaternion Aim(ReadOnlySpan<Matrix4x4> model, int part) => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(place[part] * Rigid(model[bone[part]])));

    // ---------------------------------------------------------------- blows
    /// <summary>Strikes one part (kg·m/s) at a point; <paramref name="share"/> of the same change of speed goes to the rest.</summary>
    public void Hit(int part, Vector3 impulse, Vector3 point, float share = 0)
    {
        if (!Active) return;
        parts[part].AddImpulse(Runtime.Vector3.FromNumerics(impulse), Runtime.Vector3.FromNumerics(point));
        if (share > 0)
            for (int i = 0; i < parts.Count; i++)
                if (i != part) parts[i].AddImpulse(Runtime.Vector3.FromNumerics(impulse * (share * profile.Parts[i].Mass / profile.Parts[part].Mass)));
        quiet = 0;
    }

    /// <summary>The part whose middle is nearest a point.</summary>
    public int Nearest(Vector3 point)
    {
        int best = 0;
        for (int i = 1; i < body.Length; i++) if (Vector3.DistanceSquared(body[i].Translation, point) < Vector3.DistanceSquared(body[best].Translation, point)) best = i;
        return best;
    }

    /// <summary>
    /// How the body lies, to pick the clip it gets up with and where to stand the model: the hips' place, the way from the hips
    /// to <paramref name="head"/> along the ground, and how far the hips' <paramref name="front"/> (in the hip bone's space) looks up
    /// (1: on its back, -1: on its face).
    /// </summary>
    public void Lying(int head, Vector3 front, out Vector3 hips, out Vector3 toHead, out float faceUp)
    {
        var at = carried[bone[0]] * body[0];
        hips = at.Translation;
        toHead = (carried[head] * body[owner[head]]).Translation - hips;
        toHead.Y = 0;
        toHead = toHead.LengthSquared() > 1e-6f ? Vector3.Normalize(toHead) : Vector3.UnitZ;
        faceUp = Vector3.Normalize(Vector3.TransformNormal(front, at)).Y;
    }

    /// <summary>Takes the parts out of the world; the pose stays as it is.</summary>
    public void Stop() => parts.Stop();
    public void Dispose() => parts.Dispose();

    /// <summary>A bone's place without its size.</summary>
    static Matrix4x4 Rigid(in Matrix4x4 m)
    {
        var made = Matrix4x4.CreateFromQuaternion(BoneTransform.FromMatrix(m).Rotation);
        made.Translation = m.Translation;
        return made;
    }
    static Matrix4x4 Unscaled(Matrix4x4 place, float size) { place.Translation *= size; return place; }

    /// <summary>The turn from one orientation to another as an axis times its angle.</summary>
    static Vector3 Spin(Quaternion from, Quaternion to)
    {
        var turn = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        if (turn.W < 0) turn = Quaternion.Negate(turn);
        var axis = new Vector3(turn.X, turn.Y, turn.Z);
        float sin = axis.Length();
        return sin < 1e-6f ? Vector3.Zero : axis / sin * (2 * MathF.Atan2(sin, turn.W));
    }
}

/// <summary>
/// Carries a body from a pose it was left in (a ragdoll come to rest) into what animates it next: the pose is kept and faded out
/// over the new one, slow at both ends.
/// </summary>
public sealed class PoseHandover
{
    readonly Pose from;
    float seconds, elapsed;

    public PoseHandover(int bones) => from = new Pose(bones);
    public bool Running => elapsed < seconds;

    /// <param name="model">The pose left, in the space the model now stands in (<see cref="Ragdoll.ToModel"/>).</param>
    public void Start(Skeleton skeleton, ReadOnlySpan<Matrix4x4> model, float seconds)
    {
        from.FromModel(skeleton.Parents, model);
        this.seconds = seconds; elapsed = 0;
    }

    /// <summary>Lays what is left of the old pose over the new one.</summary>
    public void Apply(Pose pose, float dt)
    {
        if (!Running) return;
        elapsed += dt;
        float t = Math.Clamp(elapsed / seconds, 0, 1);
        pose.Blend(from, 1 - t * t * (3 - 2 * t));
    }
}
