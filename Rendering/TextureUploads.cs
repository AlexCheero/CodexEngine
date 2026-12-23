using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>What the uploads of one frame may still take: bytes and time, whichever runs out first. One for all that goes to the
/// device while the game runs: <see cref="BeginFrame"/>, then each upload asks <see cref="Spent"/> and says what it <see cref="Take"/>s.</summary>
public sealed class UploadBudget
{
    /// <summary>What a frame may take: 8 MB and 2 ms unless told.</summary>
    public long FrameBytes = 8L << 20;
    public double FrameMilliseconds = 2;
    private long bytes, deadline;

    public void BeginFrame()
    {
        bytes = FrameBytes;
        deadline = Stopwatch.GetTimestamp() + (long)(FrameMilliseconds / 1000 * Stopwatch.Frequency);
    }

    /// <summary>No limit: art that is drawn this very frame.</summary>
    public void Lift() { bytes = long.MaxValue; deadline = long.MaxValue; }
    public void Take(long uploaded) { if (bytes != long.MaxValue) bytes -= uploaded; }
    public bool Spent => bytes <= 0 || (deadline != long.MaxValue && Stopwatch.GetTimestamp() >= deadline);
}

/// <summary>
/// A prepared texture on its way to the device in pieces of about a megabyte, so a large one spreads over frames
/// (<see cref="PreparedTexture.Create"/>'s levels and size rule). Device thread only.
/// </summary>
public sealed class TextureUpload
{
    private const int PieceBytes = 1 << 20;
    private readonly PreparedTexture source;
    private readonly int first;
    private int level, row;
    private Texture2D texture;

    public TextureUpload(PreparedTexture source, int maxSize)
    {
        this.source = source;
        while (first < source.Levels.Length - 1 && Math.Max(source.Width, source.Height) >> first > maxSize) first++;
        level = first;
    }

    /// <summary>Uploads pieces until the texture is whole (returned) or the budget is spent (null: call again next frame).</summary>
    public Texture2D Step(GraphicsDevice gpu, UploadBudget budget)
    {
        texture ??= new Texture2D(gpu, Math.Max(1, source.Width >> first), Math.Max(1, source.Height >> first), source.Levels.Length - first > 1, source.Format);
        bool blocks = source.Format == SurfaceFormat.Bc7EXT;
        while (level < source.Levels.Length)
        {
            if (budget.Spent) return null;
            var data = source.Levels[level];
            int width = Math.Max(1, source.Width >> level), height = Math.Max(1, source.Height >> level);
            if (data.Length <= PieceBytes) { texture.SetData(level - first, null, data, 0, data.Length); budget.Take(data.Length); level++; continue; }
            // Rows of texels, or of 4 x 4 blocks (16 bytes each).
            int unit = blocks ? 4 : 1, stride = blocks ? (width + 3) / 4 * 16 : width * 4, units = (height + unit - 1) / unit;
            int count = Math.Min(units - row, Math.Max(1, PieceBytes / stride));
            texture.SetData(level - first, new Rectangle(0, row * unit, width, Math.Min(count * unit, height - row * unit)), data, row * stride, count * stride);
            budget.Take(count * stride);
            row += count;
            if (row == units) { row = 0; level++; }
        }
        var whole = texture;
        texture = null;
        return whole;
    }

    /// <summary>Frees a texture not finished (its load was dropped).</summary>
    public void Drop() { texture?.Dispose(); texture = null; }
}
