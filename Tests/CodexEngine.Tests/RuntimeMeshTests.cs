using System.Numerics;
using Foundry.Content;

namespace CodexEngine.Tests;

/// <summary>Breaking and thinning meshes: what comes out is closed, of the right volume and made of the source's own vertices.</summary>
static class RuntimeMeshTests
{
    /// <summary>An ellipsoid of rings and segments, one vertex a place, or vertices of its own for each face.</summary>
    static (Vector3[] Points, int[] Indices) Ball(int rings, int segments, Vector3 radius)
    {
        var points = new List<Vector3> { new(0, radius.Y, 0) };
        for (int r = 1; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                float a = MathF.PI * r / rings, b = MathF.Tau * s / segments;
                points.Add(new Vector3(MathF.Sin(a) * MathF.Cos(b), MathF.Cos(a), MathF.Sin(a) * MathF.Sin(b)) * radius);
            }
        points.Add(new(0, -radius.Y, 0));
        int At(int r, int s) => 1 + (r - 1) * segments + s % segments;
        var indices = new List<int>();
        for (int s = 0; s < segments; s++)
        {
            indices.AddRange([0, At(1, s + 1), At(1, s)]);
            for (int r = 1; r < rings - 1; r++) indices.AddRange([At(r, s), At(r, s + 1), At(r + 1, s), At(r, s + 1), At(r + 1, s + 1), At(r + 1, s)]);
            indices.AddRange([points.Count - 1, At(rings - 1, s), At(rings - 1, s + 1)]);
        }
        return (points.ToArray(), indices.ToArray());
    }

    static (Vector3[] Points, int[] Indices) Box(Vector3 min, Vector3 max)
    {
        var p = new Vector3[8];
        for (int i = 0; i < 8; i++) p[i] = new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
        return (p, [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5]);
    }

    static float[] Flat(Vector3[] points) => points.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();

    static Geometry Mesh(Vector3[] points, int[] indices, params DrawSurface[] surfaces)
    {
        var centre = points.Aggregate(Vector3.Zero, (a, b) => a + b) / points.Length;
        return new(Flat(points), Flat(points.Select(p => Vector3.Normalize(p - centre)).ToArray()), points.SelectMany(_ => new float[] { 1, 0, 0, 1 }).ToArray(),
            points.SelectMany(p => new[] { p.X, p.Y }).ToArray(), points.Select(_ => 0xff8040ffu).ToArray(), indices, surfaces.Length > 0 ? surfaces : [new DrawSurface(0, indices.Length, "skin", .5f)]);
    }

    static double Volume(Func<int, Vector3> corner, int count)
    {
        double sum = 0;
        for (int i = 0; i < count; i += 3) sum += Vector3.Dot(corner(i), Vector3.Cross(corner(i + 1), corner(i + 2))) / 6.0;
        return sum;
    }

    /// <summary>The areas of a closed surface, as vectors, add up to nothing.</summary>
    static Vector3 Area(Func<int, Vector3> corner, int count)
    {
        var sum = Vector3.Zero;
        for (int i = 0; i < count; i += 3) sum += Vector3.Cross(corner(i + 1) - corner(i), corner(i + 2) - corner(i)) * .5f;
        return sum;
    }

    static Func<int, Vector3> Corners(Geometry g) => i => new(g.Positions[g.Indices[i] * 3], g.Positions[g.Indices[i] * 3 + 1], g.Positions[g.Indices[i] * 3 + 2]);

