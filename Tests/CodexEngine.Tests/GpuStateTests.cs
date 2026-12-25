using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>Blending, depth, stencil, rasterizer and sampler states: every value of each family against the arithmetic it stands for.</summary>
static class GpuStateTests
{
    internal static VertexPositionColorTexture[] Textured(float x0, float y0, float x1, float y1, float z = .5f, float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1) =>
    [
        new(new(x0, y1, z), Color.White, new(u0, v0)), new(new(x1, y1, z), Color.White, new(u1, v0)), new(new(x0, y0, z), Color.White, new(u0, v1)),
        new(new(x0, y0, z), Color.White, new(u0, v1)), new(new(x1, y1, z), Color.White, new(u1, v0)), new(new(x1, y0, z), Color.White, new(u1, v1)),
    ];

    static readonly Vector4 Source = new(.8f, .4f, .2f, .6f), Under = new(.1f, .5f, .7f, .3f), Constant = new Color(64, 128, 191, 230).ToVector4();

    /// <summary>One pixel of <see cref="Source"/> over <see cref="Under"/> with a state.</summary>
    static Vector4 Blended(BlendState state)
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 2, SurfaceFormat.Vector4, DepthFormat.None);
        gpu.SetRenderTarget(target);
        gpu.Clear(ClearOptions.Target, Under, 1, 0);
        gpu.BlendState = state;
        using var effect = new BasicEffect(gpu) { DiffuseColor = new Vector3(Source.X, Source.Y, Source.Z) / Source.W, Alpha = Source.W };
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuLab.Quad(-1, -1, 1, 1, .5f, Color.White), 0, 2);
        gpu.BlendState = BlendState.Opaque;
        return GpuLab.Values(target)[0];
    }

    static Vector4 Factor(Blend blend, bool alpha)
    {
        static Vector4 All(float x) => new(x, x, x, x);
        float saturate = Math.Min(Source.W, 1 - Under.W);
        return blend switch
        {
            Blend.One => All(1), Blend.Zero => All(0),
            Blend.SourceColor => Source, Blend.InverseSourceColor => Vector4.One - Source,
            Blend.SourceAlpha => All(Source.W), Blend.InverseSourceAlpha => All(1 - Source.W),
            Blend.DestinationColor => Under, Blend.InverseDestinationColor => Vector4.One - Under,
            Blend.DestinationAlpha => All(Under.W), Blend.InverseDestinationAlpha => All(1 - Under.W),
            Blend.BlendFactor => Constant, Blend.InverseBlendFactor => Vector4.One - Constant,
            _ => alpha ? All(1) : All(saturate),
        };
    }

    static void Near(Vector4 actual, Vector4 expected, string what)
    {
        Check.That(Vector4.Distance(actual, expected) < .012f, $"{what}: {actual} (expected {expected})");
    }

    [Test(Gpu = true)]
    public static void EveryBlendFactorMultipliesByWhatItSays()
    {
        foreach (var blend in Enum.GetValues<Blend>())
        {
            var asSource = new BlendState { ColorSourceBlend = blend, AlphaSourceBlend = blend, ColorDestinationBlend = Blend.Zero, AlphaDestinationBlend = Blend.Zero, BlendFactor = new Color(64, 128, 191, 230) };
            var colour = Source * Factor(blend, false);
            colour.W = Source.W * Factor(blend, true).W;
            Near(Blended(asSource), colour, "the source by " + blend);
            if (blend == Blend.SourceAlphaSaturation) continue;
            var asUnder = new BlendState { ColorSourceBlend = Blend.Zero, AlphaSourceBlend = Blend.Zero, ColorDestinationBlend = blend, AlphaDestinationBlend = blend, BlendFactor = new Color(64, 128, 191, 230) };
            Near(Blended(asUnder), Under * Factor(blend, false), "what is under by " + blend);
        }
    }

    [Test(Gpu = true)]
    public static void EveryBlendFunctionJoinsTheTwo()
    {
        foreach (var function in Enum.GetValues<BlendFunction>())
        {
            var state = new BlendState { ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One, AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.One, ColorBlendFunction = function, AlphaBlendFunction = function };
            Near(Blended(state), function switch
            {
                BlendFunction.Add => Source + Under,
                BlendFunction.Subtract => Source - Under,
                BlendFunction.ReverseSubtract => Under - Source,
                BlendFunction.Max => Vector4.Max(Source, Under),
                _ => Vector4.Min(Source, Under),
            }, function.ToString());
        }
    }

    [Test(Gpu = true)]
    public static void TheStockBlendsDoAsNamedAndColourAndAlphaMayDiffer()
    {
        Near(Blended(BlendState.Opaque), Source, "opaque");
        Near(Blended(BlendState.AlphaBlend), Source + Under * (1 - Source.W), "premultiplied");
        Near(Blended(BlendState.Additive), Source * Source.W + Under, "additive");
        Near(Blended(BlendState.NonPremultiplied), Source * Source.W + Under * (1 - Source.W), "non-premultiplied");
        var mixed = new BlendState { ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One, AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One };
        Near(Blended(mixed), new Vector4(Source.X + Under.X, Source.Y + Under.Y, Source.Z + Under.Z, Under.W), "colour added, alpha kept");
        foreach (var channel in new[] { ColorWriteChannels.Red, ColorWriteChannels.Green, ColorWriteChannels.Blue, ColorWriteChannels.Alpha })
        {
            var expected = Under;
            switch (channel)
            {
                case ColorWriteChannels.Red: expected.X = Source.X; break;
                case ColorWriteChannels.Green: expected.Y = Source.Y; break;
                case ColorWriteChannels.Blue: expected.Z = Source.Z; break;
                default: expected.W = Source.W; break;
            }
            Near(Blended(new BlendState { ColorWriteChannels = channel }), expected, "only " + channel);
        }
    }

    [Test(Gpu = true)]
    public static void TheDevicesOwnBlendFactorCountsForTheNextDraw()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 2);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.BlendState = new BlendState { ColorSourceBlend = Blend.BlendFactor, ColorDestinationBlend = Blend.Zero };
        GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .5f, Color.White));
        gpu.BlendFactor = new Color(255, 0, 128);
        GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 1, .5f, Color.White));
        gpu.BlendState = BlendState.Opaque;
        gpu.BlendFactor = Color.White;
        var p = GpuLab.Pixels(target);
        Check.That(p[0].R == 255 && p[0].G == 255, "the state's own factor is white: " + p[0] + " " + p[1]);
        Check.That(p[1].R == 255 && p[1].G == 0 && p[1].B == 128, "then the device's");
    }

    static bool Passes(CompareFunction f, float value, float held) => f switch
    {
        CompareFunction.Always => true, CompareFunction.Never => false,
        CompareFunction.Less => value < held, CompareFunction.LessEqual => value <= held, CompareFunction.Equal => value == held,
        CompareFunction.GreaterEqual => value >= held, CompareFunction.Greater => value > held, _ => value != held,
    };

    [Test(Gpu = true)]
    public static void EveryDepthComparisonLetsThroughWhatItShould()
    {
        var gpu = GpuLab.Device;
        foreach (var format in new[] { DepthFormat.Depth16, DepthFormat.Depth24, DepthFormat.Depth24Stencil8 })
        {
            using var target = GpuLab.Target(3, 1, depth: format);
            foreach (var function in Enum.GetValues<CompareFunction>())
            {
                gpu.SetRenderTarget(target);
                gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Black, .5f, 0);
                gpu.DepthStencilState = new DepthStencilState { DepthBufferFunction = function };
                for (int i = 0; i < 3; i++)
                    GpuLab.DrawFlat(GpuLab.Quad(-1 + i * 2 / 3f, -1, -1 + (i + 1) * 2 / 3f, 1, .25f + i * .25f, Color.White));
                var p = GpuLab.Pixels(target);
                for (int i = 0; i < 3; i++)
                    Check.That(p[i].R > 128 == Passes(function, .25f + i * .25f, .5f), $"{format}: {function} of {.25f + i * .25f} against .5");
            }
        }
        gpu.DepthStencilState = DepthStencilState.Default;
    }

    [Test(Gpu = true)]
    public static void DepthIsWrittenOnlyWhenAsked()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 2);
        Color Second(DepthStencilState first)
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            gpu.DepthStencilState = first;
            GpuLab.DrawQuad(Color.Red, .3f);
            gpu.DepthStencilState = DepthStencilState.Default;
            GpuLab.DrawQuad(Color.Blue, .6f);
            return GpuLab.Pixels(target)[0];
        }
        Check.That(Second(DepthStencilState.Default) == Color.Red, "written: the far one is hidden");
        Check.That(Second(DepthStencilState.DepthRead) == Color.Blue, "read only: it is not");
        Check.That(Second(DepthStencilState.None) == Color.Blue, "off: neither tested nor written");
    }

    [Test(Gpu = true)]
    public static void EveryStencilOperationChangesTheValueAsNamed()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 2);
        foreach (var operation in Enum.GetValues<StencilOperation>())
            foreach (int held in new[] { 0, 7, 255 })
            {
                int expected = operation switch
                {
                    StencilOperation.Keep => held, StencilOperation.Zero => 0, StencilOperation.Replace => 9,
                    StencilOperation.Increment => held + 1 & 255, StencilOperation.Decrement => held - 1 & 255,
                    StencilOperation.IncrementSaturation => Math.Min(255, held + 1), StencilOperation.DecrementSaturation => Math.Max(0, held - 1),
                    _ => ~held & 255,
                };
                gpu.SetRenderTarget(target);
                gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Color.Black, 1, held);
                gpu.DepthStencilState = new DepthStencilState { StencilEnable = true, StencilPass = operation, ReferenceStencil = 9 };
                GpuLab.DrawQuad(Color.Red);
                gpu.DepthStencilState = new DepthStencilState { DepthBufferEnable = false, StencilEnable = true, StencilFunction = CompareFunction.Equal, ReferenceStencil = expected };
                GpuLab.DrawQuad(Color.Lime);
                Check.That(GpuLab.Pixels(target)[0] == Color.Lime, $"{operation} of {held} gives {expected}");
            }
        gpu.DepthStencilState = DepthStencilState.Default;
    }

    [Test(Gpu = true)]
    public static void StencilFailsMasksAndSidesHaveTheirOwnRules()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 2);
        bool Holds(int value, Action write)
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Color.Black, .5f, 1);
            write();
            gpu.DepthStencilState = new DepthStencilState { DepthBufferEnable = false, StencilEnable = true, StencilFunction = CompareFunction.Equal, ReferenceStencil = value };
            gpu.RasterizerState = RasterizerState.CullNone;
            GpuLab.DrawQuad(Color.Lime);
            gpu.DepthStencilState = DepthStencilState.Default;
            return GpuLab.Pixels(target)[0] == Color.Lime;
        }
        var each = new DepthStencilState { StencilEnable = true, StencilFail = StencilOperation.Zero, StencilDepthBufferFail = StencilOperation.Increment, StencilPass = StencilOperation.Replace, ReferenceStencil = 1, StencilFunction = CompareFunction.Equal };
        Check.That(Holds(2, () => { gpu.DepthStencilState = each; GpuLab.DrawQuad(Color.Red, .7f); }), "the depth test failed");
        Check.That(Holds(0, () => { gpu.DepthStencilState = each; gpu.ReferenceStencil = 5; GpuLab.DrawQuad(Color.Red, .2f); }), "the stencil test failed, by the device's own reference");
        Check.That(Holds(0x31, () =>
        {
            gpu.DepthStencilState = new DepthStencilState { StencilEnable = true, StencilPass = StencilOperation.Replace, ReferenceStencil = 0xFF, StencilWriteMask = 0x31 };
            GpuLab.DrawQuad(Color.Red, .2f);
        }), "only the masked bits are written");
        Check.That(Holds(7, () =>
        {
            gpu.DepthStencilState = new DepthStencilState { StencilEnable = true, StencilPass = StencilOperation.Replace, StencilFunction = CompareFunction.Equal, StencilMask = 0, ReferenceStencil = 7 };
            GpuLab.DrawQuad(Color.Red, .2f);
        }), "a comparison of no bits is equal");
        var sides = new DepthStencilState { StencilEnable = true, TwoSidedStencilMode = true, StencilPass = StencilOperation.Increment, CounterClockwiseStencilPass = StencilOperation.Decrement };
        void Side(bool back)
        {
            gpu.DepthStencilState = sides;
            gpu.RasterizerState = RasterizerState.CullNone;
            var quad = GpuLab.Quad(-1, -1, 1, 1, .2f, Color.Red);
            if (back) Array.Reverse(quad);
            GpuLab.DrawFlat(quad);
        }
        Check.That(Holds(2, () => Side(false)), "a clockwise face adds");
        Check.That(Holds(0, () => Side(true)), "a counter-clockwise one takes away");
        gpu.RasterizerState = RasterizerState.CullCounterClockwise;
    }

    [Test(Gpu = true)]
    public static void CullingLeavesOutTheNamedSide()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(2, 1);
        var clockwise = GpuLab.Quad(-1, -1, 0, 1, .5f, Color.White);
        var counter = GpuLab.Quad(0, -1, 1, 1, .5f, Color.White);
        Array.Reverse(counter);
        foreach (var (state, left, right) in new[] { (RasterizerState.CullNone, true, true), (RasterizerState.CullClockwise, false, true), (RasterizerState.CullCounterClockwise, true, false) })
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            gpu.RasterizerState = state;
            GpuLab.DrawFlat(clockwise);
            GpuLab.DrawFlat(counter);
            var p = GpuLab.Pixels(target);
            Check.That(p[0].R > 128 == left && p[1].R > 128 == right, state.CullMode + ": " + p[0] + " " + p[1]);
        }
    }

    [Test(Gpu = true)]
    public static void WireFramesLeaveTheInsideOpen()
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(16, 16);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Black);
        gpu.RasterizerState = new RasterizerState { FillMode = FillMode.WireFrame, CullMode = CullMode.None };
        GpuLab.DrawFlat(new(new(-.9f, -.9f, .5f), Color.White), new(new(-.9f, .9f, .5f), Color.White), new(new(.9f, -.9f, .5f), Color.White));
        gpu.RasterizerState = RasterizerState.CullCounterClockwise;
        var p = GpuLab.Pixels(target);
        int lit = p.Count(c => c.R > 128);
        Check.That(lit is > 20 and < 70, "only its lines: " + lit);
        Check.That(p[11 * 16 + 4].R == 0, "its inside is open");
    }

    [Test(Gpu = true)]
    public static void DepthBiasMovesADecalOffItsWall()
    {
        var gpu = GpuLab.Device;
        foreach (var format in new[] { DepthFormat.Depth16, DepthFormat.Depth24 })
        {
            using var target = GpuLab.Target(4, 4, depth: format);
            Color Drawn(float bias, float slope)
            {
                gpu.SetRenderTarget(target);
                gpu.Clear(Color.Black);
                gpu.RasterizerState = RasterizerState.CullCounterClockwise;
                var wall = GpuLab.Quad(-1, -1, 1, 1, .5f, Color.Red);
                for (int i = 0; i < wall.Length; i++) wall[i].Position.Z = .5f + wall[i].Position.X * .2f;
                GpuLab.DrawFlat(wall);
                gpu.DepthStencilState = new DepthStencilState { DepthBufferFunction = CompareFunction.Less };
                gpu.RasterizerState = new RasterizerState { DepthBias = bias, SlopeScaleDepthBias = slope };
                for (int i = 0; i < wall.Length; i++) wall[i].Color = Color.Blue;
                GpuLab.DrawFlat(wall);
                gpu.DepthStencilState = DepthStencilState.Default;
                return GpuLab.Pixels(target)[5];
            }
            Check.That(Drawn(0, 0) == Color.Red, format + ": the same depth is not less");
            Check.That(Drawn(-.001f, 0) == Color.Blue, format + ": a bias towards the eye is");
            Check.That(Drawn(.001f, 0) == Color.Red, format + ": one away is not");
            Check.That(Drawn(0, -1) == Color.Blue, format + ": by its slope");
        }
        // How far: a bias of .1 passes what is nearer by less and not by more, whatever format was drawn with before.
        using (var small = GpuLab.Target(2, 2, depth: DepthFormat.Depth16))
        using (var large = GpuLab.Target(2, 2, depth: DepthFormat.Depth24))
        {
            gpu.RasterizerState = new RasterizerState { DepthBias = -.1f };
            foreach (var target in new[] { small, large, small, large })
            {
                gpu.SetRenderTarget(target);
                gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Black, .5f, 0);
                GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .59f, Color.White));
                GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 1, .61f, Color.White));
                var p = GpuLab.Pixels(target);
                Check.That(p[0].R > 128, $"{target.DepthStencilFormat}: .59 less .1 is before .5");
                Check.That(p[1].R < 128, $"{target.DepthStencilFormat}: .61 less .1 is not");
                gpu.RasterizerState = new RasterizerState { DepthBias = -.1f };
            }
            gpu.RasterizerState = RasterizerState.CullCounterClockwise;
        }
    }

    [Test(Gpu = true)]
    public static void ABiasKeepsItsSizeWhenOnlyTheTargetChanges()
    {
        var gpu = GpuLab.Device;
        using var small = GpuLab.Target(2, 2, depth: DepthFormat.Depth16);
        using var large = GpuLab.Target(2, 2, depth: DepthFormat.Depth24);
        gpu.RasterizerState = new RasterizerState { DepthBias = -.1f };
        foreach (var target in new[] { large, small, large })
        {
            gpu.SetRenderTarget(target);
            gpu.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Black, .5f, 0);
            GpuLab.DrawFlat(GpuLab.Quad(-1, -1, 0, 1, .59f, Color.White));
            GpuLab.DrawFlat(GpuLab.Quad(0, -1, 1, 1, .61f, Color.White));
        }
        gpu.RasterizerState = RasterizerState.CullCounterClockwise;
        foreach (var target in new[] { large, small })
        {
            var p = GpuLab.Pixels(target);
            Check.That(p[0].R > 128 && p[1].R < 128, $"{target.DepthStencilFormat}: a bias of .1 is .1, not what the format before made of it: {p[0]} {p[1]}");
        }
    }

    static Color[] Sampled(Texture2D texture, SamplerState sampler, float from, float to, int width = 16)
    {
        var gpu = GpuLab.Device;
        using var target = GpuLab.Target(width, 1);
        gpu.SetRenderTarget(target);
        gpu.Clear(Color.Magenta);
        using var effect = new BasicEffect(gpu) { TextureEnabled = true, Texture = texture };
        gpu.SamplerStates[0] = sampler;
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, Textured(-1, -1, 1, 1, .5f, from, .5f, to, .5f), 0, 2);
        return GpuLab.Pixels(target);
    }

    [Test(Gpu = true)]
    public static void AddressesWrapClampAndMirror()
    {
        using var ramp = GpuLab.Picture(4, 1, (x, _) => new Color(x * 60 + 20, 0, 0));
        int[] Texels(TextureAddressMode mode) =>
            [.. Sampled(ramp, new SamplerState { Filter = TextureFilter.Point, AddressU = mode, AddressV = mode, AddressW = mode }, -1, 3).Select(c => (c.R - 20) / 60)];
        Check.That(Texels(TextureAddressMode.Wrap).SequenceEqual([0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3]), "wrapped");
        Check.That(Texels(TextureAddressMode.Clamp).SequenceEqual([0, 0, 0, 0, 0, 1, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3]), "clamped");
        Check.That(Texels(TextureAddressMode.Mirror).SequenceEqual([3, 2, 1, 0, 0, 1, 2, 3, 3, 2, 1, 0, 0, 1, 2, 3]), "mirrored");
    }

    [Test(Gpu = true)]
    public static void FiltersMixTexelsAndLevelsAsNamed()
    {
        var gpu = GpuLab.Device;
        // The first level black and white halves, the second all red, the third all green.
        using var texture = new Texture2D(gpu, 4, 4, true, SurfaceFormat.Color);
        texture.SetData([.. Enumerable.Range(0, 16).Select(i => i % 4 < 2 ? Color.Black : Color.White)]);
        texture.SetData(1, null, [.. Enumerable.Repeat(Color.Red, 4)], 0, 4);
        texture.SetData(2, null, [Color.Lime], 0, 1);
        SamplerState With(TextureFilter filter, float bias = 0, int top = 0) =>
            new() { Filter = filter, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, MipMapLevelOfDetailBias = bias, MaxMipLevel = top, MaxAnisotropy = 8 };

        foreach (var filter in Enum.GetValues<TextureFilter>())
        {
            bool magnifiesSmooth = filter is TextureFilter.Linear or TextureFilter.Anisotropic or TextureFilter.LinearMipPoint or TextureFilter.MinPointMagLinearMipLinear or TextureFilter.MinPointMagLinearMipPoint;
            Check.That(Sampled(texture, With(filter), 0, 1, 32).Any(c => c.R is > 10 and < 245) == magnifiesSmooth, filter + " magnified");
        }
        Color At(TextureFilter filter, float bias, int top = 0) => Sampled(texture, With(filter, bias, top), 0, 1, 4)[0];
        GpuLab.Same(At(TextureFilter.Point, 1), Color.Red, "a bias of one level");
        GpuLab.Same(At(TextureFilter.Point, 5), Color.Lime, "past the last level it stays there");
        GpuLab.Same(At(TextureFilter.Point, 0, 2), Color.Lime, "no larger level than MaxMipLevel");
        var between = At(TextureFilter.Linear, 1.5f);
        Check.That(between.R is > 90 and < 165 && between.G is > 90 and < 165, "between two levels: " + between);
        GpuLab.Same(At(TextureFilter.LinearMipPoint, 1.4f), Color.Red, "the nearest level");
        between = At(TextureFilter.PointMipLinear, 1.5f);
        Check.That(between.R is > 90 and < 165 && between.G is > 90 and < 165, "points between two levels: " + between);
    }

    [Test(Gpu = true)]
    public static void AMinifiedPictureTakesASmallerLevel()
    {
        var gpu = GpuLab.Device;
        using var texture = new Texture2D(gpu, 64, 1, true, SurfaceFormat.Color);
        for (int level = 0; level < texture.LevelCount; level++)
        {
            int n = Math.Max(1, 64 >> level);
            texture.SetData(level, null, [.. Enumerable.Repeat(new Color(level * 30, 0, 0), n)], 0, n);
        }
        Check.That(Sampled(texture, SamplerState.PointClamp, 0, 1, 16)[8].R == 60, "four texels a pixel: the second level");
        Check.That(Sampled(texture, SamplerState.PointClamp, 0, 4, 16)[1].R is 120, "sixteen: the fourth");
    }
}
