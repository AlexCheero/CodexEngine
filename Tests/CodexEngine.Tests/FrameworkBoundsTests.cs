using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>Boxes, spheres, frustums, rays and planes against points sampled from them.</summary>
static class FrameworkBoundsTests
{
    static bool Refuses<T>(Action call) where T : Exception
    {
        try { call(); return false; }
        catch (T) { return true; }
    }

    static Vector3 Mix(Vector3 a, Vector3 b, float x, float y, float z) => new(a.X + (b.X - a.X) * x, a.Y + (b.Y - a.Y) * y, a.Z + (b.Z - a.Z) * z);

    /// <summary>How far a point is outside a box; 0 inside.</summary>
    static float Outside(BoundingBox box, Vector3 p)
    {
        float x = MathF.Max(0, MathF.Max(box.Min.X - p.X, p.X - box.Max.X)), y = MathF.Max(0, MathF.Max(box.Min.Y - p.Y, p.Y - box.Max.Y)), z = MathF.Max(0, MathF.Max(box.Min.Z - p.Z, p.Z - box.Max.Z));
        return MathF.Sqrt(x * x + y * y + z * z);
    }

    static float Farthest(BoundingBox box, Vector3 p) => box.GetCorners().Max(c => Vector3.Distance(c, p));

    [Test]
    public static void BoxesAgainstPointsBoxesAndSpheres()
    {
        var s = new MathSamples(61);
        int[] seen = new int[3], seenSpheres = new int[3];
        for (int i = 0; i < 3000; i++)
        {
            BoundingBox a = s.Box(4), b = s.Box(4);
            if (i % 5 == 0) b = new(Mix(a.Min, a.Max, .1f, .2f, .3f), Mix(a.Min, a.Max, .9f, .8f, 1));
            var p = s.V3(5);
            Check.That(a.Contains(p) == (Outside(a, p) == 0 ? ContainmentType.Contains : ContainmentType.Disjoint), "a point is in a box or it is not");

            bool overlap = a.Min.X <= b.Max.X && b.Min.X <= a.Max.X && a.Min.Y <= b.Max.Y && b.Min.Y <= a.Max.Y && a.Min.Z <= b.Max.Z && b.Min.Z <= a.Max.Z;
            bool within = b.GetCorners().All(c => Outside(a, c) == 0);
            var expected = within ? ContainmentType.Contains : overlap ? ContainmentType.Intersects : ContainmentType.Disjoint;
            Check.That(a.Contains(b) == expected && a.Intersects(b) == overlap && b.Intersects(a) == overlap, $"{a} against {b}: {expected}");
            seen[(int)expected]++;

            var ball = s.Sphere(4);
            if (i % 5 == 1) ball = new((a.Min + a.Max) / 2, .05f); else if (i % 5 == 2) ball.Radius *= 6;
            float gap = Outside(a, ball.Center);
            bool touch = gap <= ball.Radius;
            if (MathF.Abs(gap - ball.Radius) < 1e-4f) continue;
            float room = MathF.Min(MathF.Min(MathF.Min(ball.Center.X - a.Min.X, a.Max.X - ball.Center.X), MathF.Min(ball.Center.Y - a.Min.Y, a.Max.Y - ball.Center.Y)), MathF.Min(ball.Center.Z - a.Min.Z, a.Max.Z - ball.Center.Z));
            expected = room >= ball.Radius ? ContainmentType.Contains : touch ? ContainmentType.Intersects : ContainmentType.Disjoint;
            Check.That(a.Contains(ball) == expected, $"{a} holds {ball}: {a.Contains(ball)}, not {expected}");
            Check.That(a.Intersects(ball) == touch && ball.Intersects(a) == touch, "box and sphere agree whether they touch");
            seenSpheres[(int)expected]++;
            float farthest = Farthest(a, ball.Center);
            if (MathF.Abs(farthest - ball.Radius) < 1e-4f) continue;
            expected = farthest < ball.Radius ? ContainmentType.Contains : touch ? ContainmentType.Intersects : ContainmentType.Disjoint;
            Check.That(ball.Contains(a) == expected, $"{ball} holds {a}: {ball.Contains(a)}, not {expected}");
        }
        Check.That(seen.All(n => n > 20) && seenSpheres.All(n => n > 5), "every answer came up");
    }

