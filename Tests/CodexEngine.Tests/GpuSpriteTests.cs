using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>SpriteBatch and the text drawn over it.</summary>
static class GpuSpriteTests
{
    static Color[] Drawn(int width, int height, Action<SpriteBatch> draw)
    {
        var gpu = GpuLab.Current;
        using var target = GpuLab.Target(width, height);
        using var batch = new SpriteBatch(gpu);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        draw(batch);
        return GpuLab.Pixels(target);
    }

    static void Begin(SpriteBatch batch, SpriteSortMode sort = SpriteSortMode.Deferred) =>
        batch.Begin(sort, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullCounterClockwise);

    static Texture2D Corners() => GpuLab.Picture(2, 2, (x, y) => (x, y) switch { (0, 0) => Color.Red, (1, 0) => Color.Lime, (0, 1) => Color.Blue, _ => Color.White });

    [Test(Gpu = true)]
    public static void SpritesCoverExactlyTheirPixels()
    {
        _ = GpuLab.Device;
        using var picture = Corners();
        var p = Drawn(8, 8, b =>
        {
            Begin(b);
            b.Draw(picture, new Vector2(1, 1), Color.White);
            b.Draw(picture, new Rectangle(4, 4, 4, 2), new Rectangle(1, 0, 1, 1), new Color(128, 128, 128));
            b.End();
        });
        Check.That(p[9] == Color.Red && p[10] == Color.Lime && p[17] == Color.Blue && p[18] == Color.White, "the picture, upright");
        for (int i = 0; i < 64; i++)
        {
            int x = i % 8, y = i / 8;
            if (x is 1 or 2 && y is 1 or 2) continue;
            GpuLab.Same(p[i], x >= 4 && y is 4 or 5 && x >= 4 ? new Color(0, 128, 0) : Color.Black, $"pixel {x}, {y}");
        }
    }

    [Test(Gpu = true)]
    public static void SpritesTurnScaleAndFlip()
    {
        _ = GpuLab.Device;
        using var picture = Corners();
        Color[] One(float turn, float scale, SpriteEffects effects) => Drawn(4, 4, b =>
        {
            Begin(b);
            b.Draw(picture, new Vector2(2, 2), null, Color.White, turn, new Vector2(1, 1), scale, effects, 0);
            b.End();
        });
        var p = One(0, 2, SpriteEffects.None);
        Check.That(p[0] == Color.Red && p[3] == Color.Lime && p[12] == Color.Blue && p[15] == Color.White, "twice as large round its origin");
        p = One(MathHelper.PiOver2, 2, SpriteEffects.None);
        Check.That(p[0] == Color.Blue && p[3] == Color.Red && p[12] == Color.White && p[15] == Color.Lime, "a quarter turn clockwise");
        p = One(0, 2, SpriteEffects.FlipHorizontally);
        Check.That(p[0] == Color.Lime && p[3] == Color.Red, "left and right changed over");
        p = One(0, 2, SpriteEffects.FlipVertically);
        Check.That(p[0] == Color.Blue && p[12] == Color.Red, "top and bottom changed over");
    }

    [Test(Gpu = true)]
    public static void SortModesDecideWhoLiesOnTop()
    {
        _ = GpuLab.Device;
        using Texture2D red = GpuLab.Solid(Color.Red), blue = GpuLab.Solid(Color.Blue);
        Color Top(SpriteSortMode mode, float redDepth, float blueDepth) => Drawn(1, 1, b =>
        {
            Begin(b, mode);
            b.Draw(red, Vector2.Zero, null, Color.White, 0, Vector2.Zero, 1, SpriteEffects.None, redDepth);
            b.Draw(blue, Vector2.Zero, null, Color.White, 0, Vector2.Zero, 1, SpriteEffects.None, blueDepth);
            b.End();
        })[0];
        Check.That(Top(SpriteSortMode.Deferred, .1f, .9f) == Color.Blue, "deferred: the last");
        Check.That(Top(SpriteSortMode.Immediate, .1f, .9f) == Color.Blue, "at once: the last");
        Check.That(Top(SpriteSortMode.BackToFront, .1f, .9f) == Color.Red, "back to front: the smallest depth");
        Check.That(Top(SpriteSortMode.FrontToBack, .1f, .9f) == Color.Blue, "front to back: the largest");
    }

