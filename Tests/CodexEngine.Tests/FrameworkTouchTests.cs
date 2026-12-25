using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input.Touch;

namespace CodexEngine.Tests;

/// <summary>Touches as values, and the gestures made of them. The detector's clocks are set back instead of waiting.</summary>
static class FrameworkTouchTests
{
    const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
    static readonly Type detector = typeof(TouchPanel).Assembly.GetType("Microsoft.Xna.Framework.Input.Touch.GestureDetector", true);

    static bool Throws<T>(Action call) where T : Exception
    {
        try { call(); return false; }
        catch (T) { return true; }
        catch (TargetInvocationException e) when (e.InnerException is T) { return true; }
    }

    [Test]
    public static void ALocationKnowsWhereItWas()
    {
        var a = new TouchLocation(7, TouchLocationState.Pressed, new Vector2(1, 2));
        Check.That(a is { Id: 7, State: TouchLocationState.Pressed } && a.Position == new Vector2(1, 2), "its parts");
        Check.That(!a.TryGetPreviousLocation(out var none) && none.State == TouchLocationState.Invalid, "a new one was nowhere");
        var b = new TouchLocation(7, TouchLocationState.Moved, new Vector2(3, 4), TouchLocationState.Pressed, new Vector2(1, 2));
        Check.That(b.TryGetPreviousLocation(out var was) && was == a, "a moved one was at the first");
        Check.That(a == new TouchLocation(7, TouchLocationState.Pressed, new Vector2(1, 2)) && a.GetHashCode() == new TouchLocation(7, TouchLocationState.Pressed, new Vector2(1, 2)).GetHashCode() && a.Equals((object)a) && !a.Equals("a"), "equal");
        foreach (var other in new[] { new TouchLocation(8, a.State, a.Position), new TouchLocation(7, TouchLocationState.Released, a.Position), new TouchLocation(7, a.State, Vector2.One), new TouchLocation(7, a.State, a.Position, TouchLocationState.Moved, Vector2.Zero), new TouchLocation(7, a.State, a.Position, TouchLocationState.Invalid, Vector2.One) })
            Check.That(a != other && !a.Equals(other), "each part counts");
        Check.That(a.ToString().Contains("X:1"), "as text");
    }

    [Test]
    public static void ACollectionOfTouches()
    {
        TouchLocation At(int id) => new(id, TouchLocationState.Pressed, new Vector2(id, id));
        var touches = new TouchCollection([At(3), At(5), At(9)]);
        Check.That(touches.Count == 3 && touches.IsReadOnly && touches[1] == At(5) && touches.IndexOf(At(9)) == 2 && touches.Contains(At(3)) && !touches.Contains(At(4)), "found");
        Check.That(touches.FindById(5, out var five) && five == At(5) && !touches.FindById(6, out var none) && none.State == TouchLocationState.Invalid && none.Id == -1, "by id");
        var ids = new List<int>();
        foreach (var t in touches) ids.Add(t.Id);
        Check.That(ids.SequenceEqual([3, 5, 9]) && touches.Select(t => t.Id).SequenceEqual(ids) && ((IEnumerable)touches).Cast<TouchLocation>().Count() == 3, "listed");
        IEnumerator<TouchLocation> walk = touches.GetEnumerator();
        walk.MoveNext(); walk.MoveNext(); walk.Reset(); walk.MoveNext();
        Check.That(walk.Current == At(3) && walk.Current.Equals(((IEnumerator)walk).Current), "walked again");
        var into = new TouchLocation[4];
        touches.CopyTo(into, 1);
        Check.That(into[1] == At(3) && into[3] == At(9), "copied");
        touches.Add(At(1)); touches.Insert(0, At(2)); touches.Remove(At(5)); touches.RemoveAt(0); touches[0] = At(8);
        Check.That(touches.Select(t => t.Id).SequenceEqual([8, 9, 1]), "changed");
        touches.Clear();
        Check.That(touches.Count == 0, "cleared");
        var empty = default(TouchCollection);
        empty.CopyTo(into, 0);
        Check.That(empty.Count == 0 && !empty.Contains(At(1)) && empty.IndexOf(At(1)) == -1 && !empty.FindById(1, out _) && !empty.Any() && Throws<ArgumentOutOfRangeException>(() => _ = empty[0]), "one never made is empty");
    }