    [Test]
    public static void BoxesMadeFromPointsSpheresAndOthers()
    {
        var s = new MathSamples(62);
        for (int i = 0; i < 200; i++)
        {
            var points = Enumerable.Range(0, s.Whole(1, 12)).Select(_ => s.V3()).ToArray();
            var box = BoundingBox.CreateFromPoints(points);
            Check.That(points.All(p => box.Contains(p) == ContainmentType.Contains), "it holds its points");
            Check.That(box.Min.X == points.Min(p => p.X) && box.Max.Z == points.Max(p => p.Z) && box.Max.Y == points.Max(p => p.Y), "and no more");
            BoundingBox a = s.Box(), b = s.Box(), both = BoundingBox.CreateMerged(a, b);
            Check.That(both.Contains(a) == ContainmentType.Contains && both.Contains(b) == ContainmentType.Contains, "a merged one holds both");
            Check.That(both == BoundingBox.CreateFromPoints(a.GetCorners().Concat(b.GetCorners())), "and is the box of their corners");
            var ball = s.Sphere();
            var around = BoundingBox.CreateFromSphere(ball);
            Check.That((around.Max - around.Min - new Vector3(ball.Radius * 2)).Length() < 1e-3f && ((around.Max + around.Min) / 2 - ball.Center).Length() < 1e-3f, "the box about a sphere");
            var corners = new Vector3[9];
            a.GetCorners(corners);
            Check.That(corners.Take(8).SequenceEqual(a.GetCorners()) && a.GetCorners().Distinct().Count() == 8, "eight corners, the same both ways");
        }
        Check.That(Refuses<ArgumentException>(() => BoundingBox.CreateFromPoints([])), "no points, no box");
        Check.That(Refuses<ArgumentNullException>(() => BoundingBox.CreateFromPoints(null)), "null is no list");
        Check.That(Refuses<ArgumentNullException>(() => default(BoundingBox).GetCorners(null)) && Refuses<ArgumentOutOfRangeException>(() => default(BoundingBox).GetCorners(new Vector3[7])), "room for eight corners is asked");
    }

    [Test]
    public static void SpheresAgainstPointsAndSpheres()
    {
        var s = new MathSamples(63);
        int[] seen = new int[3];
        for (int i = 0; i < 3000; i++)
        {
            BoundingSphere a = s.Sphere(6), b = s.Sphere(6);
            if (i % 5 == 0) b = new(a.Center + s.V3(a.Radius / 4), a.Radius / 3);
            float apart = Vector3.Distance(a.Center, b.Center);
            if (MathF.Abs(apart - a.Radius - b.Radius) < 1e-3f || MathF.Abs(apart + b.Radius - a.Radius) < 1e-3f) continue;
            var expected = apart + b.Radius <= a.Radius ? ContainmentType.Contains : apart <= a.Radius + b.Radius ? ContainmentType.Intersects : ContainmentType.Disjoint;
            Check.That(a.Contains(b) == expected, $"{a} holds {b}: {a.Contains(b)}, not {expected}");
            Check.That(a.Intersects(b) == (expected != ContainmentType.Disjoint), "and touches it");
            seen[(int)expected]++;
            var p = s.V3(6);
            Check.That(a.Contains(p) == (Vector3.Distance(p, a.Center) < a.Radius ? ContainmentType.Contains : ContainmentType.Disjoint), "a point");
        }
        Check.That(seen.All(n => n > 20), "every answer came up");
        var unit = new BoundingSphere(Vector3.Zero, 1);
        Check.That(unit.Contains(Vector3.UnitX) == ContainmentType.Intersects, "a point on the surface");
        Check.That(unit.Contains(new BoundingSphere(Vector3.Zero, 2)) == ContainmentType.Intersects, "a sphere does not hold a bigger one about it");
        Check.That(Refuses<ArgumentException>(() => new BoundingSphere(Vector3.Zero, -1)), "a radius is not negative");
    }

