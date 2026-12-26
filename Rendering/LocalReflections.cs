using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// The surroundings of the eye as a cube, drawn during play a face at a time, for smooth surfaces to mirror
/// (Shaders/LocalReflections.inc.slang). <see cref="EnvironmentCube.Capture"/> makes a better one but waits for the GPU: it is
/// for a level's start. Here two cubes take turns: one is mirrored while the other's six faces are drawn over six frames,
/// all from one place, and then they change over. Standing still, nothing is drawn but now and then.
/// <para>
/// Each frame, outside a pass: <c>if (Next(eye)) { BeginFace(); draw what is in Frustum with ViewProjection; EndFace(); }</c>,
/// then <see cref="Bind"/> to each effect that mirrors. The drawing writes <c>SurroundingsTexel(radiance, distance)</c>: big,
/// still things in their coarsest detail are enough. A cube's faces are mirror images of an ordinary view, so front faces wind the
/// other way: draw both sides, or cull the opposite ones. Allocates nothing once made. Main thread only.
/// </para>
/// </summary>
public sealed class LocalReflections : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly RenderTargetCube[] cubes = new RenderTargetCube[2];
    readonly Vector3[] places = new Vector3[2];
    int shown, face = -1, age;

    /// <summary>Metres the eye goes from where the cube was seen before a new one is drawn.</summary>
    public float MoveBy { get; set; } = 2.5f;
    /// <summary>Frames after which a new one is drawn though the eye is still (the light changes, things come and go).</summary>
    public int RefreshFrames { get; set; } = 150;
    /// <summary>A jump this long drops the cube that is shown: it is of another place.</summary>
    public float Leap { get; set; } = 60;
    /// <summary>The nearest and farthest things drawn, in metres.</summary>
    public float Near { get; set; } = .3f;
    public float Far { get; set; } = 1000;
    /// <summary>Metres from the cube's place within which it counts in full, and beyond which not at all.</summary>
    public float FullWithin { get; set; } = 30;
    public float NoneBeyond { get; set; } = 90;

    /// <summary>Whether a whole cube has been drawn.</summary>
    public bool Ready { get; private set; }
    /// <summary>Where the faces being drawn are seen from (the shader's eye).</summary>
    public Vector3 Place => places[shown ^ 1];
    /// <summary>The face being drawn.</summary>
    public Matrix ViewProjection { get; private set; }
    /// <summary>
    /// Where the picture's zero lies in the world (<c>RenderOrigin</c> of SurfaceInterface.inc.slang; zero: at the world's own): what
    /// <see cref="DrawViewProjection"/> and the place <see cref="Bind"/> gives count from. The rest stays in the world.
    /// </summary>
    public Vector3 RenderOrigin { get; set; }
    /// <summary><see cref="ViewProjection"/> counted from <see cref="RenderOrigin"/>: what the face's shaders take, with the eye at <see cref="Place"/> less it.</summary>
    public Matrix DrawViewProjection => FaceView(face, Place - RenderOrigin, Near, Far);
    public BoundingFrustum Frustum { get; } = new(Matrix.Identity);

    /// <param name="size">Texels along a face. 256 mirrors a facade's windows on a car's bonnet.</param>
    public LocalReflections(GraphicsDevice gpu, int size = 256)
    {
        this.gpu = gpu;
        for (int i = 0; i < 2; i++)
            cubes[i] = new RenderTargetCube(gpu, size, true, SurfaceFormat.HalfVector4, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>Drops what was drawn: it is of another place, or another time.</summary>
    public void Reset() { Ready = false; face = -1; }

    /// <summary>Starts the frame. True: a face is due, <see cref="ViewProjection"/> and <see cref="Frustum"/> are its own.</summary>
    public bool Next(Vector3 eye)
    {
        age++;
        if (face < 0)
        {
            float moved = Vector3.DistanceSquared(eye, places[shown]);
            if (Ready && moved > Leap * Leap) Ready = false;
            if (Ready && moved < MoveBy * MoveBy && age < RefreshFrames) return false;
            places[shown ^ 1] = eye;
            face = 0; age = 0;
        }
        else if (Vector3.DistanceSquared(eye, Place) > Leap * Leap)
        {
            // Jumped away in the middle of a cube: begun again here.
            Ready = false;
            places[shown ^ 1] = eye;
            face = 0;
        }
        ViewProjection = FaceView(face, Place, Near, Far);
        Frustum.Matrix = ViewProjection;
        return true;
    }

    /// <summary>Binds and clears the face. Take the cube off any effect it might still be bound to first: only the other one may be read.</summary>
    public void BeginFace()
    {
        gpu.SetRenderTarget(cubes[shown ^ 1], (CubeMapFace)face);
        gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Vector4.Zero, 1, 0);
    }

    /// <summary>Ends the face (its smaller levels are made as the target is left); true when the cube is whole and now the one shown.</summary>
    public bool EndFace()
    {
        gpu.SetRenderTarget(null);
        if (++face < 6) return false;
        face = -1;
        shown ^= 1;
        Ready = true;
        return true;
    }

    /// <summary>Gives an effect the cube shown. <paramref name="share"/> 0, or no cube yet: it mirrors none.</summary>
    public void Bind(Effect effect, float share = 1)
    {
        var p = effect.Parameters;
        var cube = p["ReflectionCube"];
        if (cube == null) return;
        bool on = Ready && share > 0;
        cube.SetValue(on ? cubes[shown] : (Texture)null);
        p["ReflectionPlace"].SetValue(new Vector4(places[shown] - RenderOrigin, on ? share : 0));
        // (a 1-texel level is one colour all round; three levels short of it a rough surface still knows up from down)
        p["ReflectionReach"].SetValue(new Vector4(FullWithin, NoneBeyond, cubes[0].LevelCount - 4, 1));
    }

    /// <summary>World to a face's clip space, by the GPU's cube convention (<see cref="EnvironmentCube.FaceAxes"/>).</summary>
    public static Matrix FaceView(int face, Vector3 place, float near, float far)
    {
        var (forward, up) = EnvironmentCube.FaceAxes(face);
        var right = Vector3.Cross(up, forward);
        float k = far / (far - near);
        return new Matrix(
            right.X, up.X, forward.X * k, forward.X,
            right.Y, up.Y, forward.Y * k, forward.Y,
            right.Z, up.Z, forward.Z * k, forward.Z,
            -Vector3.Dot(place, right), -Vector3.Dot(place, up), -(Vector3.Dot(place, forward) + near) * k, -Vector3.Dot(place, forward));
    }

    public void Dispose() { foreach (var c in cubes) c.Dispose(); }
}
