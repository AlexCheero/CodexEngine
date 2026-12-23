using CodexEngine.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// Draws a world's <see cref="DebugShapes"/>. Once a frame: into the target that holds the scene's depth for lines hidden by what
/// stands before them, or over the finished picture (tested: false, and every line shows). Its colours are written
/// as they are, so they are true over the finished, display-encoded picture and brighter in a linear HDR scene. The frame's seconds
/// then pass for the shapes. Allocates nothing once its arrays have grown.
/// </summary>
public sealed class DebugDraw : IDisposable
{
    // (a call's vertices: a whole number of lines)
    const int Most = 60000;
    readonly GraphicsDevice gpu;
    readonly BasicEffect effect;
    readonly SpriteBatch batch;
    readonly GridFont font;
    readonly bool ownsFont;
    VertexPositionColor[] vertices = new VertexPositionColor[1024];
    /// <summary>The words' height in pixels.</summary>
    public float TextHeight = 15;
    /// <summary>The depth test of the lines that take one (a game whose depth runs backward gives its own).</summary>
    public DepthStencilState Tested = DepthStencilState.DepthRead;

    /// <param name="font">The game's face (it stays the game's); null: the built-in one.</param>
    public DebugDraw(GraphicsDevice gpu, GridFont font = null)
    {
        this.gpu = gpu;
        ownsFont = font == null;
        this.font = font ?? new GridFont(gpu);
        effect = new BasicEffect(gpu) { VertexColorEnabled = true };
        batch = new SpriteBatch(gpu);
    }

    /// <param name="seconds">The time since the last frame drawn.</param>
    /// <param name="tested">Whether the target bound has the scene's depth.</param>
    public void Draw(DebugShapes shapes, in Matrix view, in Matrix projection, float seconds, bool tested = true)
    {
        if (shapes.Lines.Length + shapes.Labels.Length > 0)
        {
            Lines(shapes, view, projection, tested);
            Labels(shapes, view * projection);
        }
        shapes.Drawn(seconds);
    }

    void Lines(DebugShapes shapes, in Matrix view, in Matrix projection, bool tested)
    {
        var lines = shapes.Lines;
        if (lines.Length == 0) return;
        if (vertices.Length < lines.Length * 2)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            vertices = new VertexPositionColor[(int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)lines.Length * 2)];
            PoolGrowth.Since(before, 1 << 23);
        }
        // The tested from the front, those on top from the back.
        int front = 0, back = vertices.Length;
        foreach (ref readonly var line in lines)
        {
            bool hidden = tested && !line.OnTop;
            int at = hidden ? front : back - 2;
            var color = new Color((int)line.Color.R, line.Color.G, line.Color.B, line.Color.A);
            vertices[at] = new VertexPositionColor(line.A.ToFramework(), color);
            vertices[at + 1] = new VertexPositionColor(line.B.ToFramework(), color);
            if (hidden) front += 2; else back -= 2;
        }
        effect.World = Matrix.Identity; effect.View = view; effect.Projection = projection;
        gpu.BlendState = BlendState.NonPremultiplied; gpu.RasterizerState = RasterizerState.CullNone;
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DepthStencilState = Tested;
        Run(0, front);
        gpu.DepthStencilState = DepthStencilState.None;
        Run(back, vertices.Length);
    }

    void Run(int from, int to)
    {
        for (int at = from; at < to; at += Most) gpu.DrawUserPrimitives(PrimitiveType.LineList, vertices, at, Math.Min(Most, to - at) / 2);
    }

    void Labels(DebugShapes shapes, in Matrix viewProjection)
    {
        if (shapes.Labels.Length == 0) return;
        var port = gpu.Viewport;
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
        foreach (ref readonly var label in shapes.Labels)
        {
            var clip = Vector4.Transform(new Vector4(label.At.ToFramework(), 1), viewProjection);
            if (clip.W <= 1e-4f) continue;
            float x = (clip.X / clip.W * .5f + .5f) * port.Width, y = (.5f - clip.Y / clip.W * .5f) * port.Height;
            if (x < -port.Width || x > port.Width * 2 || y < 0 || y > port.Height) continue;
            font.Draw(batch, label.Text, x - font.Width(label.Text, TextHeight) / 2, y - TextHeight, TextHeight, new Color((int)label.Color.R, label.Color.G, label.Color.B, label.Color.A));
        }
        batch.End();
    }

    public void Dispose() { effect.Dispose(); batch.Dispose(); if (ownsFont) font.Dispose(); }
}
