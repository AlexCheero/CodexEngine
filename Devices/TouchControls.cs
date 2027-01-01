using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;

namespace CodexEngine.Devices;

/// <summary>
/// Sticks and buttons on a touch screen. A stick appears where a finger comes down in its zone, a drag zone tells how far a finger moved in it, a
/// button is a circle before both. A finger belongs to what it came down on until it is lifted, so several work at once. Places and sizes are
/// shares of the screen's height, from a corner or edge: the same on every shape of screen.
/// <code>
/// int walk = touch.AddStick(0, 0, .45f, 1), look = touch.AddDrag(.45f, 0, 1, 1), fire = touch.AddButton(new(1, 1), new(-.2f, -.25f), .09f, drags: look);
/// touch.Update(width, height);                 // once a frame
/// touch.Stick(walk); touch.Drag(look); touch.Held(fire); touch.Pressed(fire);
/// </code>
/// It draws nothing: the game's own picture of it reads <see cref="Parts"/>. Nothing is allocated once the parts are added.
/// </summary>
public sealed class TouchControls
{
    public enum PartKind : byte { Stick, Drag, Button }

    /// <summary>A stick, a drag zone or a button, and what it reads now.</summary>
    public struct Part
    {
        public PartKind Kind;
        /// <summary>It takes no fingers while off.</summary>
        public bool On;
        /// <summary>Of zones: left, top, right and bottom as shares of the screen.</summary>
        public Vector4 Zone;
        /// <summary>Of buttons: the corner or edge it is placed from (0 to 1 of the screen), how far from it and how large, in screen heights.</summary>
        public Vector2 Anchor, Offset;
        public float Radius;
        /// <summary>Of buttons: the drag zone a finger on it moves as well, or -1.</summary>
        public int Drags;
        /// <summary>In pixels: where the button is, or where the finger came down; where the finger is.</summary>
        public Vector2 Center, Finger;
        /// <summary>Of sticks: right and up, no longer than 1. Of drag zones: this frame's movement in screen heights, right and down.</summary>
        public Vector2 Value;
        public bool Held, Pressed, Released;
        internal int Id;
    }

    /// <summary>The id of the finger that the mouse stands for.</summary>
    const int MouseFinger = int.MinValue;
    readonly TouchLocation[] touches = new TouchLocation[16];
    Part[] parts = new Part[8];
    int count;
    bool mouseWas;

    /// <summary>How far a stick's finger goes for the whole value, in screen heights.</summary>
    public float StickReach = .11f;
    /// <summary>The share of it that is still nothing.</summary>
    public float DeadZone = .12f;
    /// <summary>The left mouse button is a finger too: to try a game's touch controls without a touch screen.</summary>
    public bool MouseIsFinger;
    /// <summary>A finger has been on the screen since the last call of <see cref="Forget"/>: whether to show the controls.</summary>
    public bool Used { get; private set; }
    public ReadOnlySpan<Part> Parts => parts.AsSpan(0, count);

    public int AddStick(float left, float top, float right, float bottom) => Add(new() { Kind = PartKind.Stick, Zone = new(left, top, right, bottom) });
    public int AddDrag(float left, float top, float right, float bottom) => Add(new() { Kind = PartKind.Drag, Zone = new(left, top, right, bottom) });
    /// <param name="anchor">0 to 1 of the screen: (1, 1) is the lower right corner.</param>
    /// <param name="offset">From there to the button's middle, in screen heights.</param>
    /// <param name="radius">In screen heights.</param>
    /// <param name="drags">A drag zone that the finger on the button moves too: to aim while firing.</param>
    public int AddButton(Vector2 anchor, Vector2 offset, float radius, int drags = -1) =>
        Add(new() { Kind = PartKind.Button, Anchor = anchor, Offset = offset, Radius = radius, Drags = drags });

    int Add(Part part)
    {
        if (count == parts.Length) Array.Resize(ref parts, count * 2);
        part.On = true;
        parts[count] = part;
        return count++;
    }

