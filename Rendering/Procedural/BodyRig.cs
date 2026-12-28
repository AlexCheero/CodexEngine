using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Procedural;

/// <summary>A skeleton the procedural body can pose: its rest pose in model space, the upper-body mask, the spine joint and limbs.</summary>
public sealed class BodyRig
{
    public Matrix[] Rest;
    public bool[] Upper;
    public int Spine;
    public CharacterIkRig Ik;
    /// <summary>What this body can do without its parts running into one another (measured at setup: <see cref="BodyLimits"/>).</summary>
    public BodyLimits Limits { get => Ik.Limits; set => Ik.SetLimits(value); }
    public int Bones => Rest.Length;
    /// <summary>
    /// Which bones go with the head and with each arm, for layers that turn those parts whole: all under the
    /// neck and under each upper arm where the skeleton's parents are known, else the limbs' own groups (made on first use).
    /// </summary>
    public bool[] HeadTree { get { if (headTree == null) Trees(); return headTree; } }
    public bool[] ArmTree0 { get { if (headTree == null) Trees(); return armTree0; } }
    public bool[] ArmTree1 { get { if (headTree == null) Trees(); return armTree1; } }
    bool[] headTree, armTree0, armTree1;
    /// <summary>Each bone's share of a twist or bend spread over the spine: kept here by the layer that works it out, null until then.</summary>
    public float[] SpineShare;

    void Trees()
    {
        var ik = Ik;
        int n = Bones;
        var head = new bool[n];
        var arms = new[] { new bool[n], new bool[n] };
        var parents = ik.Parents;
        bool Under(int bone, int top)
        {
            for (int b = bone, guard = 0; b >= 0 && guard < n; b = parents[b], guard++) if (b == top) return true;
            return false;
        }
        if (parents != null && parents.Length == n)
            for (int i = 0; i < n; i++)
            {
                head[i] = Under(i, ik.Pitch[2][0]);
                for (int s = 0; s < 2 && s < ik.Arms.Length; s++) arms[s][i] = Under(i, ik.Arms[s].Upper[0]);
            }
        else
        {
            foreach (int b in ik.Pitch[2]) head[b] = true;
            for (int s = 0; s < 2 && s < ik.Arms.Length; s++)
            {
                foreach (int b in ik.Arms[s].Upper) arms[s][b] = true;
                foreach (int b in ik.Arms[s].Lower) arms[s][b] = true;
                foreach (int b in ik.Arms[s].End) arms[s][b] = true;
            }
        }
        // (the head last: it says the others are there)
        armTree0 = arms[0]; armTree1 = arms[1];
        headTree = head;
    }
}

/// <summary>Two static hold key poses for a weapon (ready, sighted) over a body's bones, plus the weapon's nodes.</summary>
public sealed class HoldPose
{
    public Matrix[] Ready, Sighted;   // Bones + Nodes entries each
    public int Bones, Nodes;
    /// <summary>How far the support (left) hand's fingers close round a long gun's handguard (0: as authored).</summary>
    public float SupportGrip;
    /// <summary>The gun's muzzle: a socket on one of its nodes (-1: not known).</summary>
    public int MuzzleNode = -1;
    public Matrix MuzzleLocal = Matrix.Identity;

    /// <summary>Where the muzzle is in the hold (model space; between ready and sighted by <paramref name="aim"/>), when the gun's socket is known.</summary>
    public Vector3? Muzzle(float aim) => MuzzleNode < 0 || MuzzleNode >= Nodes ? null
        : Vector3.Lerp((MuzzleLocal * Ready[Bones + MuzzleNode]).Translation, (MuzzleLocal * Sighted[Bones + MuzzleNode]).Translation, aim);
}