    [Test]
    public static void SpheresMadeFromPointsBoxesAndOthers()
    {
        var s = new MathSamples(64);
        for (int i = 0; i < 300; i++)
        {
            var points = Enumerable.Range(0, s.Whole(1, 20)).Select(_ => s.V3()).ToArray();
            var ball = BoundingSphere.CreateFromPoints(points);
            Check.That(points.All(p => Vector3.Distance(p, ball.Center) <= ball.Radius + 1e-3f), "it holds its points");
            var box = BoundingBox.CreateFromPoints(points);
            Check.That(ball.Radius <= Vector3.Distance(box.Min, box.Max) / 2 * 1.4f + 1e-3f, "and is not much too big");
            BoundingSphere a = s.Sphere(), b = s.Sphere(), both = BoundingSphere.CreateMerged(a, b);
            foreach (var one in new[] { a, b }) Check.That(Vector3.Distance(one.Center, both.Center) + one.Radius <= both.Radius + 2e-3f, "a merged one holds both");
            float apart = Vector3.Distance(a.Center, b.Center);
            Check.Near(both.Radius, MathF.Max(MathF.Max(a.Radius, b.Radius), (apart + a.Radius + b.Radius) / 2), 2e-3f, "and is the smallest that does");
            var boxed = s.Box();
            var about = BoundingSphere.CreateFromBoundingBox(boxed);
            foreach (var c in boxed.GetCorners()) Check.Near(Vector3.Distance(c, about.Center), about.Radius, 1e-3f, "a box's corners lie on its sphere");
            var m = s.Placement();
            var moved = a.Transform(m);
            for (int k = 0; k < 10; k++) Check.That(Vector3.Distance(Vector3.Transform(a.Center + s.Unit() * a.Radius, m), moved.Center) <= moved.Radius * 1.001f + 1e-3f, "a moved sphere holds what was in it");
        }
        Check.That(BoundingSphere.CreateMerged(new(Vector3.Zero, 5), new(Vector3.One, 1)) == new BoundingSphere(Vector3.Zero, 5) && BoundingSphere.CreateMerged(new(Vector3.One, 1), new(Vector3.Zero, 5)) == new BoundingSphere(Vector3.Zero, 5), "one in the other is the other");
        Check.That(Refuses<ArgumentException>(() => BoundingSphere.CreateFromPoints([])) && Refuses<ArgumentNullException>(() => BoundingSphere.CreateFromPoints(null)) && Refuses<ArgumentNullException>(() => BoundingSphere.CreateFromFrustum(null)), "it needs points");
    }

    [Test]
    public static void PlanesCutWhatIsOnBothSides()
    {
        var s = new MathSamples(65);
        for (int i = 0; i < 2000; i++)
        {
            var plane = s.Plane();
            var box = s.Box(6);
            var sides = box.GetCorners().Select(plane.DotCoordinate).ToArray();
            var expected = sides.All(d => d > 0) ? PlaneIntersectionType.Front : sides.All(d => d < 0) ? PlaneIntersectionType.Back : PlaneIntersectionType.Intersecting;
            Check.That(plane.Intersects(box) == expected && box.Intersects(plane) == expected, "a box");
            var ball = s.Sphere(6);
            float off = plane.DotCoordinate(ball.Center);
            expected = off > ball.Radius ? PlaneIntersectionType.Front : off < -ball.Radius ? PlaneIntersectionType.Back : PlaneIntersectionType.Intersecting;
            Check.That(plane.Intersects(ball) == expected && ball.Intersects(plane) == expected, "a sphere");
        }
    }

    /// <summary>The first distance along a ray at which a test holds, by small steps.</summary>
    static float? March(Ray ray, Func<Vector3, bool> inside, float reach = 40, float step = .02f)
    {
        for (float t = 0; t < reach; t += step) if (inside(ray.Position + ray.Direction * t)) return t;
        return null;
    }