    public Vector2 Stick(int part) => parts[part].Value;
    public Vector2 Drag(int part) => parts[part].Value;
    public bool Held(int part) => parts[part].Held;
    public bool Pressed(int part) => parts[part].Pressed;
    public bool Released(int part) => parts[part].Released;
    public void Switch(int part, bool on) => parts[part].On = on;
    public void Forget() => Used = false;

    /// <summary>Reads the screen's fingers. The size is the picture's, in pixels, which the touches are in as well.</summary>
    public void Update(float width, float height) => Update(width, height, touches.AsSpan(0, TouchPanel.CopyState(touches)), Mouse.GetState());

    /// <summary>The same with the fingers given: for tests and recordings.</summary>
    public void Update(float width, float height, ReadOnlySpan<TouchLocation> fingers, MouseState mouse)
    {
        for (int i = 0; i < count; i++)
        {
            ref var p = ref parts[i];
            p.Pressed = p.Released = false;
            if (p.Kind != PartKind.Stick) p.Value = default;
            if (p.Kind == PartKind.Button) p.Center = new(p.Anchor.X * width + p.Offset.X * height, p.Anchor.Y * height + p.Offset.Y * height);
        }
        // Fingers that are gone, or whose part was switched off.
        bool mouseDown = MouseIsFinger && mouse.LeftButton == ButtonState.Pressed;
        for (int i = 0; i < count; i++)
        {
            ref var p = ref parts[i];
            if (!p.Held) continue;
            bool there = p.Id == MouseFinger && mouseDown;
            foreach (ref readonly var finger in fingers) there |= finger.Id == p.Id && finger.State is not (TouchLocationState.Released or TouchLocationState.Invalid);
            if (there && p.On) continue;
            p.Held = false; p.Released = true; p.Value = default;
        }
        foreach (ref readonly var finger in fingers)
            if (finger.State is not (TouchLocationState.Released or TouchLocationState.Invalid)) Feel(finger.Id, finger.Position, finger.State == TouchLocationState.Pressed, width, height);
        if (mouseDown) Feel(MouseFinger, new(mouse.X, mouse.Y), !mouseWas, width, height);
        mouseWas = mouseDown;
    }

    void Feel(int id, Vector2 at, bool fresh, float width, float height)
    {
        Used = true;
        for (int i = 0; i < count; i++)
            if (parts[i].Held && parts[i].Id == id) { Move(ref parts[i], at, height); return; }
        // (a finger that slid off what was switched off takes nothing new)
        if (!fresh) return;
        int took = -1;
        for (int i = 0; i < count; i++)
        {
            ref readonly var p = ref parts[i];
            if (!p.On || p.Held) continue;
            bool inside = p.Kind == PartKind.Button
                ? Vector2.DistanceSquared(at, p.Center) <= p.Radius * p.Radius * height * height
                : at.X >= p.Zone.X * width && at.X < p.Zone.Z * width && at.Y >= p.Zone.Y * height && at.Y < p.Zone.W * height;
            if (!inside) continue;
            if (p.Kind == PartKind.Button) { took = i; break; }
            if (took < 0) took = i;
        }
        if (took < 0) return;
        ref var held = ref parts[took];
        held.Held = held.Pressed = true; held.Id = id; held.Finger = at;
        if (held.Kind != PartKind.Button) held.Center = at;
    }

    void Move(ref Part p, Vector2 to, float height)
    {
        var moved = (to - p.Finger) / height;
        p.Finger = to;
        if (p.Kind == PartKind.Drag) p.Value += moved;
        else if (p.Kind == PartKind.Button) { if (p.Drags >= 0) parts[p.Drags].Value += moved; }
        else
        {
            var way = (to - p.Center) / (StickReach * height);
            float length = way.Length();
            // (the stick comes along when the finger goes past its edge)
            if (length > 1.35f) p.Center = to - way / length * (1.35f * StickReach * height);
            p.Value = length <= DeadZone ? default : new Vector2(way.X, -way.Y) / length * Math.Min(1, (length - DeadZone) / (1 - DeadZone));
        }
    }
}