    // ---------------------------------------------------------------- the panel
    static void Reset(GestureType enabled)
    {
        Headless.Ready();
        void Set(Type type, string field, object value) => type.GetField(field, Hidden).SetValue(null, value);
        Set(detector, "activeFingerId", -1); Set(detector, "secondFingerId", -1);
        Set(detector, "callBelatedPinchComplete", false); Set(detector, "justDoubleTapped", false);
        Set(detector, "state", Enum.ToObject(detector.GetNestedType("GestureState", BindingFlags.NonPublic), 0));
        Set(detector, "velocity", Vector2.Zero); Set(detector, "lastUpdatePosition", Vector2.Zero); Set(detector, "pressPosition", Vector2.Zero);
        Set(detector, "eventTimestamp", DateTime.MinValue); Set(detector, "updateTimestamp", DateTime.MinValue);
        ((List<int>)detector.GetField("fingerIds", Hidden).GetValue(null)).Clear();
        TouchPanel.EnabledGestures = enabled;
        while (TouchPanel.IsGestureAvailable) TouchPanel.ReadGesture();
        (TouchPanel.DisplayWidth, TouchPanel.DisplayHeight) = (1000, 500);
        Array.Clear((TouchLocation[])typeof(TouchPanel).GetField("touches", Hidden).GetValue(null));
        Array.Clear((TouchLocation[])typeof(TouchPanel).GetField("prevTouches", Hidden).GetValue(null));
    }

    static void Event(int finger, TouchLocationState state, float x, float y, float dx = 0, float dy = 0) =>
        typeof(TouchPanel).GetMethod("INTERNAL_onTouchEvent", Hidden).Invoke(null, [finger, state, x / 1000, y / 500, dx / 1000, dy / 500]);
    static void Press(int finger, float x, float y) => Event(finger, TouchLocationState.Pressed, x, y);
    static void Move(int finger, float x, float y, float dx, float dy) => Event(finger, TouchLocationState.Moved, x, y, dx, dy);
    static void Release(int finger, float x, float y) => Event(finger, TouchLocationState.Released, x, y);
    static void Tick() => detector.GetMethod("OnUpdate", Hidden).Invoke(null, null);

    /// <summary>Makes what the detector remembers older.</summary>
    static void Pass(double seconds)
    {
        foreach (string clock in new[] { "eventTimestamp", "updateTimestamp" })
        {
            var field = detector.GetField(clock, Hidden);
            if ((DateTime)field.GetValue(null) is var at && at != DateTime.MinValue) field.SetValue(null, at.AddSeconds(-seconds));
        }
    }

    static List<GestureSample> Read()
    {
        var list = new List<GestureSample>();
        while (TouchPanel.IsGestureAvailable) list.Add(TouchPanel.ReadGesture());
        return list;
    }

    static void Are(string what, params GestureType[] expected)
    {
        var got = Read();
        Check.That(got.Select(g => g.GestureType).SequenceEqual(expected), $"{what}: {string.Join(", ", got.Select(g => g.GestureType))}");
    }

    const GestureType Everything = GestureType.Tap | GestureType.DoubleTap | GestureType.Hold | GestureType.FreeDrag | GestureType.Flick | GestureType.Pinch | GestureType.DragComplete | GestureType.PinchComplete;

    [Test]
    public static void TapsAndDoubleTaps()
    {
        Reset(Everything);
        Press(1, 100, 100); Release(1, 100, 100);
        var tap = Read().Single();
        Check.That(tap.GestureType == GestureType.Tap && tap.Position == new Vector2(100, 100) && tap.FingerIdEXT == 1 && tap.FingerId2EXT == -1, "a tap");
        Press(1, 110, 100); Are("again at once", GestureType.DoubleTap);
        Release(1, 110, 100); Are("the second lets go", []);
        Press(1, 100, 100); Release(1, 100, 100); Are("a third is a first again", GestureType.Tap);
        Press(1, 300, 100); Release(1, 300, 100); Are("one elsewhere is another tap", GestureType.Tap);
        Pass(1); Press(1, 300, 100); Release(1, 300, 100); Are("one later is another tap", GestureType.Tap);
        Reset(GestureType.None);
        Press(1, 100, 100); Release(1, 100, 100); Are("nothing is asked for, nothing comes", []);
        Reset(GestureType.DoubleTap);
        Press(1, 100, 100); Release(1, 100, 100); Are("no tap", []);
        Press(1, 100, 100); Are("the double tap alone", GestureType.DoubleTap);
    }

