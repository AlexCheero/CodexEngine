using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// A person posed by rules instead of clips (in the manner of Overgrowth, David Rosen, GDC 2014), on any skeleton with two
/// arms and two legs (<see cref="FigureRig"/>). Each gait has two key poses, contact and passing, mirrored into a four-key
/// loop and sampled with a Catmull-Rom spline. The loop advances with distance travelled, so cadence follows ground speed and
/// idle, walk and run blend on one phase. A run adds a bounce, rise and fall poses come from vertical velocity, a hard landing
/// compresses a spring, the body leans into velocity and acceleration, leg IK places the feet and each supporting foot locks
/// to the ground until toe-off. Over it come the poses of <see cref="FigureInput"/>: aiming, sitting, riding, swimming, holding on.
/// With no <see cref="Probe"/> the feet are not planted.
/// <para>Two calls a frame, <see cref="Observe"/> and <see cref="Pose"/>; neither allocates once warm. One figure poses any
/// number of bodies one after another: what a body keeps is its <see cref="BodyGait"/>. To make clips of it instead, see
/// <see cref="PlaceholderClips"/>.</para>
/// <para>A game adds poses of its own in a derived class: over <see cref="Bones"/> after <see cref="Pose"/>, or between its steps
/// in <see cref="OnArms"/>, <see cref="OnHeld"/>, <see cref="OnPose"/> and <see cref="OnCarried"/>.</para>
/// </summary>
public partial class ProceduralFigure
{
    /// <summary>Casts down at a point (world): from <c>above</c> over <c>above+below</c> metres; returns the hit point and normal.</summary>
    public delegate bool GroundProbe(Vector3 point, float above, float below, out Vector3 hit, out Vector3 normal);
    public GroundProbe Probe;
    Matrix[] movement = [];
    /// <summary>The bones being posed (model space): <see cref="Bones"/>, for a derived figure's steps to change in place.</summary>
    protected Matrix[] final = [];
    public Matrix[] Bones => final;
    /// <summary>The weapon's root this frame, in model space (only when armed).</summary>
    public Matrix Weapon { get; protected set; }
    /// <summary>The weapon's nodes (frame, slide, magazine...) this frame, in model space.</summary>
    public Matrix[] WeaponNodes = [];
    /// <summary>Whether this frame's pose carries the weapon (the hold has blended in).</summary>
    public bool Holding { get; protected set; }

    const int Walk = 1;
    /// <summary>The gait's numbers (<see cref="GaitTuning"/>): every body shares the defaults unless given its own.</summary>
    public GaitTuning Tuning = GaitTuning.Default;
    protected static float Soft(float x, float most) => most <= 0 ? 0 : x <= 0 ? 0 : most * MathF.Tanh(x / most);
    /// <summary>How far the hips turn off the chest's facing toward the way the feet run (degrees).</summary>
    public const float LowerTurn = 38f;
    float bodyLean;
    Vector3 headTurn;

    protected static float Phase(float cycles) => cycles - MathF.Floor(cycles);
    protected static float Ease(float weight) => MathHelper.SmoothStep(0f, 1f, Math.Clamp(weight, 0f, 1f));
    protected static float MoveTowards(float a, float b, float d) => Math.Abs(b - a) <= d ? b : a + MathF.Sign(b - a) * d;
    protected static float DeltaAngle(float a, float b) { float d = (b - a) % 360f; if (d > 180) d -= 360; if (d < -180) d += 360; return d; }
    protected static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * t;

    // ---------------------------------------------------------------- key poses
    /// <summary>One key pose, relative to the rest pose, in the lower body's frame (x right, y up, z backward).</summary>
    struct BodyKey
    {
        public float LeftX, LeftY, LeftForward, LeftPitch, RightX, RightY, RightForward, RightPitch, PelvisX, PelvisY, PelvisRoll, PelvisTwist, Lean;
        public const int Count = 13;
        public float this[int i]
        {
            readonly get => i switch { 0 => LeftX, 1 => LeftY, 2 => LeftForward, 3 => LeftPitch, 4 => RightX, 5 => RightY, 6 => RightForward, 7 => RightPitch,
                8 => PelvisX, 9 => PelvisY, 10 => PelvisRoll, 11 => PelvisTwist, _ => Lean };
            set
            {
                switch (i)
                {
                    case 0: LeftX = value; break; case 1: LeftY = value; break; case 2: LeftForward = value; break; case 3: LeftPitch = value; break;
                    case 4: RightX = value; break; case 5: RightY = value; break; case 6: RightForward = value; break; case 7: RightPitch = value; break;
                    case 8: PelvisX = value; break; case 9: PelvisY = value; break; case 10: PelvisRoll = value; break; case 11: PelvisTwist = value; break;
                    default: Lean = value; break;
                }
            }
        }
        public readonly BodyKey Mirror() => new()
        {
            LeftX = -RightX, LeftY = RightY, LeftForward = RightForward, LeftPitch = RightPitch,
            RightX = -LeftX, RightY = LeftY, RightForward = LeftForward, RightPitch = LeftPitch,
            PelvisX = -PelvisX, PelvisY = PelvisY, PelvisRoll = -PelvisRoll, PelvisTwist = -PelvisTwist, Lean = Lean,
        };
        public static BodyKey Lerp(in BodyKey a, in BodyKey b, float t)
        {
            BodyKey r = default;
            for (int i = 0; i < Count; i++) r[i] = a[i] + (b[i] - a[i]) * t;
            return r;
        }
    }

