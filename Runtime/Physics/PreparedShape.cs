using System;
using System.Collections.Generic;
using Brutal.JoltApi;
using Brutal.Numerics;

namespace CodexEngine.Runtime;

/// <summary>
/// A collision shape built ahead of time, on any thread: building a mesh shape's tree is the slow part of adding level
/// geometry, so a streamed cell builds its shapes on a worker and only adds the bodies on the game thread with
/// <see cref="CollisionNode.Add(PreparedShape,bool)"/>. Dispose it once added (the body keeps its own reference)
/// or when the cell is dropped before activation.
/// </summary>
public sealed class PreparedShape : IDisposable
{
    internal Shape Shape;
    bool disposed;
    PreparedShape(Shape shape) => Shape = shape;

    internal static PreparedShape Mesh(ReadOnlySpan<float3> vertices, ReadOnlySpan<IndexedTriangle> triangles)
    {
        using var settings = MeshShapeSettings.Create(vertices, triangles, ReadOnlySpan<PhysicsMaterial>.Empty);
        return new(MeshShape.Create(settings));
    }

    /// <summary>A static triangle mesh in node-local space from flat position (xyz) and index arrays, skipping triangles with less
    /// than <paramref name="minimumArea"/> square metres: Jolt turns degenerate ones into NaN contacts. Null when none is left.</summary>
    public static PreparedShape Mesh(ReadOnlySpan<float> positions, ReadOnlySpan<int> indices, float minimumArea = 1e-4f)
    {
        var vertices = new float3[positions.Length / 3];
        for (int i = 0; i < vertices.Length; i++) vertices[i] = new(positions[3 * i], positions[3 * i + 1], positions[3 * i + 2]);
        var faces = new List<IndexedTriangle>(indices.Length / 3);
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a == b || b == c || a == c) continue;
            var cross = float3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
            if (float3.Dot(cross, cross) < 4 * minimumArea * minimumArea) continue;
            faces.Add(IndexedTriangle.Create((uint)a, (uint)b, (uint)c, 0));
        }
        if (faces.Count == 0) return null;
        return Mesh(vertices, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(faces));
    }

    /// <summary>
    /// The ground as a grid of <paramref name="side"/> by <paramref name="side"/> heights, row after row along x, rows along z, the
    /// first at the node's origin. A cell is cut from (i, j) to (i + 1, j + 1), or <paramref name="turned"/> from (i + 1, j) to (i, j + 1). The solver
    /// keeps the heights packed, within two millimetres of those given.
    /// </summary>
    public static unsafe PreparedShape HeightField(ReadOnlySpan<float> heights, int side, float spacing, bool turned = false)
    {
        if (side < 4 || heights.Length != side * side) throw new ArgumentException($"{heights.Length} heights are no grid of {side} by {side}, at least 4 by 4");
        if (!(spacing > 0)) throw new ArgumentException($"the spacing is {spacing}");
        if (turned)
        {
            // The solver has one diagonal: a quarter turn makes it the other. Its x is then our z, and its z runs against our x.
            var grid = new float[heights.Length];
            for (int q = 0; q < side; q++) for (int p = 0; p < side; p++) grid[q * side + p] = heights[p * side + side - 1 - q];
            using var plain = HeightField(grid, side, spacing);
            return new(RotatedTranslatedShape.Create(new float3((side - 1) * spacing, 0, 0), new floatQuat(0, -.70710678f, 0, .70710678f), plain.Shape));
        }
        fixed (float* first = heights)
        {
            using var settings = HeightFieldShapeSettings.Create(first, float3.Zero, new float3(spacing, 1, spacing), (uint)side, null, ReadOnlySpan<PhysicsMaterial>.Empty);
            settings.SetBitsPerSample(settings.CalculateBitsPerSampleForError(.002f));
            return new(HeightFieldShape.Create(settings));
        }
    }

    /// <summary>How many shapes one <see cref="Placed"/> takes: the solver numbers a compound's parts and their triangles in 32 bits together.</summary>
    public const int MostPlaced = 1024;

    /// <summary>
    /// Shapes made once, standing in many places as one shape: each place holds the same solver shape, not a copy. The shapes given
    /// may be disposed afterwards. A scale below 0 turns one inside out.
    /// </summary>
    public static PreparedShape Placed(ReadOnlySpan<ShapePlace> places)
    {
        if (places.Length is 0 or > MostPlaced) throw new ArgumentException($"{places.Length} places, not 1 to {MostPlaced}");
        // (a compound is of two or more)
        if (places.Length == 1)
        {
            ref readonly var only = ref places[0];
            var (there, how) = Native(in only);
            if (only.Scale == 1) return new(RotatedTranslatedShape.Create(there, how, only.Shape.Live));
            using var sized = Scaled(in only);
            return new(RotatedTranslatedShape.Create(there, how, sized));
        }
        using var settings = StaticCompoundShapeSettings.Create();
        foreach (ref readonly var place in places)
        {
            var (at, turn) = Native(in place);
            if (place.Scale == 1) { settings.AddShape(at, turn, place.Shape.Live, 0); continue; }
            using var scaled = Scaled(in place);
            settings.AddShape(at, turn, scaled, 0);
        }
        return new(settings.CreateShape());

        static (float3, floatQuat) Native(in ShapePlace place)
        {
            var turn = System.Numerics.Quaternion.Normalize(place.Rotation);
            return (new float3(place.Position.X, place.Position.Y, place.Position.Z), new floatQuat(turn.X, turn.Y, turn.Z, turn.W));
        }
        static ScaledShape Scaled(in ShapePlace place) => ScaledShape.Create(place.Shape.Live, new float3(place.Scale, place.Scale, place.Scale));
    }

    /// <summary>One static compound of primitive parts.</summary>
    public static PreparedShape Compound(ReadOnlySpan<CompoundPart> parts) => new(CollisionWorld.CreateCompoundShape(parts));

    public void Dispose() { if (disposed) return; disposed = true; Shape.Dispose(); }
    internal Shape Live => disposed ? throw new ObjectDisposedException(nameof(PreparedShape)) : Shape;
}

/// <summary>A shape made ahead of time and where it stands, for <see cref="PreparedShape.Placed"/>.</summary>
public struct ShapePlace
{
    public PreparedShape Shape;
    public System.Numerics.Vector3 Position;
    public System.Numerics.Quaternion Rotation;
    public float Scale;
}

public static class PreparedShapeExtensions
{
    /// <summary>Adds a static body with a shape prepared off the game thread.</summary>
    public static Collider Add(this CollisionNode node, PreparedShape shape, bool trigger = false) =>
        node.Add(shape.Live, trigger);
}