    [Test]
    public static void HoldsAfterASecond()
    {
        Reset(Everything);
        Press(2, 50, 60); Tick(); Are("not yet", []);
        Pass(1.1); Tick(); Tick();
        var hold = Read().Single();
        Check.That(hold.GestureType == GestureType.Hold && hold.Position == new Vector2(50, 60) && hold.FingerIdEXT == 2, "held, once");
        Release(2, 50, 60); Are("a hold is no tap", []);
    }

    [Test]
    public static void DragsAlongOneAxisOrFreely()
    {
        Reset(Everything);
        Press(1, 100, 100); Move(1, 110, 100, 10, 0); Are("within the threshold", []);
        Move(1, 150, 120, 40, 20);
        var drag = Read().Single();
        Check.That(drag.GestureType == GestureType.FreeDrag && drag.Position == new Vector2(150, 120) && drag.Delta == new Vector2(40, 20), "a free drag");
        Release(1, 150, 120); Are("let go", GestureType.DragComplete);

        Reset(GestureType.HorizontalDrag | GestureType.VerticalDrag | GestureType.FreeDrag | GestureType.DragComplete);
        Press(1, 100, 100); Move(1, 150, 105, 50, 5); Move(1, 150, 150, 0, 45);
        var across = Read();
        Check.That(across.All(g => g.GestureType == GestureType.HorizontalDrag) && across[0].Delta == new Vector2(50, 0) && across[1].Delta == Vector2.Zero, "across: it stays across");
        Release(1, 150, 150); Are("let go", GestureType.DragComplete);
        Press(1, 100, 100); Move(1, 105, 150, 5, 50);
        Check.That(Read().Single() is { GestureType: GestureType.VerticalDrag } down && down.Delta == new Vector2(0, 50), "down");
        TouchPanel.EnabledGestures = GestureType.DragComplete;
        Move(1, 105, 160, 0, 10); Release(1, 105, 160); Are("switched off on the way, it is no drag any more", []);
        Reset(GestureType.Tap | GestureType.DragComplete);
        Press(1, 100, 100); Move(1, 200, 100, 100, 0); Release(1, 200, 100); Are("drags are not asked for: neither a drag nor a tap", []);
        Reset(Everything);
        Press(1, 100, 100); Move(5, 200, 100, 100, 0); Are("another finger's moves are not the first one's", []);
    }

    [Test]
    public static void AFlickKeepsItsSpeed()
    {
        Reset(GestureType.Flick);
        Press(1, 100, 100); Tick();
        for (int i = 1; i <= 5; i++) { Move(1, 100 + 40 * i, 100, 40, 0); Pass(.1); Tick(); }
        Release(1, 300, 100);
        var flick = Read().Single();
        // 40 units in a tenth of a second, five times, smoothed: on its way to 400 a second.
        Check.That(flick.GestureType == GestureType.Flick && flick.Delta.X is > 200 and < 420 && flick.Delta.Y == 0, $"a flick of {flick.Delta}");
        Press(1, 100, 100); Tick(); Move(1, 110, 100, 10, 0); Pass(.1); Tick(); Release(1, 110, 100); Are("too short a way", []);
    }