    // Phase 0 has the left boot under the hip and the right boot passing it; phase 0.25 is the right heel strike.
    // The keys are the tuning's (GaitTuning: WalkPassing, WalkContact, RunPassing, RunContact, Rise, Fall), made into
    // loops again when it changes.
    readonly BodyKey[] walkKeys = new BodyKey[4], runKeys = new BodyKey[4];
    BodyKey riseKey, fallKey;
    GaitTuning keysOf;
    int keysVersion = -1;
    static BodyKey Key(in GaitKeyPose p) => new()
    {
        LeftX = p.LeftX, LeftY = p.LeftY, LeftForward = p.LeftForward, LeftPitch = p.LeftPitch, RightX = p.RightX, RightY = p.RightY, RightForward = p.RightForward,
        RightPitch = p.RightPitch, PelvisX = p.PelvisX, PelvisY = p.PelvisY, PelvisRoll = p.PelvisRoll, PelvisTwist = p.PelvisTwist, Lean = p.Lean,
    };
    static void Loop(BodyKey[] into, BodyKey passing, BodyKey contact) { into[0] = passing; into[1] = contact; into[2] = passing.Mirror(); into[3] = contact.Mirror(); }
    void Keys()
    {
        var t = Tuning;
        if (ReferenceEquals(keysOf, t) && keysVersion == t.Version) return;
        keysOf = t; keysVersion = t.Version;
        Loop(walkKeys, Key(t.WalkPassing), Key(t.WalkContact));
        Loop(runKeys, Key(t.RunPassing), Key(t.RunContact));
        riseKey = Key(t.Rise); fallKey = Key(t.Fall);
    }

    static BodyKey SampleLoop(BodyKey[] keys, float phase)
    {
        float x = Phase(phase) * keys.Length;
        int i = (int)x;
        float t = x - i, t2 = t * t, t3 = t2 * t;
        float w0 = .5f * (-t3 + 2 * t2 - t), w1 = .5f * (3 * t3 - 5 * t2 + 2), w2 = .5f * (-3 * t3 + 4 * t2 + t), w3 = .5f * (t3 - t2);
        int n = keys.Length;
        ref readonly var a = ref keys[(i + n - 1) % n]; ref readonly var b = ref keys[i % n];
        ref readonly var c = ref keys[(i + 1) % n]; ref readonly var d = ref keys[(i + 2) % n];
        BodyKey r = default;
        for (int k = 0; k < BodyKey.Count; k++) r[k] = w0 * a[k] + w1 * b[k] + w2 * c[k] + w3 * d[k];
        return r;
    }

    /// <summary>
    /// A limp's lurch (radians about the body's forward axis): while the hurt leg bears the weight the chest leans out
    /// over it (the way a hurt body unloads the leg), the strongest cue that reads from the front and the back.
    /// </summary>
    float LimpLurch(in BodyGait gait)
    {
        float limp = gait.Limp * Math.Min(1f, gait.GroundBlend);
        if (limp <= 0f) return 0f;
        float side = gait.LimpLeft ? 1f : -1f, phase = gait.Stride;
        float sampled = phase + side * Tuning.LimpHurry * limp / MathHelper.TwoPi * MathF.Sin(phase * MathHelper.TwoPi);
        float stance = .5f + .5f * side * MathF.Cos(sampled * MathHelper.TwoPi);
        // (toward the hurt side, as the hips' PelvisX shift: +X with side +1)
        return -side * Tuning.LimpLurch * limp * stance * stance;
    }

    BodyKey GaitKey(in BodyGait gait, float elapsed, out float strideLength, float phase = float.NaN)
    {
        Keys();
        var tune = Tuning;
        float walk = Math.Min(1f, gait.GroundBlend), run = Math.Clamp(gait.GroundBlend - Walk, 0f, 1f);
        strideLength = gait.StrideLength;
        float reverse = Ease((.18f - gait.Forward) / .36f);
        if (float.IsNaN(phase)) phase = gait.Stride;
        // A limp: the hurt leg's stance (phase 0 for the left, 0.5 for the right) is hurried through, so the weight
        // stays longer on the sound one. side is +1 for a hurt left leg, -1 for the right.
        float limp = gait.Limp * Math.Min(1f, gait.GroundBlend), side = gait.LimpLeft ? 1f : -1f;
        float sampled = limp > 0f ? phase + side * tune.LimpHurry * limp / MathHelper.TwoPi * MathF.Sin(phase * MathHelper.TwoPi) : phase;
        BodyKey Moving(BodyKey[] keys)
        {
            var forward = SampleLoop(keys, sampled);
            return reverse <= 0f ? forward : BodyKey.Lerp(forward, SampleLoop(keys, -sampled), reverse);
        }
        float seed = gait.Seed;
        var idle = new BodyKey { PelvisY = .003f * MathF.Sin(elapsed * 1.7f + seed), PelvisX = .012f * MathF.Sin(elapsed * .43f + seed * 3f),
            PelvisRoll = .02f * MathF.Sin(elapsed * .43f + seed * 3f), Lean = .012f * MathF.Sin(elapsed * 1.7f + seed + .6f) };
        var key = walk > 0f ? BodyKey.Lerp(idle, Moving(walkKeys), walk) : idle;
        if (run > 0f)
        {
            key = BodyKey.Lerp(key, Moving(runKeys), run);
            float hop = Phase(phase * 2f);
            // (down onto the foot and up off it in one smooth swing: the legs give, a body does not bounce like a ball)
            key.PelvisY += run * tune.BounceHeight * -.5f * MathF.Cos(MathHelper.TwoPi * hop);
        }
        if (limp > 0f)
        {
            // The hurt leg swings stiff (less lift at the knee, less roll at the ankle); while it bears the weight the
            // hips drop and roll over it and the chest lurches forward.
            float stance = .5f + .5f * side * MathF.Cos(sampled * MathHelper.TwoPi);
            if (gait.LimpLeft) { key.LeftY *= 1f - .5f * limp; key.LeftPitch *= 1f - .55f * limp; }
            else { key.RightY *= 1f - .5f * limp; key.RightPitch *= 1f - .55f * limp; }
            // (strong enough to read at a glance from the side and the front)
            key.PelvisY -= tune.LimpDrop * limp * stance;
            key.PelvisX += side * tune.LimpShift * limp * stance;
            key.PelvisRoll -= side * tune.LimpRoll * limp * stance;
            key.Lean += tune.LimpLean * limp * stance;
        }
        float unsteady = gait.Unsteady;
        if (unsteady > 0f)
        {
            // Unsteady on the feet (badly hurt, concussed): bent at the knees and hunched, the hips and chest weaving slowly.
            float t = elapsed + seed;
            key.PelvisY -= tune.UnsteadyDrop * unsteady;
            key.PelvisX += unsteady * (tune.UnsteadyWeave * MathF.Sin(t * 1.3f) + .015f * MathF.Sin(t * 3.1f + 1f));
            key.PelvisRoll += unsteady * .05f * MathF.Sin(t * 1.1f + .5f);
            key.PelvisTwist += unsteady * .04f * MathF.Sin(t * .7f + 2f);
            key.Lean += unsteady * (tune.UnsteadyLean + .05f * MathF.Sin(t * .9f));
        }
        float crouch = Ease(gait.Crouch);
        key.LeftY *= 1f - .35f * crouch; key.RightY *= 1f - .35f * crouch; key.PelvisY *= 1f - .6f * crouch;
        float air = Ease(gait.Air);
        if (air > 0f)
        {
            float up = Math.Clamp(gait.Up, 0f, 1f);
            var airKey = BodyKey.Lerp(riseKey, fallKey, MathHelper.SmoothStep(0f, 1f, up));
            float tuck = 1f - Math.Abs(2f * up - 1f);
            airKey.LeftY += .07f * tuck; airKey.RightY += .07f * tuck;
            airKey.LeftForward /= strideLength; airKey.RightForward /= strideLength;
            key = BodyKey.Lerp(key, airKey, air);
        }
        return key;
    }

