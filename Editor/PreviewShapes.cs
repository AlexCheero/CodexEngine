using Foundry.Content;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>Meshes to look at a material on: a metre across, standing on the ground, white.</summary>
public static class PreviewShapes
{
    public static readonly string[] Names = ["sphere", "cube", "plane"];

    public static Geometry Of(string name) => name switch { "cube" => Cube(), "plane" => Plane(), _ => Sphere() };

    sealed class Maker
    {
        readonly List<float> positions = new(), normals = new(), tangents = new(), uvs = new();
        readonly List<int> indices = new();
        public int Count => positions.Count / 3;

        public void Corner(N.Vector3 at, N.Vector3 normal, N.Vector3 along, float u, float v)
        {
            positions.AddRange([at.X, at.Y, at.Z]); normals.AddRange([normal.X, normal.Y, normal.Z]);
            tangents.AddRange([along.X, along.Y, along.Z, 1]); uvs.AddRange([u, v]);
        }
        /// <summary>A grid of corners laid row by row from <paramref name="first"/>, as triangles.</summary>
        public void Rows(int first, int across, int down)
        {
            for (int y = 0; y < down; y++)
                for (int x = 0; x < across; x++)
                {
                    int a = first + y * (across + 1) + x, b = a + across + 1;
                    indices.AddRange([a, a + 1, b, a + 1, b + 1, b]);
                }
        }
        /// <summary>A square face round a point, as wide as twice its two half edges; uv 0 to 1, v down.</summary>
        public void Face(N.Vector3 middle, N.Vector3 right, N.Vector3 up, int cells, float tiles)
        {
            int first = Count;
            var normal = N.Vector3.Normalize(N.Vector3.Cross(right, up));
            for (int y = 0; y <= cells; y++)
                for (int x = 0; x <= cells; x++)
                {
                    float u = (float)x / cells, v = (float)y / cells;
                    Corner(middle + right * (u * 2 - 1) + up * (1 - v * 2), normal, N.Vector3.Normalize(right), u * tiles, v * tiles);
                }
            Rows(first, cells, cells);
        }
        public Geometry Done()
        {
            var colors = new uint[Count];
            Array.Fill(colors, uint.MaxValue);
            return new Geometry(positions.ToArray(), normals.ToArray(), tangents.ToArray(), uvs.ToArray(), colors, indices.ToArray(), [new DrawSurface(0, indices.Count, "", 0)]);
        }
    }

    static Geometry Sphere()
    {
        const int across = 64, down = 32;
        var m = new Maker();
        for (int y = 0; y <= down; y++)
            for (int x = 0; x <= across; x++)
            {
                float turn = MathF.Tau * x / across, fall = MathF.PI * y / down;
                var n = new N.Vector3(MathF.Sin(fall) * MathF.Cos(turn), MathF.Cos(fall), -MathF.Sin(fall) * MathF.Sin(turn));
                // (twice round and once down: a picture keeps about its shape)
                m.Corner(n * .5f + new N.Vector3(0, .5f, 0), n, new(-MathF.Sin(turn), 0, -MathF.Cos(turn)), 2f * x / across, (float)y / down);
            }
        m.Rows(0, across, down);
        return m.Done();
    }

    static Geometry Cube()
    {
        var m = new Maker();
        var up = new N.Vector3(0, .5f, 0);
        foreach (var n in new[] { N.Vector3.UnitX, -N.Vector3.UnitX, N.Vector3.UnitZ, -N.Vector3.UnitZ })
            m.Face(n * .5f + up, N.Vector3.Cross(N.Vector3.UnitY, n) * .5f, up, 1, 1);
        m.Face(up * 2, new(.5f, 0, 0), new(0, 0, -.5f), 1, 1);
        m.Face(default, new(.5f, 0, 0), new(0, 0, .5f), 1, 1);
        return m.Done();
    }

    static Geometry Plane()
    {
        var m = new Maker();
        m.Face(default, new(1, 0, 0), new(0, 0, -1), 1, 2);
        return m.Done();
    }
}