    [Test]
    public static void TwoFingersPinch()
    {
        Reset(Everything);
        Press(1, 100, 100); Press(2, 200, 100); Are("not until one moves", []);
        Move(2, 220, 100, 20, 0); Move(1, 90, 100, -10, 0); Move(3, 0, 0, 5, 5);
        var pinch = Read();
        Check.That(pinch.Count == 2 && pinch[0] is { GestureType: GestureType.Pinch, FingerIdEXT: 1, FingerId2EXT: 2 } && pinch[0].Position2 == new Vector2(220, 100) && pinch[0].Delta2 == new Vector2(20, 0) && pinch[0].Delta == Vector2.Zero, "the second finger");
        Check.That(pinch[1].Position == new Vector2(90, 100) && pinch[1].Delta == new Vector2(-10, 0) && pinch[1].Position2 == new Vector2(220, 100), "the first");
        Press(3, 400, 100); Release(3, 400, 100); Tick(); Are("a third finger changes nothing", []);
        Press(3, 400, 100); Release(2, 220, 100); Are("one lifts", GestureType.PinchComplete);
        Move(3, 410, 100, 10, 0); Are("the third takes its place", GestureType.Pinch);
        Release(1, 90, 100); Are("the first lifts", GestureType.PinchComplete);
        Release(3, 410, 100); Are("the last lifts: no tap", []);

        Reset(Everything);
        Press(1, 100, 100); Press(2, 200, 100);
        TouchPanel.EnabledGestures = GestureType.PinchComplete; Tick();
        Release(2, 200, 100); Release(1, 100, 100); 
        Check.That(Read().Any(g => g.GestureType == GestureType.PinchComplete), "a pinch switched off on the way is still completed");
    }

    [Test]
    public static void FingersBecomeTouches()
    {
        Reset(GestureType.None);
        var set = typeof(TouchPanel).GetMethod("SetFinger", Hidden);
        TouchLocation[] touches = (TouchLocation[])typeof(TouchPanel).GetField("touches", Hidden).GetValue(null), before = (TouchLocation[])typeof(TouchPanel).GetField("prevTouches", Hidden).GetValue(null);
        TouchLocation Frame(int finger, Vector2 at) { touches.CopyTo(before, 0); set.Invoke(null, [2, finger, at]); return TouchPanel.GetState() is { Count: 1 } one ? one[0] : default; }
        Check.That(Frame(4, new(1, 1)) is { State: TouchLocationState.Pressed, Id: 4 }, "down");
        var moved = Frame(4, new(2, 1));
        Check.That(moved.State == TouchLocationState.Moved && moved.TryGetPreviousLocation(out var was) && was.State == TouchLocationState.Pressed && was.Position == new Vector2(1, 1), "moved");
        var into = new TouchLocation[1];
        Check.That(TouchPanel.CopyState(into) == 1 && into[0] == moved && TouchPanel.CopyState([]) == 0, "copied without a list");
        Check.That(Frame(-1, Vector2.Zero) is { State: TouchLocationState.Released, Id: 4 } up && up.Position == new Vector2(2, 1), "up, where it was");
        Frame(-1, Vector2.Zero);
        Check.That(TouchPanel.GetState().Count == 0, "gone");
    }

    [Test]
    public static void ThePanelsSettings()
    {
        Reset(GestureType.None);
        Check.That(Throws<InvalidOperationException>(() => TouchPanel.ReadGesture()), "no gesture to read");
        var before = TouchPanel.DisplayOrientation;
        TouchPanel.DisplayOrientation = DisplayOrientation.Portrait;
        Check.That(TouchPanel.DisplayOrientation == DisplayOrientation.Portrait && Throws<ArgumentException>(() => TouchPanel.DisplayOrientation = (DisplayOrientation)64), "orientations");
        TouchPanel.DisplayOrientation = before;
        var made = new GestureSample(GestureType.Pinch, TimeSpan.FromSeconds(1), new(1, 1), new(2, 2), new(3, 3), new(4, 4));
        Check.That(made.Position == new Vector2(1, 1) && made.Position2 == new Vector2(2, 2) && made.Delta == new Vector2(3, 3) && made.Delta2 == new Vector2(4, 4) && made.Timestamp == TimeSpan.FromSeconds(1) && made.FingerIdEXT == -1, "a sample's parts");
        var able = TouchPanel.GetCapabilities();
        Check.That(able.MaximumTouchCount == (able.IsConnected ? 4 : 0), "what the panel can");
    }

    [Test]
    public static void AGesturesTimeIsInMilliseconds()
    {
        Reset(GestureType.Tap);
        long before = Environment.TickCount64;
        Press(1, 100, 100); Release(1, 100, 100);
        double at = Read().Single().Timestamp.TotalMilliseconds;
        Check.That(at >= before - 1 && at <= Environment.TickCount64 + 1, $"{at} ms, not {before}");
    }
}
