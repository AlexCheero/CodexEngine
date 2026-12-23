using System.Text.Json;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;
using Vector3 = System.Numerics.Vector3;

public enum RagdollShape : byte { Capsule, Box, Sphere }

/// <summary>One solid part of a limp body, given in its bone's own space.</summary>
public sealed class RagdollPart
{
    /// <summary>The bone it carries. Bones without a part follow the nearest above them that has one.</summary>
    public string Bone = "";
    /// <summary>The bone of the part it hangs on; empty: the first part, which hangs on nothing.</summary>
    public string Parent = "";
    public RagdollShape Shape;
    /// <summary>A capsule's core from end to end; a box's and a sphere's middle is From.</summary>
    public Vector3 From, To;
    public float Radius = .05f;
    /// <summary>A box's sides, along the bone's axes.</summary>
    public Vector3 Size = new(.1f);
    public float Mass = 1;
    /// <summary>The line the part turns about itself on, and the way <see cref="Swing"/> is measured from; both in the bone's space.</summary>
    public Vector3 Twist = Vector3.UnitY, Plane = Vector3.UnitX;
    /// <summary>Degrees from the rest pose: about the line, and the swing about the plane axis and square to it.</summary>
    public float TwistMin = -30, TwistMax = 30, Swing = 40, SwingAcross = 40;
    /// <summary>What a driven joint may pull with at full strength (N·m).</summary>
    public float Torque = 60;
}

/// <summary>What a body is made of when it goes limp: a file (<c>*.ragdoll.json</c>) beside its animations.</summary>
public sealed class RagdollProfile
{
    public const string Extension = ".ragdoll.json";

    public string Note = "";
    /// <summary>Parents before children; the first is the hips.</summary>
    public List<RagdollPart> Parts = new();
    /// <summary>Pairs of bones besides the joined ones whose parts do not touch: hips and head, a chest and its thighs.</summary>
    public List<string[]> Apart = new();

    public static RagdollProfile Parse(string text, string name = "ragdoll")
    {
        try { return JsonSerializer.Deserialize<RagdollProfile>(text, AnimatorFile.Format) ?? throw new InvalidDataException("empty"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or InvalidDataException) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }
    public static RagdollProfile Load(string path) => Parse(File.ReadAllText(path), path);
    public string ToText() => ComponentJson.Text(JsonSerializer.SerializeToNode(this, AnimatorFile.Format));
    public void Save(string path) => PrefabFile.SaveText(path, ToText());

    /// <summary>
    /// A first profile for a skeleton, to set right by hand: a capsule from each named bone to the next below it (or a
    /// hand's breadth on, along the way it came), hung on the nearest named one above, the mass shared out by volume.
    /// </summary>
    public static RagdollProfile Guess(Skeleton skeleton, IReadOnlyList<string> bones, float mass = 75)
    {
        var numbers = bones.Select(skeleton.Find).Order().ToArray();
        var profile = new RagdollProfile();
        float volume = 0;
        foreach (int b in numbers)
        {
            int parent = skeleton.Parents[b];
            while (parent >= 0 && Array.IndexOf(numbers, parent) < 0) parent = skeleton.Parents[parent];
            Vector3 at = skeleton.RestModel[b].Translation, sum = default;
            int below = 0;
            foreach (int c in numbers)
            {
                int up = skeleton.Parents[c];
                while (up > b && Array.IndexOf(numbers, up) < 0) up = skeleton.Parents[up];
                if (up == b) { sum += skeleton.RestModel[c].Translation; below++; }
            }
            Vector3 end;
            if (below > 0) end = sum / below;
            else
            {
                int child = Array.IndexOf(skeleton.Parents.ToArray(), b);
                var way = child >= 0 ? skeleton.RestModel[child].Translation - at : parent >= 0 ? at - skeleton.RestModel[parent].Translation : Vector3.UnitY;
                end = child >= 0 && way.Length() > .03f ? at + way : at + (way.LengthSquared() > 1e-8f ? Vector3.Normalize(way) : Vector3.UnitY) * .12f;
            }
            float length = Math.Max(.04f, Vector3.Distance(at, end)), radius = Math.Clamp(length * .22f, .03f, .14f);
            var local = Vector3.Transform(end, skeleton.RestInverse[b]);
            var line = local.LengthSquared() > 1e-10f ? Vector3.Normalize(local) : Vector3.UnitY;
            float size = MathF.PI * radius * radius * (length + radius * 4 / 3);
            volume += size;
            profile.Parts.Add(new() { Bone = skeleton.Names[b], Parent = parent >= 0 ? skeleton.Names[parent] : "", To = local, Radius = radius, Mass = size, Twist = line, Plane = Vector3.Normalize(BoneTurns.Perpendicular(line)) });
        }
        foreach (var p in profile.Parts) p.Mass = MathF.Round(p.Mass / volume * mass, 2);
        return profile;
    }
}
