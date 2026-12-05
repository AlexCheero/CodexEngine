using CodexEngine.Navigation;

namespace CodexEngine.Tests;

/// <summary>Moving-disc predicates (<see cref="DiscMotion"/>) and the bounded local path on a raster (<see cref="RasterLocalPath"/>).</summary>
static class DiscMotionTests
{
    static uint seed;
    static int Rand(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 8) % (uint)n); }

    // The relative motion sampled finely over the horizon in doubles: the closest approach.
    static double Closest(int ax, int az, int bx, int bz, int vx, int vz, int ux, int uz, int horizon)
    {
        double best = double.MaxValue;
        for (int i = 0; i <= 4000; i++)
        {
            double t = horizon * i / 4000.0;
            double dx = ax - bx + (vx - ux) * t, dz = az - bz + (vz - uz) * t;
            best = Math.Min(best, Math.Sqrt(dx * dx + dz * dz));
        }
        return best;
    }

    [Test]
    public static void PredictsClearanceMatchesSampledApproach()
    {
        seed = 11;
        int checkedPairs = 0, unsafePairs = 0;
        for (int q = 0; q < 4000; q++)
        {
            int ax = Rand(4001) - 2000, az = Rand(4001) - 2000, bx = ax + Rand(1601) - 800, bz = az + Rand(1601) - 800;
            int vx = Rand(121) - 60, vz = Rand(121) - 60, ux = Rand(121) - 60, uz = Rand(121) - 60;
            int gap = 50 + Rand(500), horizon = 1 + Rand(10);
            bool safe = DiscMotion.PredictsClearance(ax, az, bx, bz, gap, vx, vz, ux, uz, horizon);
            double now = Math.Sqrt((double)(ax - bx) * (ax - bx) + (double)(az - bz) * (az - bz));
            if (now < gap)
            {
                Check.That(safe == ((long)vx * (ax - bx) + (long)vz * (az - bz) >= 0), "inside the gap: safe exactly when not closing");
                continue;
            }
            double closest = Closest(ax, az, bx, bz, vx, vz, ux, uz, horizon);
            // Integer truncation moves the closest point by under two units.
            if (closest >= gap + 2) Check.That(safe, $"clear approach {closest:0.0} >= {gap} judged unsafe");
            if (closest < gap - 2) { Check.That(!safe, $"approach {closest:0.0} < {gap} judged safe"); unsafePairs++; }
            checkedPairs++;
        }
        Check.That(unsafePairs > checkedPairs / 20, "a fair share of unsafe pairs");
        // Head-on: two bodies 1000 apart closing at 30 a tick each are unsafe over 6 ticks for a gap of 700, safe for 600.
        Check.That(!DiscMotion.PredictsClearance(0, 0, 1000, 0, 700, 30, 0, -30, 0, 6), "head-on closing into the gap");
        Check.That(DiscMotion.PredictsClearance(0, 0, 1000, 0, 600, 30, 0, -30, 0, 6), "head-on stopping short of the gap");
        Check.That(DiscMotion.PredictsClearance(0, 0, 1000, 0, 700, 0, 30, 0, 0, 6), "a turn away is safe");
        Check.That(DiscMotion.PredictsClearance(0, 0, 0, 0, 100, 0, 0, 0, 0, 6), "a still pair at one point is safe (no closing)");
    }

    [Test]
    public static void RotateAndSweepTouchesPoint()
    {
        DiscMotion.Rotate(1000, 0, 0, 1000, out int rx, out int rz);
        Check.That(rx == 0 && rz == 1000, "a quarter turn of +X is +Z");
        DiscMotion.Rotate(300, 400, 866, -500, out rx, out rz);
        Check.That(rx == (int)((300L * 866 + 400L * 500) / 1000) && rz == (int)((-300L * 500 + 400L * 866) / 1000), "minus 30 degrees, truncated");
        // Touching is not a hit; one unit closer is.
        Check.That(!DiscMotion.SweepTouchesPoint(0, 0, 1000, 0, 500, 100, 100), "a sweep tangent to the point misses");
        Check.That(DiscMotion.SweepTouchesPoint(0, 0, 1000, 0, 500, 99, 100), "a sweep one unit inside hits");
        Check.That(DiscMotion.SweepTouchesPoint(0, 0, 0, 0, 30, 40, 51) && !DiscMotion.SweepTouchesPoint(0, 0, 0, 0, 30, 40, 50), "a still disc");
        Check.That(!DiscMotion.SweepTouchesPoint(0, 0, 1000, 0, 1100, 0, 100) && DiscMotion.SweepTouchesPoint(0, 0, 1000, 0, 1099, 0, 100), "beyond the end cap");
        seed = 3;
        for (int q = 0; q < 3000; q++)
        {
            int ax = Rand(2001) - 1000, az = Rand(2001) - 1000, bx = ax + Rand(401) - 200, bz = az + Rand(401) - 200;
            int px = Rand(2001) - 1000, pz = Rand(2001) - 1000, r = Rand(600);
            double best = double.MaxValue;
            for (int i = 0; i <= 2000; i++)
            {
                double t = i / 2000.0, dx = ax + (bx - ax) * t - px, dz = az + (bz - az) * t - pz;
                best = Math.Min(best, Math.Sqrt(dx * dx + dz * dz));
            }
            bool hit = DiscMotion.SweepTouchesPoint(ax, az, bx, bz, px, pz, r);
            if (best < r - 0.5) Check.That(hit, $"sweep passes {best:0.00} < {r} but misses");
            if (best > r + 0.5) Check.That(!hit, $"sweep passes {best:0.00} > {r} but hits");
        }
    }

    static NavigationRaster Walled(int side, Func<int, int, bool> blocked)
    {
        var t = new byte[side * side];
        for (int z = 0; z < side; z++) for (int x = 0; x < side; x++) t[z * side + x] = (byte)(blocked(x, z) ? 1 : 0);
        return new NavigationRaster(side, side, 100, -side * 50, -side * 50, t);
    }

    [Test]
    public static void LocalPathStepsRoundAWall()
    {
        // A wall across x = 0 from z = -600 to +600 (cells 20 of 40); a body at (-300, 0) bound for (300, 0).
        var raster = Walled(40, (x, z) => x == 20 && z >= 14 && z <= 25);
        var path = new RasterLocalPath(16);
        Check.That(path.Step(raster, -300, 0, -500, 200, 40, 8, out int tx, out int tz) && tx == -500 && tz == 200, "a clear sweep answers the goal");
        Check.That(path.Step(raster, -300, 0, 300, 0, 40, 16, out tx, out tz), "a way round the wall is found");
        Check.That(raster.ClearSweep(-300, 0, tx, tz, 40), "the step is swept clear");
        Check.That(Math.Abs(tz) >= 550 && tx < 0, $"the step goes to the wall's end ({tx}, {tz})");
        // Walking it repeatedly reaches the goal.
        int x = -300, z = 0, steps = 0;
        while ((x != 300 || z != 0) && steps < 20)
        {
            Check.That(path.Step(raster, x, z, 300, 0, 40, 16, out tx, out tz), $"step {steps} from ({x}, {z})");
            x = tx; z = tz; steps++;
        }
        Check.That(x == 300 && z == 0 && steps <= 4, $"the goal is reached in {steps} steps");
        // Outside the window, or behind a closed wall: no step.
        Check.That(!path.Step(raster, -300, 0, 300, 0, 40, 3, out _, out _), "a goal outside the window");
        var closed = Walled(40, (x2, z2) => x2 == 20);
        Check.That(!path.Step(closed, -300, 0, 300, 0, 40, 16, out _, out _), "a closed wall has no local path");
        // Deterministic, and no allocation once built.
        path.Step(raster, -300, 50, 300, -50, 40, 16, out int ax, out int az);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) path.Step(raster, -300, 50, 300, -50, 40, 16, out tx, out tz);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.That(tx == ax && tz == az, "the same query gives the same step");
        Check.That(allocated == 0, $"{allocated} B allocated by 200 queries");
    }
}
