using System.Numerics;

namespace CodexEngine.InputActions;

/// <summary>
/// One player's input: which maps are on, which gamepad is theirs, and how every action stands. <see cref="Update"/> once a
/// frame (or once a tick, from a recording), then ask by the actions' numbers (<see cref="InputActionSet.Id"/>). Allocates nothing
/// once made, but when bindings change.
/// </summary>
public sealed class InputPlayer
{
    struct State
    {
        public Vector2 Value;
        public float Held;
        public bool Down, Pressed, Released, Taken, Waits;
    }

    struct Press
    {
        public float Since, Between;
        public bool Raw, Down, Second;
    }

    readonly State[] states;
    readonly bool[] on, wasLive;
    // Where each action's bindings begin among the gestures' states.
    readonly int[] first;
    Press[] presses;
    int revision = -1;
    readonly List<(InputControl Control, int Holds)> claimed = new();

    public InputActionSet Set { get; }
    /// <summary>The gamepad this player has: its number, -1 for any that is used, -2 for none.</summary>
    public int Pad { get; set; } = -1;
    /// <summary>Whether the keyboard and mouse are this player's.</summary>
    public bool KeyboardAndMouse { get; set; } = true;
    /// <summary>What they last used, for the signs a hint shows.</summary>
    public InputDevice Device { get; private set; } = InputDevice.Keyboard;

    public InputPlayer(InputActionSet set)
    {
        Set = set;
        states = new State[set.Actions.Count];
        first = new int[set.Actions.Count + 1];
        on = new bool[set.Maps.Count];
        for (int i = 0; i < on.Length; i++) on[i] = set.Maps[i].OnAtStart;
        wasLive = new bool[on.Length];
        for (int i = 0; i < on.Length; i++) wasLive[i] = IsLive(set.Maps[i]);
        Fit();
    }

    void Fit()
    {
        if (revision == Set.Revision) return;
        revision = Set.Revision;
        int n = 0;
        for (int i = 0; i < Set.Actions.Count; i++) { first[i] = n; n += Set.Actions[i].Now.Length; }
        first[^1] = n;
        presses = new Press[n];
    }

    // ---------------------------------------------------------------- maps

    /// <summary>
    /// Switches a map. A button that is held as its map comes on, or as one that covered it goes, does nothing until it is pressed
    /// again, so the key that closed a menu does not also fire; axes and sticks go on at once. What an action was doing ends as its map goes off.
    /// </summary>
    public void Switch(InputMap map, bool value)
    {
        on[map.Index] = value;
    }

    public void Switch(string map, bool value) => Switch(Set.FindMap(map) ?? throw new KeyNotFoundException($"There is no input map {map}."), value);
    public bool IsOn(InputMap map) => on[map.Index];

    /// <summary>It is on and no map over it covers it.</summary>
    public bool IsLive(InputMap map)
    {
        if (!on[map.Index]) return false;
        for (int i = 0; i < on.Length; i++) { var other = Set.Maps[i]; if (on[i] && other.Covers && other.Order > map.Order) return false; }
        return true;
    }

    // ---------------------------------------------------------------- how actions stand

    /// <summary>A button that is held, or an axis or stick away from its middle.</summary>
    public bool Held(int action) => states[action].Down;
    /// <summary>It began in this update.</summary>
    public bool Pressed(int action) => states[action].Pressed;
    public bool Released(int action) => states[action].Released;
    /// <summary>
    /// Whether it began since this was last asked: for a simulation whose ticks are not the frames, so that no press falls between
    /// two ticks and none counts twice.
    /// </summary>
    public bool Take(int action) { bool was = states[action].Taken; states[action].Taken = false; return was; }
    /// <summary>The seconds it has been held.</summary>
    public float HeldFor(int action) => states[action].Down ? states[action].Held : 0;
    /// <summary>An axis; 1 or 0 for a button.</summary>
    public float Axis(int action) => states[action].Value.X;
    /// <summary>A stick, right and up above 0.</summary>
    public Vector2 Stick(int action) => states[action].Value;

    /// <summary>Lets go of everything, as when the window loses the focus: buttons that are held must be pressed again.</summary>
    public void Clear()
    {
        for (int i = 0; i < states.Length; i++) states[i] = new State { Waits = true };
        Array.Clear(presses);
    }

    // ---------------------------------------------------------------- a frame

    bool Has(InputControl control) => control.Device() == InputDevice.Gamepad ? Pad >= -1 : KeyboardAndMouse;
    float Read(InputFrame frame, InputControl control) => control != 0 && Has(control) ? frame.Read(control, Pad) : 0;
    bool Holds(InputFrame frame, in InputBinding b) =>
        (b.With == 0 || MathF.Abs(Read(frame, b.With)) >= InputControls.ButtonAt) && (b.WithToo == 0 || MathF.Abs(Read(frame, b.WithToo)) >= InputControls.ButtonAt);
    static int Count(in InputBinding b) => (b.With != 0 ? 1 : 0) + (b.WithToo != 0 ? 1 : 0);

    public void Update(InputFrame frame, float seconds)
    {
        Fit();
        NoteDevice(frame);
        // While Ctrl is held Ctrl+S takes the S from what is on S alone.
        claimed.Clear();
        foreach (var map in Set.MapList)
        {
            if (!IsLive(map)) continue;
            foreach (var a in map.Members)
                foreach (ref readonly var b in a.Now.AsSpan())
                    if (b.With != 0 && Holds(frame, in b)) claimed.Add((b.Control, Count(in b)));
        }
        foreach (var map in Set.MapList)
        {
            bool live = IsLive(map);
            bool came = live && !wasLive[map.Index];
            wasLive[map.Index] = live;
            foreach (var a in map.Members)
            {
                if (came && a.Kind == InputKind.Button) states[a.Index].Waits = true;
                Update(frame, a, live, seconds);
            }
        }
    }

