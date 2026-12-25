using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering.Frame;

/// <summary>One mesh to draw this frame.</summary>
public struct DrawItem
{
    public StaticMeshRenderer.Batch Mesh;
    public Matrix World;
    /// <summary>Multiplies the mesh's colours.</summary>
    public Vector3 Tint;
    /// <summary>Below 1 the whole mesh is seen through.</summary>
    public float Opacity;
    /// <summary>
    /// 0: all of it is drawn. Above 0, up to 1: this share of its pixels (DitheredFade.inc.slang). Below 0: as large a share, of the pixels that
    /// something with 1 + this leaves out.
    /// </summary>
    public float Fade;
    /// <summary>In the world.</summary>
    public BoundingSphere Bounds;
    /// <summary>The entity it was gathered from, 0 for none.</summary>
    public int Entity;
    /// <summary>The number it is drawn with when the frame follows moving objects (<see cref="FrameContext.Motion"/>), 0 for one that stands still. <see cref="MotionPass"/> gives it.</summary>
    public int Motion;
    /// <summary>The layers of decals that do not lie on it, a bit each.</summary>
    public byte Refuses;
    /// <summary>The materials of its surfaces (<see cref="MaterialLibrary.For(Runtime.Entities.Symbol)"/>), or null: drawn by the mesh's own textures and colours.</summary>
    public MaterialSet Materials;
    /// <summary>The entity's own changes to them: a place given by <see cref="FrameContext.Tweak"/>; 0 for none.</summary>
    public int Tweak;
}

/// <summary>The meshes of a frame, in one array that is kept and doubled when it is full.</summary>
public sealed class DrawList
{
    public int Count;
    public DrawItem[] Items = new DrawItem[256];

    public void Clear() => Count = 0;

    /// <summary>A further item, empty. The reference holds until the next call.</summary>
    public ref DrawItem Add()
    {
        if (Count == Items.Length) Array.Resize(ref Items, Count * 2);
        ref var item = ref Items[Count++];
        item = default;
        return ref item;
    }
}
