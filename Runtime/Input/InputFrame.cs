using System.Numerics;

namespace CodexEngine.InputActions;

/// <summary>
/// How every key, button and stick stands this frame, whoever filled it in: the devices, a script (<see cref="InputTrack"/>), a
/// test, a network. <see cref="Begin"/> starts a frame, then <see cref="Set"/> what is not at rest.
/// </summary>
public sealed class InputFrame
{
    /// <summary>The gamepads it has room for.</summary>
    public const int Pads = 8;
    // The keyboard and mouse up to 288, then 64 for each gamepad.
    const int Shared = 288, PerPad = 64;
    float[] now = new float[Shared + Pads * PerPad], before = new float[Shared + Pads * PerPad];
    int connected;

    /// <summary>The last frame's controls become what was, and all are at rest until they are set.</summary>
    public void Begin()
    {
        (now, before) = (before, now);
        Array.Clear(now);
    }

    static int Slot(InputControl control, int pad)
    {
        int c = (int)control;
        if (c < Shared) return c;
        c -= 512;
        return c is >= 0 and < PerPad && (uint)pad < Pads ? Shared + pad * PerPad + c : 0;
    }

    /// <summary>Puts a control somewhere: 1 for a button that is down. The two of a stick are set each by itself.</summary>
    public void Set(InputControl control, float value, int pad = 0)
    {
        int slot = Slot(control, pad);
        if (slot > 0) now[slot] = value;
    }

    public bool Connected(int pad) => (uint)pad < Pads && (connected & 1 << pad) != 0;
    public void SetConnected(int pad, bool value) { if ((uint)pad < Pads) connected = value ? connected | 1 << pad : connected & ~(1 << pad); }

    /// <summary>One control; <paramref name="pad"/> below 0 takes whichever gamepad has it furthest.</summary>
    public float Read(InputControl control, int pad = -1) => Read(now, control, pad);

    static float Read(float[] from, InputControl control, int pad)
    {
        if (control.Device() != InputDevice.Gamepad || pad >= 0) { int slot = Slot(control, pad); return slot > 0 ? from[slot] : 0; }
        float most = 0;
        for (int i = 0; i < Pads; i++) { float v = from[Slot(control, i)]; if (MathF.Abs(v) > MathF.Abs(most)) most = v; }
        return most;
    }

    /// <summary>A control of two numbers (<see cref="InputControls.IsStick"/>), right and up above 0.</summary>
    public Vector2 ReadStick(InputControl control, int pad = -1)
    {
        switch (control)
        {
            case InputControl.MouseMove: return new(now[(int)InputControl.MouseX], now[(int)InputControl.MouseY]);
            case InputControl.PadLeftStick: return Pair(InputControl.PadLeftStickX, InputControl.PadLeftStickY, pad);
            case InputControl.PadRightStick: return Pair(InputControl.PadRightStickX, InputControl.PadRightStickY, pad);
            case InputControl.PadCross:
                return new(Read(InputControl.PadRight, pad) - Read(InputControl.PadLeft, pad), Read(InputControl.PadUp, pad) - Read(InputControl.PadDown, pad));
            default: return new(Read(control, pad), 0);
        }
    }

    Vector2 Pair(InputControl x, InputControl y, int pad)
    {
        if (pad >= 0) return new(Read(x, pad), Read(y, pad));
        // (both from one gamepad: the one pushed furthest)
        Vector2 most = default;
        for (int i = 0; i < Pads; i++) { var v = new Vector2(now[Slot(x, i)], now[Slot(y, i)]); if (v.LengthSquared() > most.LengthSquared()) most = v; }
        return most;
    }

    /// <summary>A button, trigger or stick direction that is pressed.</summary>
    public bool Down(InputControl control, int pad = -1) => MathF.Abs(Read(control, pad)) >= InputControls.ButtonAt;
    /// <summary>It is pressed and was not in the last frame.</summary>
    public bool WentDown(InputControl control, int pad = -1) => Down(control, pad) && MathF.Abs(Read(before, control, pad)) < InputControls.ButtonAt;

    /// <summary>The first gamepad whose <paramref name="control"/> went down this frame, or -1: who asks to join.</summary>
    public int PadThatPressed(InputControl control)
    {
        for (int i = 0; i < Pads; i++) if (WentDown(control, i)) return i;
        return -1;
    }