    bool Claimed(InputControl by, in InputBinding b)
    {
        if (claimed.Count == 0) return false;
        int count = Count(in b);
        foreach (var (control, holds) in claimed) if (holds > count && control == by) return true;
        return false;
    }

    void Update(InputFrame frame, InputAction action, bool live, float seconds)
    {
        ref var state = ref states[action.Index];
        Vector2 value = default;
        bool down = false, tapped = false, raw = false;
        for (int i = 0; i < action.Now.Length; i++)
        {
            ref readonly var b = ref action.Now[i];
            ref var press = ref presses[first[action.Index] + i];
            if (action.Kind == InputKind.Button)
            {
                bool held = live && Holds(frame, in b) && !Claimed(b.Control, in b) && MathF.Abs(Read(frame, b.Control)) >= MathF.Max(b.DeadZone, InputControls.ButtonAt);
                raw |= held;
                // (a press that began before the map did is none)
                if (state.Waits) { press = new Press { Raw = held }; continue; }
                Gesture(in b, ref press, held, seconds, ref tapped);
                down |= press.Down;
                continue;
            }
            if (!live || !Holds(frame, in b) || Claimed(b.Control, in b)) continue;
            var v = Value(frame, action.Kind, in b);
            if (b.Rate) v *= seconds;
            // The binding pushed furthest has it: a stick at rest does not hold back the keys, nor do two add up.
            if (v.LengthSquared() > value.LengthSquared()) value = v;
        }
        if (action.Kind == InputKind.Button) { value = new(down || tapped ? 1 : 0, 0); if (!raw) state.Waits = false; }
        else { state.Waits = false; down = value != default; }
        bool was = state.Down;
        state.Value = value;
        state.Pressed = tapped || down && !was;
        state.Released = was && !down;
        state.Held = down ? was ? state.Held + seconds : 0 : 0;
        state.Down = down || tapped;
        if (state.Pressed) state.Taken = true;
    }

    static void Gesture(in InputBinding b, ref Press press, bool held, float seconds, ref bool tapped)
    {
        bool began = held && !press.Raw, ended = !held && press.Raw;
        press.Since = began ? 0 : press.Since + seconds;
        if (press.Between > 0) press.Between -= seconds;
        switch (b.Gesture)
        {
            case InputGesture.Press: press.Down = held; break;
            case InputGesture.Hold: press.Down = held && press.Since >= (b.Time > 0 ? b.Time : .4f); break;
            case InputGesture.Tap: press.Down = false; tapped |= ended && press.Since <= (b.Time > 0 ? b.Time : .25f); break;
            case InputGesture.DoubleTap:
                if (began) { press.Second = press.Between > 0; press.Between = press.Second ? 0 : b.Time > 0 ? b.Time : .3f; }
                press.Down = held && press.Second;
                break;
        }
        press.Raw = held;
    }

    float Part(InputFrame frame, InputControl control, in InputBinding b) => Claimed(control, in b) ? 0 : MathF.Abs(Read(frame, control));

    Vector2 Value(InputFrame frame, InputKind kind, in InputBinding b)
    {
        Vector2 v;
        if (b.IsParts)
        {
            v = new(Part(frame, b.Right, in b) - Part(frame, b.Left, in b), Part(frame, b.Up, in b) - Part(frame, b.Down, in b));
            // (keys to a corner are no faster than straight on)
            if (kind == InputKind.Stick && v.LengthSquared() > 1) v = Vector2.Normalize(v);
        }
        else v = !Has(b.Control) ? default : b.Control.IsStick() ? frame.ReadStick(b.Control, Pad) : new(frame.Read(b.Control, Pad), 0);
        if (b.DeadZone > 0 || b.MaxZone != 1 || b.Curve != 1)
        {
            float length = v.Length();
            if (length <= b.DeadZone) return default;
            float share = Math.Clamp((length - b.DeadZone) / MathF.Max(1e-4f, b.MaxZone - b.DeadZone), 0, 1);
            v *= (b.Curve == 1 ? share : MathF.Pow(share, b.Curve)) / length;
        }
        return new(v.X * (b.Invert ? -b.Scale : b.Scale), v.Y * (b.InvertY ? -b.ScaleY : b.ScaleY));
    }

    void NoteDevice(InputFrame frame)
    {
        if (Pad >= -1)
        {
            for (int c = 512; c < 550; c++)
                if (MathF.Abs(frame.Read((InputControl)c, Pad)) >= InputControls.ButtonAt) { Device = InputDevice.Gamepad; return; }
        }
        if (!KeyboardAndMouse) return;
        for (int c = 1; c < 256; c++) if (frame.Read((InputControl)c) != 0) { Device = InputDevice.Keyboard; return; }
        for (int c = 256; c < 272; c++) if (frame.Read((InputControl)c) != 0) { Device = InputDevice.Mouse; return; }
        if (MathF.Abs(frame.Read(InputControl.MouseX)) + MathF.Abs(frame.Read(InputControl.MouseY)) > 4) Device = InputDevice.Mouse;
    }
}