    [Test]
    public static void RaysHitWhatMarchingAlongThemHits()
    {
        var s = new MathSamples(66);
        int hits = 0;
        for (int i = 0; i < 250; i++)
        {
            var ray = s.Ray();
            var box = s.Box(6);
            var ball = s.Sphere(6);
            var frustum = Frustum(s);
            void Same(float? got, float? marched, Func<Vector3, float> depth, string what)
            {
                // (a graze between two steps is one the march may miss)
                if (marched is { } m) { Check.That(got is { } g && g <= m + 1e-3f && g >= m - .03f, $"{ray} hits {what} at {got}, by steps at {m}"); hits++; }
                else if (got is { } g) Check.That(depth(ray.Position + ray.Direction * g) < .05f, $"{ray} is said to hit {what} at {g}, where it is not");
            }
            Same(ray.Intersects(box), March(ray, p => Outside(box, p) == 0), p => Outside(box, p), box.ToString());
            Same(ray.Intersects(ball), March(ray, p => Vector3.Distance(p, ball.Center) <= ball.Radius), p => Vector3.Distance(p, ball.Center) - ball.Radius, ball.ToString());
            Same(ray.Intersects(frustum), March(ray, p => Depth(frustum, p) <= 0), p => Depth(frustum, p), "a frustum");
            Check.That(box.Intersects(ray) == ray.Intersects(box) && ball.Intersects(ray) == ray.Intersects(ball) && frustum.Intersects(ray) == ray.Intersects(frustum), "asked from either side");
            var plane = s.Plane();
            if (ray.Intersects(plane) is { } t) Check.Near(plane.DotCoordinate(ray.Position + ray.Direction * t), 0, 1e-2f * MathF.Max(1, t / 10), "where it meets a plane it is on it");
            else Check.That(plane.DotCoordinate(ray.Position) * Vector3.Dot(plane.Normal, ray.Direction) >= -1e-3f, "a ray that misses a plane goes away from it");
        }
        Check.That(hits > 60, $"{hits} hits");
    }

    [Test]
    public static void RaysAlongTheAxes()
    {
        var box = new BoundingBox(-Vector3.One, Vector3.One);
        foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        foreach (var way in new[] { d, -d })
        {
            Check.That(new Ray(way * -3, way).Intersects(box) == 2, $"from outside along {way}");
            Check.That(new Ray(way * 3, way).Intersects(box) == null, "away from it");
            Check.That(new Ray(Vector3.Zero, way).Intersects(box) == 0, "from inside");
            var beside = new Vector3(d.Y, d.Z, d.X) * 2;
            Check.That(new Ray(way * -3 + beside, way).Intersects(box) == null, "past it");
            Check.That(new Ray(way * -3 + new Vector3(d.Z, d.X, d.Y) * -2, way).Intersects(box) == null, "past it on the other side");
        }
        var around = new BoundingBox(-Vector3.One, Vector3.One);
        Check.That(new Ray(Vector3.Zero, Vector3.Zero).Intersects(around) == 0 && new Ray(new Vector3(3, 0, 0), Vector3.Zero).Intersects(around) == null, "of no direction it is where it is");
        Check.That(new Ray(Vector3.Zero, Vector3.UnitX).Intersects(new Plane(Vector3.UnitY, -1)) == null, "along a plane");
        Check.That(new Ray(Vector3.Zero, Vector3.UnitX).Intersects(new Plane(Vector3.UnitX, 5)) == null, "away from a plane");
        Check.That(new Ray(new Vector3(-3, 0, 0), Vector3.UnitX).Intersects(new BoundingSphere(Vector3.Zero, 1)) == 2, "a sphere");
        Check.That(new Ray(new Vector3(3, 0, 0), Vector3.UnitX).Intersects(new BoundingSphere(Vector3.Zero, 1)) == null, "a sphere behind");
        Check.That(Refuses<ArgumentNullException>(() => new Ray().Intersects((BoundingFrustum)null)), "no frustum");
    }