    // ---------------------------------------------------------------- breaking
    [Test]
    public static void PiecesFillTheWhole()
    {
        var shapes = new (string Name, (Vector3[] Points, int[] Indices) Mesh)[]
        {
            ("a box", Box(new(-1, 0, -.5f), new(1, 3, .5f))), ("a box off the middle", Box(new(4, 5, 6), new(6, 6, 9))), ("a ball", Ball(12, 18, new(1, 1.5f, .8f))),
        };
        foreach (var (name, (points, indices)) in shapes)
            for (int seed = 1; seed <= 4; seed++)
            {
                var mesh = Mesh(points, indices);
                var min = points.Aggregate(Vector3.Min); var max = points.Aggregate(Vector3.Max);
                var seeds = MeshFracture.StratifiedSeeds(min, max, 3 + seed * 3, seed % 3, seed);
                Check.That(seeds.All(s => s == Vector3.Clamp(s, min, max)) && seeds.SequenceEqual(MeshFracture.StratifiedSeeds(min, max, 3 + seed * 3, seed % 3, seed)), "seeds lie in the box and are the same each time");
                var pieces = MeshFracture.Fracture(mesh, seeds, "inside", 2);
                double whole = Volume(Corners(mesh), indices.Length);
                Check.That(whole > 0 && pieces.Length > 2, "there are pieces");
                Check.Near((float)(pieces.Sum(p => (double)p.Volume) / whole), 1, 2e-3f, $"{name}, {seed}: the pieces' volumes");
                foreach (var piece in pieces)
                {
                    var g = piece.Mesh;
                    var corner = Corners(g);
                    Check.Near((float)Volume(corner, g.Indices.Length), piece.Volume, 1e-3f * (float)whole, "a piece's surface faces outward and holds its volume");
                    Check.That(Area(corner, g.Indices.Length).Length() < 5e-3f, $"{name}, {seed}: a piece is not closed");
                    Check.That(g.Surfaces.Length == 2 && g.Surfaces[0].Texture == "skin" && g.Surfaces[0].Cutoff == .5f && g.Surfaces[1].Texture == "inside" && g.Surfaces[0].Start == 0
                        && g.Surfaces[1].Start == g.Surfaces[0].Count && g.Surfaces[0].Count + g.Surfaces[1].Count == g.Indices.Length, "the source's surface and one of cuts");
                    // Its middle is where the origin is: the first moment about it is nothing.
                    var moment = Vector3.Zero;
                    for (int i = 0; i < g.Indices.Length; i += 3) moment += (corner(i) + corner(i + 1) + corner(i + 2)) * Vector3.Dot(corner(i), Vector3.Cross(corner(i + 1), corner(i + 2))) / 24;
                    Check.That(moment.Length() < 2e-3f * piece.Volume + 1e-4f, "the origin is the middle of its volume");
                    // All of it is nearer its own seed than any other.
                    int own = Enumerable.Range(0, seeds.Length).MinBy(s => Vector3.DistanceSquared(seeds[s], piece.Center));
                    for (int i = 0; i < g.Indices.Length; i++)
                    {
                        var p = corner(i) + piece.Center;
                        Check.That(Vector3.Distance(p, seeds[own]) <= seeds.Min(s => Vector3.Distance(p, s)) + 1e-3f && p == Vector3.Clamp(p, min - new Vector3(1e-3f), max + new Vector3(1e-3f)), "a piece keeps to its cell");
                    }
                    Check.That(piece.Hull.Length >= 4 && g.Colors.Length == g.Indices.Length, "it has a hull");
                    for (int i = 0; i < g.Normals.Length; i += 3) Check.Near(new Vector3(g.Normals[i], g.Normals[i + 1], g.Normals[i + 2]).Length(), 1, 1e-3f, "normals are units");
                }
            }
    }

    [Test]
    public static void OneSeedLeavesTheMeshWhole()
    {
        var (points, indices) = Box(Vector3.Zero, Vector3.One);
        var mesh = Mesh(points, indices, new DrawSurface(0, 18, "a", 0), new DrawSurface(18, 18, "b", 0));
        var piece = MeshFracture.Fracture(mesh, [new(.2f, .2f, .2f)], "in").Single();
        Check.That(piece.Mesh.Surfaces.Length == 3 && piece.Mesh.Surfaces[0].Count == 18 && piece.Mesh.Surfaces[1].Count == 18 && piece.Mesh.Surfaces[2].Count == 0, "both surfaces, and no cut");
        Check.That((piece.Center - new Vector3(.5f)).Length() < 1e-5f, "about its middle");
        Check.That(piece.Mesh.Colors[0] == 0xff8040ffu, "with its colours");
        // A seed whose cell the mesh does not reach gives no piece; two at one place cut nothing.
        Check.That(MeshFracture.Fracture(mesh, [new(.5f, .5f, .5f), new(9, .5f, .5f)], "in").Length == 1, "an empty cell is left out");
        Check.That(MeshFracture.Fracture(mesh, [new(.5f, .5f, .5f), new(.5f, .5f, .5f)], "in").All(p => Math.Abs(p.Volume - 1) < 1e-4f), "seeds at one place cut nothing between them");
    }

