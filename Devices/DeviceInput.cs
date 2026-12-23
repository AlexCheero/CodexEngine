using CodexEngine.InputActions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Devices;

/// <summary>
/// Fills <see cref="InputFrame"/>s from the keyboard, the mouse and the gamepads: once a frame, before the players' updates.
/// Allocates nothing.
/// </summary>
public sealed class DeviceInput
{
    readonly int pads = Math.Min(InputFrame.Pads, Enum.GetValues<PlayerIndex>().Length);
    int wheel, x, y;
    bool started, relative;

    /// <summary>Counts the mouse's way from its last place as motion while the pointer is free; off, only a held pointer gives motion.</summary>
    public bool FreePointerMoves { get; set; } = true;

    /// <summary>
    /// Reads the devices. The way a held pointer went is gone once it is read (<c>Mouse.IsRelativeMouseModeEXT</c>): a game that
    /// reads the mouse itself hands its state to the other <see cref="Read(InputFrame, MouseState)"/>.
    /// </summary>
    public void Read(InputFrame to) => Read(to, Mouse.GetState());

    public void Read(InputFrame to, MouseState mouse)
    {
        to.Begin();
        var keys = Keyboard.GetPlacesEXT();
        for (int k = 1; k < 256; k++) if (keys.IsKeyDown((Keys)k)) to.Set((InputControl)k, 1);

        Button(to, InputControl.MouseLeft, mouse.LeftButton); Button(to, InputControl.MouseRight, mouse.RightButton); Button(to, InputControl.MouseMiddle, mouse.MiddleButton);
        Button(to, InputControl.MouseX1, mouse.XButton1); Button(to, InputControl.MouseX2, mouse.XButton2);
        bool held = Mouse.IsRelativeMouseModeEXT;
        // (what the wheel or the pointer did before the first frame, or while the pointer was the other way, is no motion)
        if (!started) { wheel = mouse.ScrollWheelValue; started = true; relative = !held; }
        float notches = (mouse.ScrollWheelValue - wheel) / 120f;
        wheel = mouse.ScrollWheelValue;
        if (notches != 0)
        {
            to.Set(InputControl.MouseWheel, notches);
            to.Set(notches > 0 ? InputControl.MouseWheelUp : InputControl.MouseWheelDown, 1);
        }
        if (held) { to.Set(InputControl.MouseX, mouse.X); to.Set(InputControl.MouseY, -mouse.Y); }
        else if (FreePointerMoves && !relative && x >= 0 && mouse.X >= 0) { to.Set(InputControl.MouseX, mouse.X - x); to.Set(InputControl.MouseY, y - mouse.Y); }
        x = mouse.X; y = mouse.Y; relative = held;

        for (int i = 0; i < pads; i++) Pad(to, i);
    }

    static void Button(InputFrame to, InputControl control, ButtonState state) { if (state == ButtonState.Pressed) to.Set(control, 1); }

    static void Pad(InputFrame to, int index)
    {
        var pad = GamePad.GetState((PlayerIndex)index, GamePadDeadZone.None);
        to.SetConnected(index, pad.IsConnected);
        if (!pad.IsConnected) return;
        Set(Buttons.A, InputControl.PadA); Set(Buttons.B, InputControl.PadB); Set(Buttons.X, InputControl.PadX); Set(Buttons.Y, InputControl.PadY);
        Set(Buttons.LeftShoulder, InputControl.PadLeftShoulder); Set(Buttons.RightShoulder, InputControl.PadRightShoulder);
        Set(Buttons.Back, InputControl.PadBack); Set(Buttons.Start, InputControl.PadStart); Set(Buttons.BigButton, InputControl.PadGuide);
        Set(Buttons.LeftStick, InputControl.PadLeftStickClick); Set(Buttons.RightStick, InputControl.PadRightStickClick);
        Set(Buttons.DPadUp, InputControl.PadUp); Set(Buttons.DPadDown, InputControl.PadDown); Set(Buttons.DPadLeft, InputControl.PadLeft); Set(Buttons.DPadRight, InputControl.PadRight);
        Set(Buttons.Misc1EXT, InputControl.PadMisc); Set(Buttons.TouchPadEXT, InputControl.PadTouchpad);
        Set(Buttons.Paddle1EXT, InputControl.PadPaddle1); Set(Buttons.Paddle2EXT, InputControl.PadPaddle2);
        Set(Buttons.Paddle3EXT, InputControl.PadPaddle3); Set(Buttons.Paddle4EXT, InputControl.PadPaddle4);
        to.Set(InputControl.PadLeftTrigger, pad.Triggers.Left, index); to.Set(InputControl.PadRightTrigger, pad.Triggers.Right, index);
        to.Set(InputControl.PadLeftStickX, pad.ThumbSticks.Left.X, index); to.Set(InputControl.PadLeftStickY, pad.ThumbSticks.Left.Y, index);
        to.Set(InputControl.PadRightStickX, pad.ThumbSticks.Right.X, index); to.Set(InputControl.PadRightStickY, pad.ThumbSticks.Right.Y, index);

        void Set(Buttons button, InputControl control) { if (pad.IsButtonDown(button)) to.Set(control, 1, index); }
    }

    /// <summary>Names of controls as the player's keyboard layout and gamepad print them. Ask again for the signs when another gamepad is used.</summary>
    public static InputNames Names(int pad = 0) => new()
    {
        KeyName = static control => Keyboard.GetKeyNameEXT((Keys)control),
        Signs = SignsOf(pad)
    };

    public static PadSigns SignsOf(int pad) => GamePad.GetStyleEXT((PlayerIndex)Math.Max(0, pad)) switch
    {
        GamePadStyleEXT.PlayStation => PadSigns.PlayStation, GamePadStyleEXT.Nintendo => PadSigns.Nintendo, _ => PadSigns.Xbox
    };
}
