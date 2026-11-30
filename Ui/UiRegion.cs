using Microsoft.Xna.Framework;

namespace CodexEngine.Ui;

/// <summary>The pixel rectangle of a named placeholder on the backbuffer, and whether it is shown.</summary>
public readonly struct UiRegion
{
    public UiRegion(Rectangle pixels, bool visible) { Pixels = pixels; Visible = visible; }
    public Rectangle Pixels { get; }
    public bool Visible { get; }
}