    /// <summary>A face that lies nearly in the cutting plane, on both sides of the tolerance: a corner a little inside it must not be thrown out of the mesh.</summary>
    [Test]
    public static void AFaceNearTheCutStaysInItsPlace()
    {
        var (points, indices) = Box(new(-1, 0, 0), new(0, 1, 1));
        for (int i = 0; i < points.Length; i++) if (points[i].X == 0) points[i].X = points[i].Y == 0 ? 9e-6f : 1.1e-5f;
        var pieces = MeshFracture.Fracture(Mesh(points, indices), [new(-.5f, .5f, .5f), new(.5f, .5f, .5f)], "in");
        foreach (var piece in pieces)
            foreach (var h in piece.Hull)
            {
                var p = h + piece.Center;
                Check.That(p.X > -1.01f && p.X < .01f && p.Y > -.01f && p.Y < 1.01f && p.Z > -.01f && p.Z < 1.01f, $"a corner is thrown to {p}");
            }
    }

    // ---------------------------------------------------------------- thinning
    [Test]
    public static void AThinnedBallStaysClosed()
    {
        foreach (var (rings, segments) in new[] { (16, 24), (24, 40) })
            foreach (float share in new[] { .5f, .2f, .05f })
            {
                var (points, indices) = Ball(rings, segments, new(2, 1, 1.5f));
                var made = MeshSimplifier.Simplify(Flat(points), indices, [(0, indices.Length)], .2f, share, out var ranges, out float error);
                Check.That(made.Length % 3 == 0 && made.Length < indices.Length && ranges.Length == 1 && ranges[0] == (0, made.Length), "whole triangles, fewer of them");
                Check.That(made.Length / 3 >= (int)(indices.Length / 3 * share) - 1, "no fewer than asked");
                Check.That(error is >= 0 and <= .2f && made.All(i => (uint)i < (uint)points.Length), "within the error, of the mesh's own vertices");
                // Each edge is walked once each way.
                var edges = new Dictionary<(int, int), int>();
                for (int i = 0; i < made.Length; i += 3)
                {
                    Check.That(made[i] != made[i + 1] && made[i + 1] != made[i + 2] && made[i] != made[i + 2], "no triangle is a line");
                    for (int k = 0; k < 3; k++) edges[(made[i + k], made[i + (k + 1) % 3])] = edges.GetValueOrDefault((made[i + k], made[i + (k + 1) % 3])) + 1;
                }
                foreach (var ((a, b), n) in edges) Check.That(edges.GetValueOrDefault((b, a)) == n, "the surface has a hole");
                double was = Volume(i => points[indices[i]], indices.Length), now = Volume(i => points[made[i]], made.Length);
                Check.That(now > was * (share < .1f ? .7 : .85) && now < was * 1.02, $"at {share} the volume goes from {was} to {now}");
            }
    }

    [Test]
    public static void AFlatPlateKeepsItsOutline()
    {
        const int n = 12;
        var points = new Vector3[(n + 1) * (n + 1)];
        for (int i = 0; i < points.Length; i++) points[i] = new(i % (n + 1), 0, i / (n + 1));
        var indices = new List<int>();
        // Two surfaces: the left half and the right one, sharing the vertices between them.
        for (int half = 0; half < 2; half++)
            for (int z = 0; z < n; z++) for (int x = half * n / 2; x < (half + 1) * n / 2; x++)
            { int a = z * (n + 1) + x; indices.AddRange([a, a + n + 1, a + 1, a + 1, a + n + 1, a + n + 2]); }
        int each = indices.Count / 2;
        var made = MeshSimplifier.Simplify(Flat(points), indices.ToArray(), [(0, each), (each, each)], .001f, 0, out var ranges, out float error);
        Check.That(made.Length < indices.Count / 6 && error < .001f, $"a flat plate needs few triangles, not {made.Length / 3}");
        Check.That(ranges.Length == 2 && ranges[0].Start == 0 && ranges[1].Start == ranges[0].Count && ranges[1].Start + ranges[1].Count == made.Length && ranges[0].Count > 0 && ranges[1].Count > 0, "its surfaces stay apart");
        for (int half = 0; half < 2; half++)
        {
            int start = ranges[half].Start;
            Check.Near(Area(i => points[made[start + i]], ranges[half].Count).Y, n * n / 2, 1e-2f, "each surface keeps its area");
        }
        for (int i = 0; i < made.Length; i += 3) Check.That(Vector3.Cross(points[made[i + 1]] - points[made[i]], points[made[i + 2]] - points[made[i]]).Y > 0, "no triangle is turned over");
    }

