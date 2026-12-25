using CodexECS;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>Dithered fades: the pattern, and what smoothing over time makes of it.</summary>
static class GpuFadeTests
{
    static readonly RenderQuality Smoothed = GpuScene.Plain with { TemporalSmoothing = true };
    // The face of the box towards the camera, well inside its edges: 16 by 12 pixels.
    const int Left = 40, Top = 28, Wide = 16, High = 12;

    static List<float> Patch(Vector4[] light)
    {
        var values = new List<float>();
        for (int y = Top; y < Top + High; y++) for (int x = Left; x < Left + Wide; x++) values.Add(light[y * GpuScene.Width + x].X);
        return values;
    }

    static GpuScene Scene(RenderQuality quality, float backdrop, Color? tint, out int box)
    {
        var s = new GpuScene(quality);
        s.Frame.Backdrop = new Vector3(backdrop);
        box = s.Put("box", 0, 1, -2, tint, scale: 6);
        return s;
    }

    [Test]
    public static void ThePatternTakesEveryPlaceIn16Frames()
    {
        Check.That(Enumerable.Range(100, 16).Select(DitherPattern.Shift).Distinct().Count() == 16 && DitherPattern.Shift(3) == DitherPattern.Shift(19), "all of them, and again");
        Check.That(RenderQuality.Ultra.SmoothDither && RenderQuality.Low.SmoothDither, "smooth unless a game says otherwise");
    }

    [Test(Gpu = true)]
    public static void AShareOfThePixelsIsDrawnAndTwoFillThePlace()
    {
        using var s = Scene(GpuScene.Plain, 0, null, out int box);
        s.World.Add(box, new DitheredFade { Shown = 1 });
        float whole = Patch(s.Draw().Light()).Average();
        Check.That(whole > .1f && Patch(s.Frame.Scene == null ? [] : s.Light()).All(v => v > .1f), "with 1 all of it is there: " + whole);
        for (int k = 0; k <= 16; k++)
        {
            s.World.Get<DitheredFade>(box) = new() { Shown = k / 16f };
            var one = Patch(s.Draw().Light());
            Check.That(one.Count(v => v > .1f) == Wide * High * k / 16, $"{k} of 16 pixels: {one.Count(v => v > .1f)} of {one.Count}");
            s.World.Get<DitheredFade>(box) = new() { Shown = 1 - k / 16f, Complement = true };
            var other = Patch(s.Draw().Light());
            Check.That(one.Zip(other).All(p => p.First > .1f != p.Second > .1f), $"{k} of 16: the other draws what this leaves out");
        }
    }

    [Test(Gpu = true)]
    public static void SmoothingMakesAnEvenFadeOfTheDots()
    {
        // A bright thing before the dark, and a dark one before the bright.
        foreach (bool bright in new[] { true, false })
            foreach (float shown in new[] { .125f, .25f, .5f, .75f, .875f })
            {
                float back = bright ? .02f : 1;
                using var s = Scene(Smoothed, back, bright ? null : new Color(40, 40, 40), out int box);
                float solid = Patch(s.Draw().Light()).Average(), wanted = back + (solid - back) * shown, range = Math.Abs(solid - back);
                s.World.Add(box, new DitheredFade { Shown = shown });
                s.Draw(48);
                float worst = 0, sum = 0;
                for (int i = 0; i < 16; i++)
                    foreach (float v in Patch(GpuLab.Values((Microsoft.Xna.Framework.Graphics.RenderTarget2D)s.Draw().Frame.Shown))) { worst = Math.Max(worst, Math.Abs(v - wanted)); sum += v; }
                float mean = sum / 16 / (Wide * High);
                Check.That(Math.Abs(mean - wanted) < .06f * range, $"shown {shown}: {mean} on average, not {wanted}");
                Check.That(worst < .25f * range, $"shown {shown}: a pixel is {worst / range:0.00} of the range off");
            }
    }

    [Test(Gpu = true)]
    public static void ItCanBeSwitchedOff()
    {
        using var s = Scene(Smoothed with { SmoothDither = false }, .02f, null, out int box);
        s.World.Add(box, new DitheredFade { Shown = .5f });
        s.Draw(20);
        Check.That(s.Frame.DitherShift == Vector2.Zero && !s.Frame.Temporal.Fades, "the pattern stands still");
        s.Frame.Quality = Smoothed;
        var places = new HashSet<Vector2>();
        for (int i = 0; i < 16; i++) places.Add(s.Draw().Frame.DitherShift);
        Check.That(places.Count == 16 && s.Frame.Temporal.Fades, "and moves again");
        s.Frame.Quality = GpuScene.Plain;
        Check.That(s.Draw().Frame.DitherShift == Vector2.Zero, "without frames to blend it stands still by itself");
    }
}