    // ---------------------------------------------------------------- per-frame integration
    /// <summary>Integrates the gait from where the body is now (velocity from position deltas, air, landing, lean, stride).</summary>
    public void Observe(ref BodyGait gait, in FigureInput pose, double time)
    {
        bool fresh = !gait.Known || gait.Life != pose.Life;
        float dt = fresh ? 0f : (float)(time - gait.Time);
        if (!fresh && dt <= 0f) return;
        var position = pose.Feet;
        var velocity = fresh ? Vector3.Zero : (position - gait.Position) / dt;
        bool nearGround = false; Vector3 hitNormal = Vector3.Up;
        if (!pose.Seated && Probe != null) nearGround = Probe(position, .27f, .18f, out _, out hitNormal);
        bool grounded = pose.Seated || pose.Grounded || (nearGround && Vector3.Dot(velocity, hitNormal) < 1.4f);
        bool shot = !fresh && gait.Shots != pose.Shots;
        if (shot) gait.ShotTime = time;
        // Firing brings the gun up onto the target, aimed or not, and holds it there a moment after the last shot.
        float aim = pose.Armed && (pose.Aiming || shot || (!fresh && time - gait.ShotTime < .75)) ? 1f : 0f;
        if (fresh)
            gait = new BodyGait { Known = true, Life = pose.Life, LowerYaw = pose.Yaw, Forward = 1f, Air = grounded ? 0f : 1f, Aim = aim,
                Crouch = pose.Crouched ? 1f : 0f, FootTime = double.NegativeInfinity, StrideLength = 1.2f, Seed = pose.Seed, Armed = pose.Armed ? 1 : 0, ShotTime = -10 };
        gait.Shots = pose.Shots;
        gait.Position = position;
        gait.Time = time;
        var previousVelocity = gait.Velocity;
        gait.Velocity = Vector3.Lerp(gait.Velocity, velocity, 1f - MathF.Exp(-16f * dt));
        gait.UnsupportedTime = grounded ? 0f : gait.UnsupportedTime + dt;
        bool airborne = !grounded && (gait.UnsupportedTime > .10f || (!nearGround && velocity.Y > 2.2f));
        bool landed = !airborne && gait.Air >= .5f;
        gait.Air = MoveTowards(gait.Air, airborne ? 1f : 0f, dt / (airborne ? .16f : .13f));
        gait.Up = MoveTowards(gait.Up, Math.Clamp(.5f - gait.Velocity.Y / 9f, 0f, 1f), dt * 4f);
        if (landed)
        {
            float impact = Math.Clamp((-previousVelocity.Y - 1.5f) / 7f, 0f, 1f);
            gait.Duck = Math.Max(gait.Duck, impact * .7f);
            gait.DuckVelocity = impact * 1.5f;
        }
        gait.DuckVelocity += -gait.Duck * dt * 120f;
        gait.DuckVelocity *= MathF.Pow(.89f, dt * 120f);
        gait.Duck = Math.Clamp(gait.Duck + gait.DuckVelocity * dt, 0f, 1f);
        gait.Crouch = MoveTowards(gait.Crouch, pose.Crouched ? 1f : 0f, dt / .16f);
        gait.Swim = MoveTowards(gait.Swim, pose.Swim, dt / .35f);
        gait.Limp = MoveTowards(gait.Limp, pose.Limp, dt / .5f);
        if (pose.Limp > .02f) gait.LimpLeft = pose.LimpLeft;
        gait.Unsteady = MoveTowards(gait.Unsteady, pose.Unsteady, dt / .6f);
        gait.SwimPhase += dt * (.55f + .25f * Math.Min(1, MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z) / 2.5f));
        gait.Aim = MoveTowards(gait.Aim, aim, dt / .12f);
        gait.Armed = MoveTowards(gait.Armed, pose.Armed ? 1f : 0f, dt / .2f);
        float speed = MathF.Sqrt(gait.Velocity.X * gait.Velocity.X + gait.Velocity.Z * gait.Velocity.Z);
        bool kneel = pose.Crouched && !pose.Seated && pose.Board <= 0 && !airborne && speed < .4f && !pose.Squat;
        // (on a board the legs do not stride, whatever the speed)
        if (pose.Board > 0) speed = 0;
        gait.Kneel = MoveTowards(gait.Kneel, kneel ? 1f : 0f, dt / (kneel ? .35f : .2f));
        float ground = pose.Seated ? 0 : Math.Min(1f, speed / .85f) + Ease((speed - 3.5f) / 1.4f);
        gait.GroundBlend = MoveTowards(gait.GroundBlend, ground, dt / .15f);
        float heading = MathHelper.ToDegrees(MathF.Atan2(gait.Velocity.X, -gait.Velocity.Z));
        float bearing = DeltaAngle(pose.Yaw, heading);
        // (the hips turn toward a sideways run no further than a waist twists with the chest's own swing on top: 38 degrees)
        float offset = MathF.CopySign(Math.Min(Math.Abs(bearing), Math.Min(LowerTurn, (180f - Math.Abs(bearing)) * .5f)), bearing);
        float moving = pose.Seated ? 0f : Ease(speed / .8f);
        float lower = LerpAngle(gait.LowerYaw, pose.Yaw + offset * moving, 1f - MathF.Exp(-14f * dt));
        gait.LowerYaw = pose.Yaw + Math.Clamp(DeltaAngle(pose.Yaw, lower), -LowerTurn, LowerTurn);
        // (a body laid out turns its legs with it: the hips' own turn toward the travel would twist them about their length)
        if (pose.Laid) gait.LowerYaw = pose.Yaw;
        float direction = MathHelper.ToRadians(DeltaAngle(gait.LowerYaw, heading));
        gait.Forward = MathHelper.Lerp(1f, MathF.Cos(direction), moving);
        gait.Side = MathF.Sin(direction) * moving;
        if (!pose.Seated && pose.Board <= 0 && !airborne)
        {
            float strideLength = Tuning.StrideAt(speed, gait.GroundBlend);
            strideLength *= 1f - Tuning.SideStrideShrink * Math.Abs(gait.Side);
            gait.StrideLength = MathHelper.Lerp(gait.StrideLength, strideLength, 1f - MathF.Exp(-8f * dt));
            gait.Stride = Phase(gait.Stride + dt * speed / gait.StrideLength);
        }
        if (dt > 0f)
        {
            var acceleration = new Vector2(gait.Velocity.X - previousVelocity.X, gait.Velocity.Z - previousVelocity.Z) / dt;
            gait.Acceleration = Vector2.Lerp(gait.Acceleration, acceleration, 1f - MathF.Pow(.95f, dt * 120f));
            float yaw = MathHelper.ToRadians(pose.Yaw);
            var ahead = new Vector2(MathF.Sin(yaw), -MathF.Cos(yaw));
            var velocityLean = new Vector2(gait.Velocity.X, gait.Velocity.Z);
            float along = Vector2.Dot(velocityLean, ahead);
            velocityLean = ahead * along + (velocityLean - ahead * along) * Tuning.StrafeLean;
            var target = pose.Seated || pose.Board > 0 || pose.Hang > 0 || pose.Spread > 0 || pose.Laid ? Vector2.Zero : velocityLean * Tuning.LeanPerSpeed + gait.Acceleration * Tuning.AccelerationLean;
            if (target.LengthSquared() > 16f * 16f) target *= 16f / target.Length();
            float inertia = MathF.Pow(airborne ? .95f : .9f, dt * 120f);
            gait.Tilt = Vector2.Lerp(target, gait.Tilt, inertia);
        }
        const float spring = 24f;
        if (shot) gait.KickVelocity += .9f * 65f * (pose.Recoil > 0 ? pose.Recoil : 1);
        float tangent = gait.KickVelocity + spring * gait.Kick;
        float decay = MathF.Exp(-spring * dt);
        gait.Kick = Math.Min(2f, (gait.Kick + tangent * dt) * decay);
        gait.KickVelocity = (gait.KickVelocity - spring * tangent * dt) * decay;
    }

    // ---------------------------------------------------------------- posing
    /// <summary>
    /// Poses the body into <see cref="Bones"/> (model space: the body at the origin facing -Z). With a hold pose and the
    /// body armed, the upper body carries the weapon (ready or sighted by aim) and both hands stay on it; otherwise the
    /// arms hang and swing with the stride.
    /// </summary>
    /// <param name="elapsed">The clock the idle sway and the springs run on (seconds).</param>
    public void Pose(BodyRig rig, ref BodyGait gait, in FigureInput pose, float elapsed, HoldPose hold = null)
    {
        int n = rig.Bones;
        if (movement.Length < n) { movement = new Matrix[n]; final = new Matrix[n]; }
        var ik = rig.Ik;
        // The fight stance under the guard (below, Stanced): on the feet, not held bent over, and not at a run.
        stance = pose.Ride > 0 || pose.Seated || pose.Swim > 0 || pose.Board > 0 || pose.Laid || hold != null && pose.Armed ? 0
            : Ease(pose.Guard) * (1 - Ease(gait.Crouch)) * (1 - Ease(gait.Air)) * (1 - Math.Clamp((gait.GroundBlend - .8f) / .8f, 0, 1));
        SampleLocomotion(rig, ref gait, pose, elapsed, n);
        float aim = Ease(gait.Aim);
        // A gun up (aimed or fired from the hip): the chest stops swinging with the stride, so the gun (and the hands on it,
        // by IK: CharacterIkRig.Aim, IkHold.Apply) stays on line with the aim, whichever way it is held.
        // Only the stride's bob and the body's forward lean are kept.
        steadied = aim * (hold != null ? Ease(gait.Armed) : GunHold != null && pose.Armed ? 1 : 0);
        if (pose.Ride > 0 || pose.Board > 0 || pose.Hang > 0 || pose.Spread > 0 || pose.Seated) steadied = 0;
        if (steadied > 0) SteadyChest(rig, steadied);
        var follow = Matrix.Invert(rig.Rest[rig.Spine]) * movement[rig.Spine];
        float armed = hold != null ? Ease(gait.Armed) : 0;
        Holding = armed > .5f;
        if (Holding)
        {
            // Aiming moves the arms and turns the chest: the hips keep the stance and the stride gave them. A target off the
            // body's facing swings the gun (and the hands on it, by IK) about the spine's upright axis, not about the firing
            // shoulder alone (that would cross the chest and drag the other hand through it); CharacterIkRig.Aim.
            float turn = pose.OneHand <= 0 ? Math.Clamp(pose.AimTurn, -.6f, .6f) * aim : 0;
            var pivot = movement[rig.Spine].Translation;
            Matrix Hold(int i) => Matrix.Lerp(hold.Ready[i], hold.Sighted[i], aim);
            // Part of a turn off the facing is the chest's: the shoulders come round toward the target, so the support
            // arm is not dragged across the chest (swung by the arms alone, a target 34 degrees to the gun hand's side
            // put the other upper arm 13 cm into the ribs). The hips keep the stance; the arms swing the rest. Aimed with
            // the arms' share first, then the upper body, arms and gun turned whole about the spine by the chest's.
            float chest = turn * AimChestShare;
            turn -= chest;
            for (int i = 0; i < n; i++) final[i] = rig.Upper[i] ? Hold(i) * follow : movement[i];
            foreach (var arm in ik.Arms) foreach (int e in arm.End) final[e] = Hold(e) * follow;
            var muzzle = hold.Muzzle(aim);
            if (muzzle is { } end) muzzle = Vector3.Transform(end, follow);
            var weaponFollow = follow * ik.Aim(final, pose.Pitch - .5f * bodyLean, aim, gait.Kick, hold.SupportGrip > 0 ? 1 : 0, turn, muzzle, pivot);
            ik.Arms[0].Curl(final, hold.SupportGrip);
            if (chest != 0)
            {
                var twist = Around(pivot, Matrix.CreateRotationY(chest));
                for (int i = 0; i < n; i++) if (rig.Upper[i]) final[i] *= twist;
                foreach (var arm in ik.Arms) foreach (int e in arm.End) if (!rig.Upper[e]) final[e] *= twist;
                weaponFollow *= twist;
            }
            Weapon = Hold(n) * weaponFollow;
            if (WeaponNodes.Length < hold.Nodes) WeaponNodes = new Matrix[hold.Nodes];
            for (int i = 0; i < hold.Nodes; i++) WeaponNodes[i] = Hold(n + i) * weaponFollow;
        }
        else
        {
            Array.Copy(movement, final, n);
            ik.Look(final, pose.Pitch * .5f);
            SwingArms(rig, gait);
            if (pose.Punch > 0 && pose.Punch < .7f) Box(rig, pose.Punch, pose.PunchHand, pose.PunchOut);
            OnArms(rig, gait, pose);
            Weapon = default;
        }
        if (Holding) OnHeld(rig, gait, pose);
        if (pose.Ride > 0) Ride(rig, pose);
        if (Holding && pose.OneHand > 0) OneHanded(rig, pose, hold, aim);
        if (pose.Hang > 0 || pose.Spread > 0) Chute(rig, pose);
        if (pose.Board > 0) OnBoard(rig, pose);
        if (pose.HandHold != Vector2.Zero || pose.FootHold != Vector2.Zero) Holds(rig, pose);
        if (pose.HandsUp > 0 || pose.HandsBehind > 0) Yield(rig, pose);
        OnPose(rig, gait, pose);
        SteadyHead(ik);
        float swim = Ease(gait.Swim);
        if (swim > 0) Swim(rig, gait, swim);
        // A gun without hold poses for this skeleton: put in its hands by IK, after everything else.
        if (GunHold != null && hold == null && pose.Armed)
        {
            Weapon = GunHold.Apply(rig, final, pose.Pitch, aim, gait.Kick);
            Holding = true;
            if (WeaponNodes.Length > 0) WeaponNodes = [];
            OnCarried(rig, gait, pose);
        }
        if (Holding && pose.Blind > 0 && pose.OneHand <= 0 && pose.Ride <= 0) BlindArms(rig, gait, pose, hold);
    }

    /// <summary>A derived figure's own poses of empty hands: after the arms' swing, before anything the body sits on or holds.</summary>
    protected virtual void OnArms(BodyRig rig, in BodyGait gait, in FigureInput pose) { }
    /// <summary>The same with a weapon carried by a hold pose (<see cref="Weapon"/>, <see cref="WeaponNodes"/> and the hands on it are placed).</summary>
    protected virtual void OnHeld(BodyRig rig, in BodyGait gait, in FigureInput pose) { }
    /// <summary>After every pose of the input but swimming, before the head is steadied.</summary>
    protected virtual void OnPose(BodyRig rig, in BodyGait gait, in FigureInput pose) { }
    /// <summary>After a weapon was put in the hands by IK (<see cref="GunHold"/>).</summary>
    protected virtual void OnCarried(BodyRig rig, in BodyGait gait, in FigureInput pose) { }

    /// <summary>
    /// Unarmed arms, as a pendulum from the shoulder: the upper arm swings fore and aft against the legs (a little at a
    /// walk, well forward and back at a run), the elbow bent by the gait (nearly straight standing, a right angle and a
    /// little more running) and the forearm carrying on from it, the wrist straight in its line with the palm toward the
    /// body and the fingers loosely closed (a fist at a run). The hands come in toward the middle as they swing forward.
    /// Crouched, the elbows bend more and the hands stay in front of the thighs.
    /// </summary>
    void SwingArms(BodyRig rig, in BodyGait gait)
    {
        var ik = rig.Ik;
        float walk = Math.Min(1f, gait.GroundBlend), run = Math.Clamp(gait.GroundBlend - Walk, 0f, 1f);
        float air = Ease(gait.Air);
        float crouch = Ease(gait.Crouch) * (1 - Ease(gait.Swim));
        // Forward as the chest faces (the chest leans and twists with the gait; the arms swing in its frame).
        // (The spine bone's own axes are not the body's: its turn from the rest pose is.)
        var chest = Matrix.Invert(rig.Rest[rig.Spine]) * final[rig.Spine];
        // (... and only partly its turn against the hips: the arms swing fore and aft along the way the body goes, the
        // shoulders turning under them; swung along the turned chest, the hand at its furthest forward went across the body)
        // (crouched, the forearms are carried before the chest and go where it turns)
        var chestForward = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, chest) * new Vector3(MathHelper.Lerp(.35f, 1, crouch), .35f, 1));
        var chestUp = Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, chest));
        for (int a = 0; a < ik.Arms.Length; a++)
        {
            var arm = ik.Arms[a];
            var shoulder = final[arm.Upper[0]].Translation;
            float side = MathF.Sign(rig.Rest[arm.Upper[0]].M41);
            if (side == 0) side = a == 0 ? -1 : 1;
            // Each arm against its own leg: the left arm furthest forward as the right heel strikes (phase 0.25), the right
            // as the left does (0.75), each hand passing its thigh while that leg stands under the body. (A quarter of a
            // stride early, as it was, the hand came forward with its own thigh and had to go wide round it.)
            float swing = MathF.Sin((gait.Stride + (a == 0 ? 0 : .5f)) * MathHelper.TwoPi);
            // The upper arm's angle forward from hanging, and the elbow's bend (radians).
            // (crouched, the forearms are held forward over the thighs: hanging, they would hang through them)
            var tune = Tuning;
            float angle = swing * (walk * tune.ArmSwingWalk + run * tune.ArmSwingRun) * (1 - .5f * crouch) + tune.ArmRunForward * run + .3f * crouch + .15f * air;
            float bend = tune.ElbowBend + walk * tune.ElbowBendWalk + run * tune.ElbowBendRun * (1 - .5f * crouch) + crouch * 1.2f + air * .5f + swing * (.12f * walk + .18f * run);
            bend = Math.Min(bend, 2.1f);
            // The upper arm out from the side a little (more in the air), then the forearm bent forward from it.
            var down = -chestUp;
            var forward = Vector3.Normalize(chestForward - chestUp * Vector3.Dot(chestForward, chestUp));
            var outward = Vector3.Normalize(Vector3.Cross(chestUp, forward)) * -side;   // toward the arm's own side
            // Out from the side as far as this body's arm needs to clear its ribs and hip (BodyLimits.ArmOut, measured with
            // its colliders; held to what still looks like a hanging arm), more in the air.
            float clear = Math.Clamp(rig.Limits.ArmOut * .3f, .05f, .1f) + .08f * crouch;
            var upper = Vector3.Normalize(down * MathF.Cos(angle) + forward * MathF.Sin(angle) + outward * (clear + .25f * air));
            var lower = Vector3.Normalize(down * MathF.Cos(angle + bend) + forward * MathF.Sin(angle + bend)
                - outward * (tune.ArmSwingIn * Math.Max(0, swing) * (walk * .5f + run) * (1 - crouch)) + outward * (.06f * crouch));
            var elbow = shoulder + upper * arm.UpperLength;
            var hand = elbow + lower * arm.LowerLength * .97f;
            // The wrist straight along the forearm, the palm toward the body's middle.
            var palm = Vector3.Normalize(-outward - lower * Vector3.Dot(-outward, lower));
            var goal = arm.Oriented(final[arm.End[0]], lower, palm);
            goal.Translation = hand;
            // (crouched, the forearms are held over the thighs and keep clear of them like any free hand)
            // The elbow behind the line from shoulder to hand and a little out; with the hand up before the shoulder (a
            // run's forward swing) that line runs forward, and the elbow hangs under it. (Asked only "back", it had no
            // way to point there and flipped up over the shoulder.)
            ik.Reach(final, a, goal, Vector3.Normalize(-forward * .6f + down + outward * .25f), crouch > .5f ? LimbUse.Natural : LimbUse.Loose);
            arm.Curl(final, .25f + tune.RunFist * run + .2f * crouch);   // fingers loosely closed; a loose fist running
        }
    }

    protected static Matrix FromTo(Vector3 a, Vector3 b)
    {
        float c = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (c < -.9999f) return Matrix.CreateFromAxisAngle(Vector3.Normalize(CharacterIkRig.Limb.Perpendicular(a)), MathHelper.Pi);
        return Matrix.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1f + c)));
    }

    void SampleLocomotion(BodyRig avatar, ref BodyGait gait, in FigureInput pose, float elapsed, int bones)
    {
        var rig = avatar.Ik;
        var rest = avatar.Rest;
        Array.Copy(rest, movement, bones);
        var key = GaitKey(gait, elapsed, out float stride);
        var leftLeg = rig.Legs[0]; var rightLeg = rig.Legs[1];
        var hips = (rest[leftLeg.Upper[0]].Translation + rest[rightLeg.Upper[0]].Translation) * .5f;
        var pelvis = Around(hips, Matrix.CreateRotationY(key.PelvisTwist + StanceHips * stance) * Matrix.CreateRotationZ(key.PelvisRoll));
        pelvis.Translation += new Vector3(key.PelvisX, key.PelvisY, 0f);
        var tilt = new Vector3(gait.Tilt.X, 0f, gait.Tilt.Y);
        tilt = Vector3.TransformNormal(tilt, Matrix.CreateRotationY(MathHelper.ToRadians(gait.LowerYaw)));
        float lean = MathHelper.ToRadians(tilt.Length());
        bodyLean = -tilt.Z + MathHelper.ToDegrees(key.Lean);
        var footShift = Vector3.Zero;
        if (lean > 1e-4f)
        {
            float floor = Math.Min(rest[leftLeg.End[0]].M42, rest[rightLeg.End[0]].M42) - .08f;
            var tilting = Around(new Vector3(hips.X, floor, hips.Z), Matrix.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.Up, tilt)), lean));
            pelvis *= tilting;
            footShift = Vector3.Transform(hips, tilting) - hips;
            footShift = new Vector3(footShift.X, 0f, footShift.Z) * .4f;
        }
        var tune = Tuning;
        var headTarget = new Vector3(MathHelper.ToRadians(.5f * bodyLean) * .8f, tune.ShoulderSwing * key.PelvisTwist * tune.HeadCounter,
            -(.25f * key.PelvisRoll - MathHelper.ToRadians(tilt.X)) * .8f);
        if (gait.Known)
        {
            float dt = Math.Clamp(elapsed - gait.HeadTime, 0f, .1f);
            gait.HeadTime = elapsed;
            int steps = (int)MathF.Ceiling(dt * 120f);
            float h = steps > 0 ? dt / steps : 0f, omega = MathHelper.TwoPi * tune.HeadSpringHz;
            for (int s = 0; s < steps; s++)
            {
                gait.HeadTurnVelocity += (omega * omega * (headTarget - gait.HeadTurn) - 2f * tune.HeadSpringDamping * omega * gait.HeadTurnVelocity) * h;
                gait.HeadTurn += gait.HeadTurnVelocity * h;
            }
            headTurn = gait.HeadTurn;
        }
        else headTurn = headTarget;
        for (int i = 0; i < bones; i++) movement[i] *= pelvis;
        var spine = movement[avatar.Spine].Translation;
        var chest = Around(spine, Matrix.CreateFromAxisAngle(Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, pelvis)), -(1f + tune.ShoulderSwing) * key.PelvisTwist - StanceChest * stance) *
            Matrix.CreateRotationZ(-.75f * key.PelvisRoll + LimpLurch(gait)) * Matrix.CreateRotationX(-key.Lean));
        for (int i = 0; i < bones; i++) if (avatar.Upper[i]) movement[i] *= chest;
        float crouch = Math.Clamp(Ease(gait.Crouch) + .55f * Math.Max(0f, gait.Duck), 0f, 1f);
        if (crouch > 0f) rig.Crouch(movement, bones, avatar.Upper, crouch);
        float narrow = (Math.Min(1f, gait.GroundBlend) * tune.WalkNarrow + Math.Clamp(gait.GroundBlend - Walk, 0f, 1f) * tune.RunNarrow) * (1f - .35f * Ease(gait.Crouch));
        key.LeftX -= rest[leftLeg.End[0]].M41 * narrow;
        key.RightX -= rest[rightLeg.End[0]].M41 * narrow;
        var leftFoot = FootKey(rest[leftLeg.End[0]], key.LeftX, key.LeftY, key.LeftForward * stride, key.LeftPitch);
        var rightFoot = FootKey(rest[rightLeg.End[0]], key.RightX, key.RightY, key.RightForward * stride, key.RightPitch);
        leftFoot = Stanced(leftFoot, leftLeg.Side); rightFoot = Stanced(rightFoot, rightLeg.Side);
        leftFoot.Translation += footShift; rightFoot.Translation += footShift;
        {
            float apart = rightFoot.M41 - leftFoot.M41, gap = avatar.Limits.AnkleGap * (1 - Math.Clamp((MathF.Abs(rightFoot.M43 - leftFoot.M43) - .2f) / .2f, 0, 1));
            if (apart < gap) { leftFoot.M41 -= (gap - apart) * .5f; rightFoot.M41 += (gap - apart) * .5f; }
        }
        float need = Math.Max(HipDrop(leftLeg, leftFoot), HipDrop(rightLeg, rightFoot)), drop = need;
        if (gait.GroundBlend > 0f)
        {
            // (what this phase needs, eased with what the phases just before and after it need: no dent in the head's path
            // at the one frame a leg is longest)
            var now = gait;
            float Needed(float phase)
            {
                var beside = GaitKey(now, elapsed, out _, phase);
                return Math.Max(
                    HipDrop(leftLeg, FootKey(rest[leftLeg.End[0]], beside.LeftX - rest[leftLeg.End[0]].M41 * narrow + footShift.X, beside.LeftY, beside.LeftForward * stride - footShift.Z, beside.LeftPitch)),
                    HipDrop(rightLeg, FootKey(rest[rightLeg.End[0]], beside.RightX - rest[rightLeg.End[0]].M41 * narrow + footShift.X, beside.RightY, beside.RightForward * stride - footShift.Z, beside.RightPitch)));
            }
            need = .4f * need + .2f * (Needed(gait.Stride - .045f) + Needed(gait.Stride + .045f)) + .1f * (Needed(gait.Stride - .09f) + Needed(gait.Stride + .09f));
            // (a stride longer than the legs sinks the hips only a little: the foot falls short of its mark instead)
            need = Soft(need, tune.StrideDrop);
            drop = need;
        }
        if (gait.GroundBlend > 0f)
            for (int k = 0; k < 8; k++)
            {
                var sample = GaitKey(gait, elapsed, out _, k / 8f);
                drop = Math.Max(drop, Math.Max(
                    HipDrop(leftLeg, FootKey(rest[leftLeg.End[0]], sample.LeftX - rest[leftLeg.End[0]].M41 * narrow + footShift.X, sample.LeftY, sample.LeftForward * stride - footShift.Z, sample.LeftPitch)),
                    HipDrop(rightLeg, FootKey(rest[rightLeg.End[0]], sample.RightX - rest[rightLeg.End[0]].M41 * narrow + footShift.X, sample.RightY, sample.RightForward * stride - footShift.Z, sample.RightPitch))));
            }
        // Only as much of a drop as the stride needs now, and a little of the deepest: a run that drops the hips for its
        // longest reach all the time looks seated.
        drop = Math.Min(.09f + .11f * Ease(gait.Crouch), need + (drop - need) * tune.StepDropSteadiness * .2f) + StanceSink * stance;
        for (int i = 0; i < bones; i++) movement[i].M42 -= drop;
        float kneel = Ease(gait.Kneel) * (1f - Ease(gait.Air));
        var rightPole = Vector3.Forward;
        if (kneel > 0f) Kneel(avatar, rest, kneel, bones, ref leftFoot, ref rightFoot, ref rightPole);
        leftLeg.Solve(movement, leftFoot, Vector3.Forward);
        rightLeg.Solve(movement, rightFoot, rightPole);
        // The kneeling leg's foot lies back along the ground behind its knee, its toes on the ground and not in it.
        if (kneel > 0 && rightLeg.Sunk(movement) is > .005f and var sunk) { rightFoot.M42 += sunk; rightLeg.Solve(movement, rightFoot, rightPole); }
        var forwardFeet = new Vector2(leftFoot.M43 - rest[leftLeg.End[0]].M43, rightFoot.M43 - rest[rightLeg.End[0]].M43);
        if (!gait.Known || Probe == null) return;
        PoseFeet(avatar, ref gait, pose, bones, forwardFeet);
    }

    /// <summary>
    /// The fight stance (0..1 this frame, from <see cref="FigureInput.Guard"/>): the left foot ahead and the right one back
    /// and turned out (metres, radians), the hips turned a little off the other and sunk on bent knees, the chest turned
    /// part of the way back to face them. Under the gait: stepping in the guard shuffles about these places, and a body
    /// that raises its guard steps into them.
    /// </summary>
    float stance;
    const float StanceLead = .15f, StanceRear = .18f, StanceWide = .035f, StanceLeadYaw = -.15f, StanceRearYaw = -.6f;
    const float StanceHips = -.24f, StanceChest = -.12f, StanceSink = .015f;

    /// <summary>A foot's place in the fight stance (<paramref name="side"/> under zero: the left, the lead).</summary>
    Matrix Stanced(Matrix foot, float side)
    {
        if (stance <= 0) return foot;
        bool lead = side < 0;
        var at = foot.Translation;
        foot *= Around(at, Matrix.CreateRotationY((lead ? StanceLeadYaw : StanceRearYaw) * stance));
        foot.Translation = at + new Vector3(lead ? -StanceWide : StanceWide, 0, lead ? -StanceLead : StanceRear) * stance;
        return foot;
    }

    /// <summary>How far this frame's chest was held steady for a gun (<see cref="SteadyChest"/>): the head's counter-turn
    /// against the chest's swing goes with it.</summary>
    float steadied;

    /// <summary>
    /// Takes the stride's swing out of the upper body (weighted by <paramref name="weight"/>): the chest's twist and roll
    /// against the hips (and a strafe's or limp's sideways lean) and the side-to-side sway of the shoulders. Kept: the
    /// forward lean and pitch (the aim allows for them) and the bob up and down, forward and back.
    /// </summary>
    void SteadyChest(BodyRig rig, float weight)
    {
        var restSpine = rig.Rest[rig.Spine];
        var full = Matrix.Invert(restSpine) * movement[rig.Spine];
        var ahead = Vector3.TransformNormal(Vector3.Forward, full);
        float pitch = MathF.Atan2(ahead.Y, MathF.Sqrt(ahead.X * ahead.X + ahead.Z * ahead.Z));
        var at = movement[rig.Spine].Translation;
        at.X = restSpine.M41;
        var steady = Matrix.CreateTranslation(-restSpine.Translation) * Matrix.CreateRotationX(pitch) * Matrix.CreateTranslation(at);
        var correction = Matrix.Invert(full) * SkinnedPose.BlendPlace(full, steady, weight);
        for (int i = 0; i < rig.Bones; i++) if (rig.Upper[i]) movement[i] *= correction;
        foreach (var arm in rig.Ik.Arms) foreach (int e in arm.End) if (!rig.Upper[e]) movement[e] *= correction;
    }

    void SteadyHead(CharacterIkRig rig)
    {
        var neck = rig.Pitch[2];
        float swing = 1 - steadied;
        var turn = Around(final[neck[0]].Translation, Matrix.CreateRotationY(headTurn.Y * swing) * Matrix.CreateRotationZ(headTurn.Z * swing) * Matrix.CreateRotationX(headTurn.X));
        foreach (int i in neck) final[i] *= turn;
    }

    void Kneel(BodyRig avatar, Matrix[] rest, float weight, int bones, ref Matrix leftFoot, ref Matrix rightFoot, ref Vector3 rightPole)
    {
        var rig = avatar.Ik;
        var leftLeg = rig.Legs[0]; var rightLeg = rig.Legs[1];
        var hips = (movement[leftLeg.Upper[0]].Translation + movement[rightLeg.Upper[0]].Translation) * .5f;
        float ground = Math.Min(rest[leftLeg.End[0]].M42, rest[rightLeg.End[0]].M42) - .08f;
        float hipHeight = ground + rightLeg.UpperLength + .07f;
        var shift = new Vector3(0f, (hipHeight - hips.Y) * weight, .06f * weight);
        for (int i = 0; i < bones; i++) movement[i].Translation += shift;
        var spine = movement[avatar.Spine].Translation;
        var upright = Around(spine, Matrix.CreateRotationX(.22f * weight));
        for (int i = 0; i < bones; i++) if (avatar.Upper[i]) movement[i] *= upright;
        var rightHip = movement[rightLeg.Upper[0]].Translation;
        var knee = new Vector3(rightHip.X + .02f, ground + .07f, rightHip.Z + .04f);
        var kneeling = rest[rightLeg.End[0]] * Around(rest[rightLeg.End[0]].Translation, Matrix.CreateRotationX(-1.05f));
        kneeling.Translation = knee + new Vector3(0f, .09f, rightLeg.LowerLength * .94f);
        var leftHip = movement[leftLeg.Upper[0]].Translation;
        var planted = rest[leftLeg.End[0]];
        planted.Translation = new Vector3(leftHip.X - .03f, planted.M42, leftHip.Z - .42f);
        leftFoot = SkinnedPose.BlendPlace(leftFoot, planted, weight);
        rightFoot = SkinnedPose.BlendPlace(rightFoot, kneeling, weight);
        rightPole = Vector3.Normalize(Vector3.Lerp(Vector3.Forward, Vector3.Down, weight));
    }

    static Matrix FootKey(Matrix rest, float x, float y, float forward, float pitch)
    {
        var foot = Matrix.CreateRotationX(pitch);
        var pivot = rest.Translation + new Vector3(0f, -.06f, pitch < 0f ? -.11f : .03f);
        var turned = rest * Around(pivot, foot);
        turned.Translation += new Vector3(x, y, -forward);
        return turned;
    }

    protected static Matrix Around(Vector3 pivot, Matrix rotation)
    {
        rotation.Translation = pivot - Vector3.TransformNormal(pivot, rotation);
        return rotation;
    }
}