    [Test(Gpu = true)]
    public static void MoreSpritesThanABatchHoldsAreAllDrawn()
    {
        _ = GpuLab.Device;
        using var white = GpuLab.Solid(Color.White);
        const int size = 96;   // 9216 sprites, over several full buffers
        var p = Drawn(size, size, b =>
        {
            Begin(b, SpriteSortMode.Texture);
            for (int i = 0; i < size * size; i++) b.Draw(white, new Vector2(i % size, i / size), new Color(i % 251, i % 241, i % 239));
            b.End();
        });
        for (int i = 0; i < p.Length; i++) Check.That(p[i] == new Color(i % 251, i % 241, i % 239), "sprite " + i);
    }

    [Test(Gpu = true)]
    public static void ABatchTakesAMatrixAndRefusesToNest()
    {
        var gpu = GpuLab.Device;
        using var white = GpuLab.Solid(Color.White);
        var p = Drawn(8, 1, b =>
        {
            b.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, null, null, null, Matrix.CreateScale(2, 1, 1) * Matrix.CreateTranslation(3, 0, 0));
            b.Draw(white, Vector2.Zero, Color.White);
            GpuDeviceTests.Throws<InvalidOperationException>(b.Begin, "beginning twice");
            b.End();
        });
        for (int x = 0; x < 8; x++) Check.That(p[x] == (x is 3 or 4 ? Color.White : Color.Black), "column " + x);
        using var idle = new SpriteBatch(gpu);
        GpuDeviceTests.Throws<InvalidOperationException>(idle.End, "ending what was not begun");
        GpuDeviceTests.Throws<InvalidOperationException>(() => idle.Draw(white, Vector2.Zero, Color.White), "drawing outside of it");
    }

    [Test(Gpu = true)]
    public static void TheGridFontDrawsLettersWhereItSays()
    {
        var gpu = GpuLab.Device;
        using var font = new GridFont(gpu);
        float end = 0;
        var p = Drawn(128, 32, b =>
        {
            b.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            end = font.Draw(b, "H I", 4, 4, 20, Color.White, false);
            b.End();
        });
        Check.Near(end, 4 + font.Width("H I", 20), .01f, "where the next would go");
        float step = font.Width(1, 20);
        int Ink(int from, int to) => Enumerable.Range(0, p.Length).Count(i => i % 128 >= from && i % 128 < to && p[i].R > 100);
        Check.That(Ink(4, (int) (4 + step)) > 20, "an H");
        Check.That(Ink((int) (6 + step), (int) (2 + 2 * step)) == 0, "a space");
        Check.That(Ink((int) (4 + 2 * step), (int) (4 + 3 * step)) > 10, "an I");
        Check.That(Ink((int) end + 4, 128) == 0, "nothing after");
        var shadowed = Drawn(64, 32, b =>
        {
            gpu.Clear(Color.White);
            b.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            font.Draw(b, "H", 4, 4, 20, Color.White);
            b.End();
        });
        Check.That(shadowed.Any(c => c.R < 128), "its shadow shows on white");
    }

    [Test(Gpu = true)]
    public static void SrgbSpritesAreDecodedToLinearLight()
    {
        var gpu = GpuLab.Device;
        using var sprites = new SrgbSprites(gpu, Path.Combine(AppContext.BaseDirectory, "Content", "SrgbSprite.cfx"));
        using var grey = GpuLab.Solid(new Color(188, 188, 188));
        using var target = GpuLab.Target(2, 2, SurfaceFormat.HalfVector4);
        float Drawn(float gain)
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            sprites.Projection = Matrix.Identity;
            sprites.Texture = grey;
            sprites.Gain = gain;
            sprites.CurrentTechnique.Passes[0].Apply();
            gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuStateTests.Textured(-1, -1, 1, 1), 0, 2);
            return GpuLab.Values(target)[0].X;
        }
        Check.Near(Drawn(1), .503f, .01f, "188 of 255 is half the light");
        Check.Near(Drawn(4), 2.01f, .04f, "a gain goes past white");
    }
}
