using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Impostors;

/// <summary>
/// The directions a segment is pictured from: the whole sphere folded onto a square (octahedral, Y the pole), cut into
/// <see cref="Columns"/> columns and a model's own number of rows; a view looks from the middle of its cell. Shaders/Impostors.inc.slang
/// says the same: change both.
/// </summary>
public static class ImpostorViews
{
    public const int Columns = 8;

    /// <summary>Where a direction is on the square, 0 to 1 across and down.</summary>
    public static Vector2 Encode(Vector3 n)
    {
        n /= MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);
        var p = new Vector2(n.X, n.Z);
        if (n.Y < 0) p = new((1 - MathF.Abs(n.Z)) * Sign(n.X), (1 - MathF.Abs(n.X)) * Sign(n.Z));
        return p * .5f + new Vector2(.5f);
    }

    public static Vector3 Decode(Vector2 at)
    {
        float x = at.X * 2 - 1, z = at.Y * 2 - 1, y = 1 - MathF.Abs(x) - MathF.Abs(z);
        if (y < 0) (x, z) = ((1 - MathF.Abs(z)) * Sign(x), (1 - MathF.Abs(x)) * Sign(z));
        return Vector3.Normalize(new(x, y, z));
    }

    /// <summary>From the middle of the segment toward the eye of a view.</summary>
    public static Vector3 Direction(int column, int row, int rows) => Decode(new((column + .5f) / Columns, (row + .5f) / rows));

    /// <summary>A picture's axes: its texels go from left to right along -right and from the first row to the last along up.</summary>
    public static void Basis(Vector3 direction, out Vector3 right, out Vector3 up)
    {
        right = Vector3.Normalize(Vector3.Cross(MathF.Abs(direction.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY, direction));
        up = Vector3.Cross(direction, right);
    }

    static float Sign(float v) => v >= 0 ? 1 : -1;
}
