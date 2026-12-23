using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// The way from the eye through each pixel, for shaders that find places from the picture's depth
/// (Shaders/ViewRays.inc.slang). Of a view with perspective, with the projection the depth was drawn with, jitter and all.
/// </summary>
public readonly struct ViewRays
{
    /// <summary>The way through a place of the picture at 1 m of depth: Z + x·X + y·Y, x and y from -1 to 1, y up.</summary>
    public readonly Vector3 X, Y, Z;

    public ViewRays(in Matrix view, in Matrix projection)
    {
        Vector3 right = new(view.M11, view.M21, view.M31), up = new(view.M12, view.M22, view.M32), forward = new(-view.M13, -view.M23, -view.M33);
        X = right / projection.M11;
        Y = up / projection.M22;
        Z = forward + right * (projection.M31 / projection.M11) + up * (projection.M32 / projection.M22);
    }

    /// <summary>A place from the eye.</summary>
    public Vector3 FromEye(Vector2 uv, float depth) => (Z + X * (uv.X * 2 - 1) + Y * (1 - uv.Y * 2)) * depth;

    /// <summary>Gives an effect that includes ViewRays.inc.slang the rays of a picture of this size.</summary>
    public void Bind(Effect effect, int width, int height)
    {
        effect.Parameters["RayX"].SetValue(X);
        effect.Parameters["RayY"].SetValue(Y);
        effect.Parameters["RayZ"].SetValue(Z);
        effect.Parameters["RayScreen"]?.SetValue(new Vector4(1f / width, 1f / height, width, height));
    }
}