    static BoundingFrustum Frustum(MathSamples s) =>
        new(Matrix.CreateLookAt(s.V3(4), s.V3(4), Vector3.Up) * Matrix.CreatePerspectiveFieldOfView(.5f + s.Whole(0, 10) / 10f, 1.3f, .5f, 12f));

    /// <summary>How far outside a frustum's planes a point is; 0 or less inside.</summary>
    static float Depth(BoundingFrustum f, Vector3 p) =>
        new[] { f.Near, f.Far, f.Left, f.Right, f.Top, f.Bottom }.Max(x => x.DotCoordinate(p));

    /// <summary>A point inside: the corners blended.</summary>
    static Vector3 Within(BoundingFrustum f, MathSamples s)
    {
        var c = f.GetCorners();
        float x = (s.Number(1) + 1) / 2, y = (s.Number(1) + 1) / 2, z = (s.Number(1) + 1) / 2;
        Vector3 near = Vector3.Lerp(Vector3.Lerp(c[0], c[1], x), Vector3.Lerp(c[3], c[2], x), y), far = Vector3.Lerp(Vector3.Lerp(c[4], c[5], x), Vector3.Lerp(c[7], c[6], x), y);
        return Vector3.Lerp(near, far, z);
    }

    [Test]
    public static void AFrustumHoldsWhatItsMatrixProjectsIntoView()
    {
        var s = new MathSamples(67);
        var ndc = new[] { new Vector3(-1, 1, 0), new Vector3(1, 1, 0), new Vector3(1, -1, 0), new Vector3(-1, -1, 0), new Vector3(-1, 1, 1), new Vector3(1, 1, 1), new Vector3(1, -1, 1), new Vector3(-1, -1, 1) };
        for (int i = 0; i < 100; i++)
        {
            var f = Frustum(s);
            var corners = f.GetCorners();
            for (int c = 0; c < 8; c++)
            {
                var h = Vector4.Transform(corners[c], f.Matrix);
                Check.That((new Vector3(h.X, h.Y, h.Z) / h.W - ndc[c]).Length() < 2e-2f, $"corner {c} projects to {ndc[c]}");
            }
            for (int k = 0; k < 40; k++)
            {
                var p = s.V3(12);
                var h = Vector4.Transform(p, f.Matrix);
                if (MathF.Abs(Depth(f, p)) < 1e-3f) continue;
                bool seen = h.W > 0 && MathF.Abs(h.X) <= h.W && MathF.Abs(h.Y) <= h.W && h.Z >= 0 && h.Z <= h.W;
                Check.That(f.Contains(p) == (seen ? ContainmentType.Contains : ContainmentType.Disjoint), $"{p} is {(seen ? "" : "not ")}in view");
                Check.That(f.Contains(Vector3.Lerp(Within(f, s), (corners[0] + corners[6]) / 2, .01f)) == ContainmentType.Contains, "what lies between its corners is in it");
            }
        }
    }

