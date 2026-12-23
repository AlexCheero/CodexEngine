using System.Buffers.Binary;

namespace CodexEngine.Runtime.Terrains;

/// <summary>The heights of a whole terrain as one 16-bit grey image, as terrain tools read and write them: a pixel is a sample as it is stored, the first one at the lowest x and z.</summary>
public static class TerrainImage
{
    /// <summary>The tiles from the first to the last, and how many samples they are across. Null without tiles.</summary>
    public static (int X, int Z, int Width, int Height)? Extent(Terrain terrain) => Extent(terrain.Settings, Loaded(terrain));

    static (int, int)[] Loaded(Terrain terrain) => terrain.Tiles.Select(t => (t.X, t.Z)).ToArray();

    /// <summary>The same of tiles that need not be loaded (<see cref="TerrainFiles.Tiles"/>).</summary>
    public static (int X, int Z, int Width, int Height)? Extent(TerrainSettings settings, IReadOnlyList<(int X, int Z)> tiles)
    {
        int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
        for (int i = 0; i < tiles.Count; i++) { var (x, z) = tiles[i]; x0 = Math.Min(x0, x); z0 = Math.Min(z0, z); x1 = Math.Max(x1, x); z1 = Math.Max(z1, z); }
        int cells = settings.TileSamples - 1;
        return x1 < x0 ? null : (x0 * cells, z0 * cells, (x1 - x0 + 1) * cells + 1, (z1 - z0 + 1) * cells + 1);
    }

    /// <summary>The image of the loaded tiles. Where none is between them it is 0.</summary>
    public static PngImage Export(Terrain terrain)
    {
        var tiles = Loaded(terrain);
        var image = Blank(terrain.Settings, tiles);
        foreach (var tile in terrain.Tiles) Lay(image, terrain.Settings, tiles, tile);
        return image;
    }

    /// <summary>An image for these tiles, all 0, to be filled with one tile after the other (<see cref="Lay"/>).</summary>
    public static PngImage Blank(TerrainSettings settings, IReadOnlyList<(int X, int Z)> tiles)
    {
        if (Extent(settings, tiles) is not var (_, _, width, height)) throw new InvalidOperationException("the terrain has no tiles");
        return new PngImage { Width = width, Height = height, BitDepth = 16, Data = new byte[checked(width * height * 2)] };
    }

    /// <summary>Lays a tile's heights into an image of all the tiles.</summary>
    public static void Lay(PngImage image, TerrainSettings settings, IReadOnlyList<(int X, int Z)> tiles, TerrainTile tile)
    {
        var (x, z, width, _) = Extent(settings, tiles).Value;
        int n = settings.TileSamples;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
                BinaryPrimitives.WriteUInt16BigEndian(image.Data.AsSpan(((tile.Z * (n - 1) - z + j) * width + tile.X * (n - 1) - x + i) * 2), tile.Heights[j * n + i]);
    }

    /// <summary>Gives the loaded tiles the heights of an image of exactly their size. One of 8 bits is spread over the 16.</summary>
    public static void Import(Terrain terrain, PngImage image)
    {
        if (Extent(terrain) is not var (x, z, width, height)) throw new InvalidOperationException("the terrain has no tiles");
        if (image.Width != width || image.Height != height) throw new InvalidDataException($"the image is {image.Width} x {image.Height}, the terrain {width} x {height} samples");
        terrain.SetSamples(x, z, width, height, Samples(image));
    }

    /// <summary>The first channel of an image as 16-bit samples.</summary>
    public static ushort[] Samples(PngImage image)
    {
        var samples = new ushort[image.Width * image.Height];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = image.BitDepth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(image.Data.AsSpan(i * image.Channels * 2)) : (ushort)(image.Data[i * image.Channels] * 257);
        return samples;
    }
}
