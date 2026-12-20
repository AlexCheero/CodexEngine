using System.Reflection;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>What a game sees of the physics: the engine's own types, whatever solver is behind them (Docs/Modularity.md, M1).</summary>
static class PhysicsSurfaceTests
{
    /// <summary>No public or protected member of the runtime names a type of the physics library.</summary>
    [Test]
    public static void NoBackendTypeIsPublic()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var found = new List<string>();
        foreach (var type in typeof(R.CollisionWorld).Assembly.GetTypes().Where(Seen))
        {
            foreach (var used in type.GetInterfaces().Append(type.BaseType).Concat(type.GetGenericArguments().SelectMany(g => g.IsGenericParameter ? g.GetGenericParameterConstraints() : []))) Look(type, "its base or an interface", used);
            foreach (var field in type.GetFields(all)) if (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) Look(type, field.Name, field.FieldType);
            // (a property's and an event's types are their methods')
            foreach (var method in type.GetMembers(all).OfType<MethodBase>().Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly))
            {
                foreach (var parameter in method.GetParameters()) Look(type, method.Name, parameter.ParameterType);
                if (method is MethodInfo info) Look(type, method.Name, info.ReturnType);
            }
        }
        Check.That(found.Count == 0, string.Join("; ", found));

        static bool Seen(Type type) => type.IsNested ? (type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamORAssem) && Seen(type.DeclaringType) : type.IsPublic;
        void Look(Type type, string member, Type used)
        {
            if (used == null) return;
            if (used.HasElementType) { Look(type, member, used.GetElementType()); return; }
            if (used.Namespace?.StartsWith("Brutal", StringComparison.Ordinal) == true) found.Add($"{type.Name}.{member} names {used.FullName}");
            if (used.IsGenericType) foreach (var argument in used.GetGenericArguments()) if (!argument.IsGenericParameter) Look(type, member, argument);
        }
    }

    /// <summary>A mesh added from flat arrays is hit where it stands, on the side its triangles face; one with no area is none.</summary>
    [Test]
    public static void MeshesAreAddedFromFlatArrays()
    {
        using var world = new R.CollisionWorld(new R.CollisionLayerPair(1, 1));
        var node = world.CreateNode("ground");
        node.layer = 1;
        float[] square = [0, 0, 0, 0, 0, 10, 10, 0, 10, 10, 0, 0];
        var ground = node.AddMesh(square, [0, 1, 2, 0, 2, 3]);
        Check.That(ground != null, "a collider");
        node.SetPositionAndRotation(new R.Vector3(0, 2, 0), R.Quaternion.identity);
        var hits = new R.Collider[4];
        int touched = world.OverlapSphereNonAlloc(new R.Vector3(5, 2.1f, 5), .5f, hits, 1 << 1, R.QueryTriggerInteraction.Ignore);
        Check.That(touched >= 1 && hits[0] == ground, $"it is found at its node's place ({touched} hits)");
        Check.That(world.OverlapSphereNonAlloc(new R.Vector3(5, 0, 5), .5f, hits, 1 << 1, R.QueryTriggerInteraction.Ignore) == 0, "and not below it");
        Check.That(node.AddMesh(square, [0, 1, 1, 0, 0, 3]) == null, "triangles without area make no collider");
    }
}