    [Test]
    public static void AFrustumAgainstBoxesSpheresAndPlanes()
    {
        var s = new MathSamples(68);
        int[] boxes = new int[3], balls = new int[3];
        for (int i = 0; i < 1500; i++)
        {
            var f = Frustum(s);
            var box = i % 3 == 0 ? Small(Within(f, s)) : s.Box(12);
            var got = f.Contains(box);
            boxes[(int)got]++;
            Check.That(f.Intersects(box) == (got != ContainmentType.Disjoint) && box.Intersects(f) == f.Intersects(box), "box and frustum agree");
            Check.That((got == ContainmentType.Contains) == box.GetCorners().All(c => Depth(f, c) <= 0), "it holds a box when it holds its corners");
            if (got == ContainmentType.Disjoint)
                for (int k = 0; k < 8; k++) Check.That(Depth(f, Mix(box.Min, box.Max, (s.Number(1) + 1) / 2, (s.Number(1) + 1) / 2, (s.Number(1) + 1) / 2)) > -1e-3f, "no point of a box apart is in it");

            var ball = i % 3 == 0 ? new BoundingSphere(Within(f, s), .1f) : s.Sphere(12);
            got = f.Contains(ball);
            balls[(int)got]++;
            float depth = Depth(f, ball.Center);
            if (MathF.Abs(MathF.Abs(depth) - ball.Radius) > 1e-3f)
                Check.That(got == (depth > ball.Radius ? ContainmentType.Disjoint : depth < -ball.Radius ? ContainmentType.Contains : ContainmentType.Intersects), $"a sphere {depth} from its planes: {got}");
            Check.That(f.Intersects(ball) == (got != ContainmentType.Disjoint) && ball.Intersects(f) == f.Intersects(ball), "sphere and frustum agree");

            var plane = s.Plane();
            var sides = f.GetCorners().Select(plane.DotCoordinate).ToArray();
            Check.That(f.Intersects(plane) == (sides.All(d => d > 0) ? PlaneIntersectionType.Front : sides.All(d => d <= 0) ? PlaneIntersectionType.Back : PlaneIntersectionType.Intersecting) && plane.Intersects(f) == f.Intersects(plane), "a plane");
        }
        Check.That(boxes.All(n => n > 20) && balls.All(n => n > 20), "every answer came up");

        static BoundingBox Small(Vector3 p) => new(p - new Vector3(.05f), p + new Vector3(.05f));
    }

    [Test]
    public static void BoxesAndSpheresAskedAboutAFrustum()
    {
        var s = new MathSamples(69);
        int[] boxes = new int[3], balls = new int[3];
        for (int i = 0; i < 1500; i++)
        {
            var f = Frustum(s);
            var corners = f.GetCorners();
            BoundingBox box = s.Box(12), all = BoundingBox.CreateFromPoints(corners);
            if (i % 4 == 0) box = new(all.Min - new Vector3(.01f), all.Max + new Vector3(.01f));
            // One corner outside, the other seven inside.
            if (i % 4 == 1) { box = all; if (corners[0].X == all.Max.X) box.Max.X -= .05f; else if (corners[0].X == all.Min.X) box.Min.X += .05f; }
            var got = box.Contains(f);
            boxes[(int)got]++;
            Check.That((got == ContainmentType.Contains) == corners.All(c => Outside(box, c) == 0), $"a box holds a frustum when it holds its corners, not {got}");
            Check.That((got != ContainmentType.Disjoint) == box.Intersects(f), "Contains and Intersects agree about a frustum");
            if (got == ContainmentType.Disjoint) for (int k = 0; k < 8; k++) Check.That(Outside(box, Within(f, s)) > 0, "nothing is in both");

            var ball = i % 4 == 0 ? new BoundingSphere(BoundingSphere.CreateFromFrustum(f).Center, BoundingSphere.CreateFromFrustum(f).Radius + .01f) : s.Sphere(12);
            got = ball.Contains(f);
            balls[(int)got]++;
            Check.That((got == ContainmentType.Contains) == corners.All(c => Vector3.Distance(c, ball.Center) <= ball.Radius), "a sphere holds a frustum when it holds its corners");
            Check.That((got != ContainmentType.Disjoint) == ball.Intersects(f), $"a sphere's Contains and Intersects agree about a frustum: {got}, {ball.Intersects(f)}");
        }
        Check.That(boxes.All(n => n > 20) && balls.All(n => n > 20), "every answer came up");
        Check.That(Refuses<ArgumentNullException>(() => default(BoundingBox).Contains(null)) && Refuses<ArgumentNullException>(() => default(BoundingBox).Intersects((BoundingFrustum)null))
            && Refuses<ArgumentNullException>(() => default(BoundingSphere).Contains(null)) && Refuses<ArgumentNullException>(() => default(BoundingSphere).Intersects((BoundingFrustum)null)), "no frustum");
    }