    [Test]
    public static void WhatCannotBeThinnedIsLeft()
    {
        // Every face with vertices of its own.
        var (points, indices) = Ball(8, 12, Vector3.One);
        var own = indices.Select(i => points[i]).ToArray();
        var made = MeshSimplifier.Simplify(Flat(own), Enumerable.Range(0, own.Length).ToArray(), [(0, own.Length)], 10, 0, out var ranges, out float error);
        Check.That(made.SequenceEqual(Enumerable.Range(0, own.Length)) && error == 0 && ranges[0].Count == own.Length, "a mesh of loose faces is returned as it is");
        made = MeshSimplifier.Simplify(Flat(points), indices, [(0, indices.Length)], 0, 0, out _, out error);
        Check.That(made.Length == indices.Length && error == 0, "with no error allowed a round thing stays");
        made = MeshSimplifier.Simplify([], [], [], 1, 0, out ranges, out _);
        Check.That(made.Length == 0 && ranges.Length == 0, "nothing gives nothing");
        // A triangle that is a line goes, and one no surface names.
        made = MeshSimplifier.Simplify([0, 0, 0, 1, 0, 0, 0, 0, 1], [0, 1, 1, 0, 2, 1, 0, 1, 2], [(0, 6)], 0, 1, out ranges, out _);
        Check.That(made.SequenceEqual([0, 2, 1]) && ranges[0] == (0, 3), "a triangle without area goes");
    }

    [Test]
    public static void BakedLightIsWrittenAndReadBack()
    {
        string folder = Directory.CreateTempSubdirectory("codex-baked").FullName;
        try
        {
            var (points, indices) = Box(Vector3.Zero, Vector3.One);
            var mesh = Mesh(points, indices);
            var hash = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            var baked = new BakedSceneLight(mesh, Enumerable.Range(0, 8).Select(i => (uint)i * 7).ToArray(), new(1, 2, 3), .5f, 2, 3, 4, Enumerable.Range(0, 144).Select(i => (uint)i).ToArray());
            string path = Path.Combine(folder, "a.light");
            baked.Write(path, hash);
            Check.That(Directory.GetFiles(folder).Length == 1, "nothing else is left");
            var read = BakedSceneLight.Read(path);
            Check.That(read.Origin == baked.Origin && read.Step == .5f && (read.Width, read.Height, read.Depth) == (2, 3, 4) && read.ProbeLight.SequenceEqual(baked.ProbeLight) && read.SurfaceLight.SequenceEqual(baked.SurfaceLight)
                && read.Mesh.Positions.SequenceEqual(mesh.Positions) && read.Mesh.Indices.SequenceEqual(mesh.Indices) && read.Mesh.Surfaces[0] == mesh.Surfaces[0], "what is read is what was written");
            bool Matches(byte[] of) { using var r = new BinaryReader(File.OpenRead(path)); return BakedSceneLight.Matches(r, of); }
            Check.That(Matches(hash) && !Matches(new byte[32]), "it is known by its input's hash");
            var bytes = File.ReadAllBytes(path);
            foreach (int cut in new[] { 0, 3, 20, 60, bytes.Length - 1 })
            {
                File.WriteAllBytes(path, bytes[..cut]);
                Check.That(!Matches(hash), "one cut short matches nothing");
                bool refused = false;
                try { BakedSceneLight.Read(path); } catch (IOException) { refused = true; } catch (InvalidDataException) { refused = true; }
                Check.That(refused, $"one cut to {cut} bytes is refused");
            }
            BakedSceneLight.Read(Write(baked with { Step = 1 }));
            foreach (var wrong in new[] { baked with { Step = 0 }, baked with { Width = 1 }, baked with { Depth = 5 }, baked with { Step = float.NaN } })
            {
                bool refused = false;
                try { BakedSceneLight.Read(Write(wrong)); } catch (InvalidDataException) { refused = true; }
                Check.That(refused, "a grid that cannot be is refused");
            }
            string Write(BakedSceneLight l) { l.Write(path, hash); return path; }
        }
        finally { Directory.Delete(folder, true); }
    }
}
