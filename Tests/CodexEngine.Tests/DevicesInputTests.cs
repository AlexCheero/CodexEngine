using CodexEngine.Devices;
using CodexEngine.InputActions;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Tests;

/// <summary>The devices as the engine's input frame, the mouse given and nothing plugged in.</summary>
static class DevicesInputTests
{
    static MouseState At(int x, int y, int wheel = 0, bool left = false, bool right = false, bool middle = false, bool x1 = false, bool x2 = false)
    {
        static ButtonState Of(bool down) => down ? ButtonState.Pressed : ButtonState.Released;
        return new MouseState(x, y, wheel, Of(left), Of(middle), Of(right), Of(x1), Of(x2));
    }

    [Test]
    public static void TheMouseMovesAndTurns()
    {
        Headless.Ready();
        var input = new DeviceInput();
        var frame = new InputFrame();
        input.Read(frame, At(100, 50, 1200));
        Check.That(frame.Read(InputControl.MouseX) == 0 && frame.Read(InputControl.MouseY) == 0 && frame.Read(InputControl.MouseWheel) == 0, "the first look is no jump");
        input.Read(frame, At(110, 45, 1200 + 240));
        Check.That(frame.Read(InputControl.MouseX) == 10 && frame.Read(InputControl.MouseY) == 5, "right and up are positive");
        Check.That(frame.Read(InputControl.MouseWheel) == 2 && frame.Down(InputControl.MouseWheelUp) && !frame.Down(InputControl.MouseWheelDown), "two notches up");
        input.Read(frame, At(110, 45, 1200 + 180));
        Check.That(frame.Read(InputControl.MouseX) == 0 && frame.Read(InputControl.MouseWheel) == -.5f && frame.Down(InputControl.MouseWheelDown) && !frame.Down(InputControl.MouseWheelUp), "half a one down");
        input.Read(frame, At(110, 45, 1200 + 180));
        Check.That(frame.Read(InputControl.MouseWheel) == 0 && !frame.Down(InputControl.MouseWheelDown), "and then none");
        input.FreePointerMoves = false; input.Read(frame, At(300, 45, 1200 + 180));
        Check.That(frame.Read(InputControl.MouseX) == 0, "a free pointer that is not to move anything");
        input.FreePointerMoves = true; input.Read(frame, At(301, 45, 1200 + 180));
        Check.That(frame.Read(InputControl.MouseX) == 1, "is still followed");
    }

    [Test]
    public static void EachButtonIsItsOwn()
    {
        Headless.Ready();
        var input = new DeviceInput();
        var frame = new InputFrame();
        InputControl[] all = [InputControl.MouseLeft, InputControl.MouseRight, InputControl.MouseMiddle, InputControl.MouseX1, InputControl.MouseX2];
        for (int i = 0; i < 5; i++)
        {
            input.Read(frame, At(0, 0));
            Check.That(!all.Any(c => frame.Down(c)), "none");
            input.Read(frame, At(0, 0, 0, i == 0, i == 1, i == 2, i == 3, i == 4));
            for (int k = 0; k < 5; k++) Check.That(frame.Down(all[k]) == (k == i) && frame.WentDown(all[k]) == (k == i), $"{all[k]} while {all[i]}");
            input.Read(frame, At(0, 0, 0, i == 0, i == 1, i == 2, i == 3, i == 4));
            Check.That(frame.Down(all[i]) && !frame.WentDown(all[i]), "held it does not go down again");
        }
        input.Read(frame);
        Check.That(!all.Any(c => frame.Down(c)), "the real one is at rest");
    }

    [Test]
    public static void ReadingAllocatesNothing()
    {
        Headless.Ready();
        var input = new DeviceInput();
        var frame = new InputFrame();
        for (int i = 0; i < 3; i++) input.Read(frame, At(i, 0));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) input.Read(frame, At(i, 0, i));
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "nothing");
    }

    [Test]
    public static void ControlsHaveTheDevicesNames()
    {
        Headless.Ready();
        var names = DeviceInput.Names();
        Check.That(names.KeyName((InputControl)Keys.A).Length > 0 && names.KeyName((InputControl)Keys.A) != names.KeyName((InputControl)Keys.B), "a key's");
        if (!GamePad.GetState(Microsoft.Xna.Framework.PlayerIndex.One).IsConnected) Check.That(names.Signs == PadSigns.Xbox && DeviceInput.SignsOf(-1) == PadSigns.Xbox, "a pad's, when there is none");
    }
}