    [Test]
    public static void FrustumsAgainstEachOther()
    {
        Matrix View(Vector3 at, float angle, float far) => Matrix.CreateLookAt(at, at + Vector3.Forward, Vector3.Up) * Matrix.CreatePerspectiveFieldOfView(angle, 1, 1, far);
        BoundingFrustum wide = new(View(Vector3.Zero, 1.5f, 100)), narrow = new(View(new(0, 0, -2), .3f, 20)), behind = new(View(new(0, 0, 50), .5f, 20)), across = new(View(new(5, 0, 0), 1.5f, 100));
        Check.That(wide.Contains(narrow) == ContainmentType.Contains && narrow.Contains(wide) == ContainmentType.Intersects, "one in the other");
        Check.That(wide.Contains(behind) == ContainmentType.Disjoint && !wide.Intersects(behind) && !behind.Intersects(wide), "one behind the other");
        Check.That(wide.Contains(across) == ContainmentType.Intersects && wide.Intersects(across), "beside each other");
        Check.That(wide.Contains(wide) == ContainmentType.Contains, "a frustum holds itself");
        var f = new BoundingFrustum(wide.Matrix) { Matrix = narrow.Matrix };
        Check.That(f == narrow && f.GetCorners().SequenceEqual(narrow.GetCorners()) && f.Near == narrow.Near, "a new matrix makes it another");
        Check.That(f != null && !(f == null) && (BoundingFrustum)null == null, "null is none");
        Check.That(Refuses<ArgumentNullException>(() => f.GetCorners(null)) && Refuses<ArgumentOutOfRangeException>(() => f.GetCorners(new Vector3[7])), "room for eight corners is asked");
    }

    [Test]
    public static void RectanglesAgainstTheirPixels()
    {
        var s = new MathSamples(70);
        for (int i = 0; i < 400; i++)
        {
            Rectangle a = new(s.Whole(-6, 6), s.Whole(-6, 6), s.Whole(1, 7), s.Whole(1, 7)), b = new(s.Whole(-6, 6), s.Whole(-6, 6), s.Whole(1, 7), s.Whole(1, 7));
            HashSet<(int, int)> Pixels(Rectangle r) => [.. from x in Enumerable.Range(r.Left, r.Width) from y in Enumerable.Range(r.Top, r.Height) select (x, y)];
            HashSet<(int, int)> pa = Pixels(a), pb = Pixels(b);
            for (int x = -8; x < 14; x++)
                for (int y = -8; y < 14; y++)
                    Check.That(a.Contains(x, y) == pa.Contains((x, y)) && a.Contains(new Point(x, y)) == a.Contains(x, y), "a pixel");
            Check.That(a.Contains(b) == pb.IsSubsetOf(pa), "one in another");
            Check.That(a.Intersects(b) == pa.Overlaps(pb), "touching");
            Check.That(Pixels(Rectangle.Intersect(a, b)).SetEquals(pa.Intersect(pb)), "what they share");
            var union = Rectangle.Union(a, b);
            Check.That(union.Contains(a) && union.Contains(b) && union.Left == Math.Min(a.Left, b.Left) && union.Bottom == Math.Max(a.Bottom, b.Bottom), "what holds both");
        }
        var r = new Rectangle(1, 2, 10, 20);
        Check.That(r.Center == new Point(6, 12) && r.Location == new Point(1, 2) && r.Right == 11 && r.Bottom == 22, "its edges");
        r.Offset(2, 3); r.Offset(new Point(1, 1)); Check.That(r == new Rectangle(4, 6, 10, 20), "moved");
        r.Inflate(1, 2); Check.That(r == new Rectangle(3, 4, 12, 24), "grown");
        r.Location = new Point(7, 8); Check.That(r.X == 7 && r.Y == 8, "placed");
        Check.That(Rectangle.Empty.IsEmpty && !r.IsEmpty, "empty");
        Point p = new(6, 9), q = new(2, 3);
        Check.That(p + q == new Point(8, 12) && p - q == new Point(4, 6) && p * q == new Point(12, 27) && p / q == new Point(3, 3) && Point.Zero == new Point(0, 0), "points add up");
    }
}