    /// <summary>The control that went down this frame and the gamepad it is on (0 for the others), or None.</summary>
    public InputControl FirstPressed(out int pad)
    {
        pad = 0;
        for (int c = 1; c < 272; c++) if (WentDown((InputControl)c)) return (InputControl)c;
        for (pad = 0; pad < Pads; pad++)
            for (int c = 512; c < 512 + 38; c++) if (WentDown((InputControl)c, pad)) return (InputControl)c;
        pad = 0;
        return InputControl.None;
    }

    /// <summary>Something is held.</summary>
    public bool AnyDown()
    {
        for (int i = 0; i < now.Length; i++) if (i is < 272 or >= Shared && MathF.Abs(now[i]) >= InputControls.ButtonAt) return true;
        return false;
    }

    internal int Length => now.Length;
    internal float Raw(int slot) => now[slot];
    internal void SetRaw(int slot, float value) { if ((uint)slot < now.Length) now[slot] = value; }
    internal static int SlotOf(InputControl control, int pad) => Slot(control, pad);
}

/// <summary>
/// Input written down: a script for a test or a demonstration, or what a player did, to be played again. It holds what changed
/// and at which frame, so it plays exactly when the frames (the simulation's ticks) are the same.
/// </summary>
public sealed class InputTrack
{
    readonly record struct Change(int Frame, int Slot, float Value);
    readonly List<Change> changes = new();
    readonly float[] state = new float[new InputFrame().Length];
    int at, next;

    public int Frame => at;
    /// <summary>The frames it covers.</summary>
    public int Length { get; private set; }
    public bool Ended => at >= Length;

    /// <summary>Writes a press into a script: down from one frame until before another.</summary>
    public InputTrack Press(InputControl control, int from, int until, int pad = 0) => Hold(control, 1, from, until, pad);

    /// <summary>A control held somewhere from one frame until before another.</summary>
    public InputTrack Hold(InputControl control, float value, int from, int until, int pad = 0)
    {
        int slot = InputFrame.SlotOf(control, pad);
        if (slot <= 0) throw new ArgumentException($"{control} is written by its parts.");
        Add(new(from, slot, value)); Add(new(until, slot, 0));
        Length = Math.Max(Length, until + 1);
        return this;
    }

    // (in the order of frames; of one frame, as they were written)
    void Add(Change change)
    {
        int i = changes.Count;
        while (i > 0 && changes[i - 1].Frame > change.Frame) i--;
        changes.Insert(i, change);
    }

    /// <summary>Adds what differs in this frame from the last recorded one. Once a frame, from an empty track.</summary>
    public void Record(InputFrame frame)
    {
        for (int i = 1; i < state.Length; i++)
        {
            float v = frame.Raw(i);
            if (v == state[i]) continue;
            state[i] = v;
            changes.Add(new(Length, i, v));
        }
        Length++;
    }

    public void Rewind() { at = next = 0; Array.Clear(state); }

    /// <summary>Fills a frame with the track's next one.</summary>
    public void Play(InputFrame to)
    {
        while (next < changes.Count && changes[next].Frame <= at) { state[changes[next].Slot] = changes[next].Value; next++; }
        at++;
        to.Begin();
        for (int i = 1; i < state.Length; i++) if (state[i] != 0) to.SetRaw(i, state[i]);
    }

    public void Save(Stream to)
    {
        using var w = new BinaryWriter(to, System.Text.Encoding.UTF8, true);
        w.Write(0x31544e49); w.Write(Length); w.Write(changes.Count);
        foreach (var c in changes) { w.Write(c.Frame); w.Write((ushort)c.Slot); w.Write(c.Value); }
    }

    public static InputTrack Load(Stream from)
    {
        using var r = new BinaryReader(from, System.Text.Encoding.UTF8, true);
        if (r.ReadInt32() != 0x31544e49) throw new InvalidDataException("This is not recorded input.");
        var track = new InputTrack { Length = r.ReadInt32() };
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            var c = new Change(r.ReadInt32(), r.ReadUInt16(), r.ReadSingle());
            if (c.Slot >= track.state.Length) throw new InvalidDataException("The recording has a control this version does not know.");
            track.changes.Add(c);
        }
        return track;
    }
}
