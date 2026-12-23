using System.Numerics;
using CodexECS;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;
using CodexEngine.Waters;

namespace CodexEngine.Tests;

/// <summary>The water's height on the CPU, against the sums the shader makes.</summary>
static class WaterTests
{
    static WaterSurface Sea(float choppiness = .6f) => new() { SwellHeight = 1.2f, SwellLength = 25, Spread = .6f, Choppiness = choppiness, Direction = .4f, Seed = 3 };

    static WaterSwell Swell(in WaterSurface of) { var s = new WaterSwell(); s.Set(in of); return s; }

    /// <summary>SwellAt of WaterSwell.inc.slang: where a point that stood at `from`, reckoned from (x, z), is moved to.</summary>
    static Vector3 Moved(WaterSwell swell, double x, double z, Vector2 from, double seconds)
    {
        var at = new Vector3(from.X, 0, from.Y);
        for (int i = 0; i < swell.Count; i++)
        {
            var w = swell.Waves[i];
            var (s, c) = MathF.SinCos(w.Z * (w.X * from.X + w.Y * from.Y) + swell.Phase(i, x, z, seconds));
            at += new Vector3(w.X * swell.Choppiness * w.W * c, w.W * s, w.Y * swell.Choppiness * w.W * c);
        }
        return at;
    }

    [Test]
    public static void TheHeightIsWhereTheShaderPutsTheSurface()
    {
        foreach (float choppiness in new[] { 0, .5f, 1 })
        {
            var swell = Swell(Sea(choppiness));
            for (int i = 0; i < 200; i++)
            {
                double x = 5000 + i * 3.7, z = -2000 + i * 1.9, seconds = 86400 + i * .31;
                var from = new Vector2(i % 13 - 6, i % 7 - 3);
                var shown = Moved(swell, x, z, from, seconds);
                Check.Near(swell.Above(x + shown.X, z + shown.Z, seconds), shown.Y, .02f, $"choppiness {choppiness}, point {i}");
            }
        }
    }

    [Test]
    public static void TheNormalIsTheSurfacesOwn()
    {
        var swell = Swell(Sea());
        for (int i = 0; i < 50; i++)
        {
            double x = i * 2.3, z = i * 1.1;
            swell.Above(x, z, i, out var normal);
            const float Step = .05f;
            float dx = (swell.Above(x + Step, z, i) - swell.Above(x - Step, z, i)) / (2 * Step), dz = (swell.Above(x, z + Step, i) - swell.Above(x, z - Step, i)) / (2 * Step);
            Check.Near(Vector3.Distance(normal, Vector3.Normalize(new(-dx, 1, -dz))), 0, .03f, $"at {i}");
        }
    }

    [Test]
    public static void ASwellIsAsHighAsItSays()
    {
        var swell = Swell(Sea(0));
        double sum = 0;
        const int Many = 20000;
        for (int i = 0; i < Many; i++) { float h = swell.Above(i * 7.31, i * 3.17, i * .7); sum += h * h; }
        Check.Near((float)(4 * Math.Sqrt(sum / Many)), 1.2f, .12f, "four times the root of the mean square");
        Check.That(Swell(new WaterSurface { SwellLength = 10 }).Above(3, 4, 5) == 0, "still water is level");
        Check.Near(Swell(Sea()).Above(10, 20, 30), Swell(Sea()).Above(10, 20, 30), 0, "the same sea twice");
        Check.That(Swell(Sea() with { SwellHeight = 20, SwellLength = 10, Choppiness = 1 }).Choppiness < .2f, "crests never fold");
    }

    [Test]
    public static void AFieldKnowsWhereItsWatersLie()
    {
        var world = new EcsWorld();
        world.SetService(new WaterField());
        var surfaces = world.Filter().With<WaterSurface>().With<WorldTransform>().Build(gateSystem: false);
        void Lay(Vector3 at, Vector2 size, float turned = 0)
        {
            int id = world.Create();
            world.Add(id, new WorldTransform { Position = at, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, turned), Scale = 1 });
            world.Add(id, new WaterSurface { Size = size });
        }
        Lay(new(0, -2, 0), default);
        Lay(new(100, 5, 100), new(40, 4), MathF.PI / 2);
        var field = world.Service<WaterField>();
        field.Refresh(world, surfaces);
        Check.That(field.TryHeight(0, 0, out float sea, out _) && sea == -2, "the sea is everywhere");
        Check.That(field.TryHeight(100, 115, out float pool, out _) && pool == 5, "the pool over it, its long side turned along z");
        Check.That(field.TryHeight(115, 100, out float past, out _) && past == -2, "past its short side the sea again");
        Check.Near(field.Depth(new(0, -5, 0)), 3, 1e-5f, "three metres down");
    }

    [Test]
    public static void AskingAllocatesNothing()
    {
        var swell = Swell(Sea());
        swell.Above(1, 2, 3);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) swell.Above(i, 2, 3, out _);
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "no allocation");
    }

    [Test]
    public static void TheMeshIsFineBelowAndReachesTheHorizon()
    {
        var rings = WaterRenderer.Rings(160);
        for (int i = 1; i < rings.Count; i++) Check.That(rings[i] > rings[i - 1], "outward");
        Check.That(rings[1] < .2f && rings[^1] >= 24000, "from a hand's width to past the horizon");
        Check.That(rings.Count < 420, $"in few rings: {rings.Count}");
    }
}
