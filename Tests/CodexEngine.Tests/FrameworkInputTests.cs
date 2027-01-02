using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Tests;

/// <summary>
/// SDL for tests on a machine without a screen: its offscreen video driver (the one GpuLab draws with: a process has one), chosen before the framework's platform starts. With a
/// screen it is left alone, for the tests that open windows in the same process.
/// </summary>
static class Headless
{
    static readonly bool ready = Start();

    static bool Start()
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DISPLAY") is null && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is null)
            SDL3.SDL.SDL_SetHint(SDL3.SDL.SDL_HINT_VIDEO_DRIVER, "offscreen");
        return true;
    }

    public static void Ready() => Check.That(ready, "SDL has a driver");
}

/// <summary>The input states as values: keys, mouse, gamepad, dead zones.</summary>
static class FrameworkInputTests
{
    static readonly Assembly framework = typeof(Keys).Assembly;
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static void Compares<T>(T a, T same, params T[] others) where T : struct
    {
        bool Op(string name, T x, T y) => (bool)typeof(T).GetMethod(name, [typeof(T), typeof(T)]).Invoke(null, [x, y]);
        Check.That(a.Equals(same) && Op("op_Equality", a, same) && !Op("op_Inequality", a, same) && a.GetHashCode() == same.GetHashCode() && a.ToString() == same.ToString(), $"{typeof(T).Name} equals its copy");
        foreach (var b in others) Check.That(!a.Equals(b) && !Op("op_Equality", a, b) && Op("op_Inequality", a, b), $"{a} is not {b}");
        Check.That(!a.Equals("text") && !a.Equals(null), "nor anything else");
    }

    [Test]
    public static void KeysGoDownAndUp()
    {
        var all = Enum.GetValues<Keys>().Distinct().ToArray();
        foreach (var key in all)
        {
            var one = new KeyboardState(key);
            Check.That(one.IsKeyDown(key) && !one.IsKeyUp(key) && one[key] == KeyState.Down && one.GetPressedKeys().SequenceEqual([key]), $"{key}");
            foreach (var other in all) if (other != key) Check.That(one.IsKeyUp(other) && one[other] == KeyState.Up, $"{other} is not {key}");
        }
        var random = new Random(111);
        for (int i = 0; i < 100; i++)
        {
            var some = all.Where(_ => random.Next(4) == 0).ToArray();
            Check.That(new KeyboardState(some).GetPressedKeys().SequenceEqual(some.Order()), "all that are down, in order");
        }
        Check.That(new KeyboardState(all).GetPressedKeys().Length == all.Length && new KeyboardState().GetPressedKeys().Length == 0 && new KeyboardState((Keys[]) null).GetPressedKeys().Length == 0, "all and none");
        Check.That(!new KeyboardState(all).IsKeyDown((Keys)300) && !new KeyboardState((Keys)300).GetPressedKeys().Any(), "there is no key 300");
        Compares(new KeyboardState(Keys.A, Keys.F1), new KeyboardState(Keys.F1, Keys.A, Keys.A), new KeyboardState(Keys.A), new KeyboardState(), new KeyboardState(Keys.A, Keys.F1, Keys.OemClear));
    }

    [Test]
    public static void AKeyboardStateIsBuiltKeyByKey()
    {
        object state = new KeyboardState();
        var add = typeof(KeyboardState).GetMethod("AddPressedKey", Any);
        var remove = typeof(KeyboardState).GetMethod("RemovePressedKey", Any);
        for (int k = 0; k < 256; k++) add.Invoke(state, [k]);
        Check.That(((KeyboardState)state).GetPressedKeys().Select(k => (int)k).SequenceEqual(Enumerable.Range(0, 256)), "each of the 256");
        for (int k = 0; k < 256; k += 3) remove.Invoke(state, [k]);
        for (int k = 0; k < 256; k++) Check.That(((KeyboardState)state).IsKeyDown((Keys)k) == (k % 3 != 0), $"{k}");
        add.Invoke(state, [999]); remove.Invoke(state, [999]);
        var fromList = (KeyboardState)typeof(KeyboardState).GetConstructor(Any, [typeof(List<Keys>)]).Invoke([new List<Keys> { Keys.B, Keys.C }]);
        Check.That(fromList == new KeyboardState(Keys.C, Keys.B), "from a list");
    }

    [Test]
    public static void TheMouseAsAValue()
    {
        const ButtonState down = ButtonState.Pressed, up = ButtonState.Released;
        var a = new MouseState(1, 2, 3, down, up, down, up, down);
        Check.That(a is { X: 1, Y: 2, ScrollWheelValue: 3, LeftButton: down, MiddleButton: up, RightButton: down, XButton1: up, XButton2: down }, "its parts");
        Compares(a, new MouseState(1, 2, 3, down, up, down, up, down), new MouseState(0, 2, 3, down, up, down, up, down), new MouseState(1, 0, 3, down, up, down, up, down), new MouseState(1, 2, 0, down, up, down, up, down),
            new MouseState(1, 2, 3, up, up, down, up, down), new MouseState(1, 2, 3, down, down, down, up, down), new MouseState(1, 2, 3, down, up, up, up, down), new MouseState(1, 2, 3, down, up, down, down, down), new MouseState(1, 2, 3, down, up, down, up, up));
        Check.That(a.ToString() == "[MouseState X=1, Y=2, Buttons=Left Right XButton2, Wheel=3]" && new MouseState().ToString().Contains("Buttons=None"), $"{a}");
        Check.That(new MouseState(0, 0, 0, down, down, down, down, down).ToString().Contains("Left Right Middle XButton1 XButton2"), "all buttons");
    }

    [Test]
    public static void GamepadButtonsAndPad()
    {
        var named = typeof(GamePadButtons).GetProperties();
        foreach (var property in named)
        {
            var one = new GamePadButtons(Enum.Parse<Buttons>(property.Name));
            foreach (var other in named) Check.That((ButtonState)other.GetValue(one) == (other == property ? ButtonState.Pressed : ButtonState.Released), $"{property.Name} and {other.Name}");
            Check.That(one.ToString() == $"{{Buttons:{property.Name}}}", one.ToString());
        }
        Check.That(new GamePadButtons(0).ToString() == "{Buttons:None}", "none");
        Compares(new GamePadButtons(Buttons.A | Buttons.B), new GamePadButtons(Buttons.B | Buttons.A), new GamePadButtons(Buttons.A), new GamePadButtons(0));

        const ButtonState down = ButtonState.Pressed, up = ButtonState.Released;
        Compares(new GamePadDPad(down, up, down, up), new GamePadDPad(down, up, down, up), new GamePadDPad(up, up, down, up), new GamePadDPad(down, down, down, up), new GamePadDPad(down, up, up, up), new GamePadDPad(down, up, down, down));
        Check.That(new GamePadDPad(down, down, down, down).ToString() == "{DPad:Up Down Left Right}" && new GamePadDPad().ToString() == "{DPad:None}", "as text");
        Check.That(Enumerable.Range(0, 16).Select(i => new GamePadDPad((ButtonState)(i & 1), (ButtonState)(i >> 1 & 1), (ButtonState)(i >> 2 & 1), (ButtonState)(i >> 3)).GetHashCode()).Distinct().Count() == 16, "sixteen ways, sixteen hashes");
    }

    [Test]
    public static void AGamepadStateMadeFromItsParts()
    {
        var pad = new GamePadState(new Vector2(-.5f, .1f), new Vector2(.9f, -.9f), .8f, .05f, Buttons.A, Buttons.DPadLeft, Buttons.DPadUp, Buttons.LeftShoulder);
        Check.That(pad.IsConnected && pad.PacketNumber == 0 && pad.Buttons.A == ButtonState.Pressed && pad.Buttons.B == ButtonState.Released, "connected");
        Check.That(pad.DPad is { Left: ButtonState.Pressed, Up: ButtonState.Pressed, Right: ButtonState.Released, Down: ButtonState.Released }, "the pad");
        foreach (var button in new[] { Buttons.A, Buttons.LeftShoulder, Buttons.DPadLeft, Buttons.LeftTrigger, Buttons.LeftThumbstickLeft, Buttons.RightThumbstickRight, Buttons.RightThumbstickDown, Buttons.A | Buttons.LeftTrigger })
            Check.That(pad.IsButtonDown(button) && !pad.IsButtonUp(button), $"{button} is down");
        foreach (var button in new[] { Buttons.B, Buttons.RightTrigger, Buttons.LeftThumbstickUp, Buttons.LeftThumbstickRight, Buttons.RightThumbstickUp, Buttons.A | Buttons.B })
            Check.That(!pad.IsButtonDown(button) && pad.IsButtonUp(button), $"{button} is up");
        var other = new GamePadState(new Vector2(.5f, .5f), new Vector2(-.5f, .5f), 0, 1);
        Check.That(other.IsButtonDown(Buttons.LeftThumbstickRight | Buttons.LeftThumbstickUp | Buttons.RightThumbstickLeft | Buttons.RightThumbstickUp | Buttons.RightTrigger), "the other ways");
        Compares(pad, new GamePadState(new Vector2(-.5f, .1f), new Vector2(.9f, -.9f), .8f, .05f, Buttons.A, Buttons.DPadLeft, Buttons.DPadUp, Buttons.LeftShoulder), other, new GamePadState(), new GamePadState(new Vector2(-.5f, .1f), new Vector2(.9f, -.9f), .8f, .05f, Buttons.A));
        Check.That(!new GamePadState().IsConnected && pad.ToString() == "{IsConnected:True}", "a default one is not connected");
    }

    static float Zone(string name) => (float)framework.GetType("Microsoft.Xna.Framework.Input.GamePad").GetField(name, Any).GetRawConstantValue();
    static GamePadThumbSticks Sticks(Vector2 left, Vector2 right, GamePadDeadZone zone) =>
        (GamePadThumbSticks)typeof(GamePadThumbSticks).GetConstructor(Any, [typeof(Vector2), typeof(Vector2), typeof(GamePadDeadZone)]).Invoke([left, right, zone]);
    static GamePadTriggers Pulls(float left, float right, GamePadDeadZone zone) =>
        (GamePadTriggers)typeof(GamePadTriggers).GetConstructor(Any, [typeof(float), typeof(float), typeof(GamePadDeadZone)]).Invoke([left, right, zone]);

    [Test]
    public static void SticksIgnoreTheirDeadZoneAndReachTheirEnds()
    {
        float leftZone = Zone("LeftDeadZone"), rightZone = Zone("RightDeadZone");
        Check.That(leftZone is > .2f and < .3f && rightZone > leftZone && rightZone < .3f, "XNA's dead zones");
        var s = new MathSamples(112);
        for (int i = 0; i < 500; i++)
        {
            Vector2 l = s.V2(1), r = s.V2(1);
            var raw = Sticks(l, r, GamePadDeadZone.None);
            Check.That(raw.Left == l && raw.Right == r, "none: as it is");

            float Axis(float v, float zone) => MathF.Abs(v) <= zone ? 0 : MathF.Sign(v) * (MathF.Abs(v) - zone) / (1 - zone);
            var axes = Sticks(l, r, GamePadDeadZone.IndependentAxes);
            Check.Near(axes.Left.X, Axis(l.X, leftZone), 1e-5f, "each axis"); Check.Near(axes.Left.Y, Axis(l.Y, leftZone), 1e-5f, "each axis");
            Check.Near(axes.Right.X, Axis(r.X, rightZone), 1e-5f, "each axis"); Check.Near(axes.Right.Y, Axis(r.Y, rightZone), 1e-5f, "each axis");

            var round = Sticks(l, r, GamePadDeadZone.Circular);
            foreach (var (from, to, zone) in new[] { (l, round.Left, leftZone), (r, round.Right, rightZone) })
            {
                float length = from.Length();
                Check.Near(to.Length(), length <= zone ? 0 : MathF.Min(1, (length - zone) / (1 - zone)), 1e-5f, "circular: by its length");
                if (length > zone) Check.Near(from.X * to.Y - from.Y * to.X, 0, 1e-5f, "in its direction");
            }
        }
        var over = new GamePadThumbSticks(new Vector2(3, -4), new Vector2(-2, .5f));
        Check.That(over.Left == new Vector2(1, -1) && over.Right == new Vector2(-1, .5f), "never past its ends");
        Compares(over, new GamePadThumbSticks(new Vector2(1, -1), new Vector2(-1, .5f)), new GamePadThumbSticks(new Vector2(1, -1), Vector2.Zero), new GamePadThumbSticks(Vector2.Zero, new Vector2(-1, .5f)));
    }

    [Test]
    public static void TriggersIgnoreTheirThreshold()
    {
        float threshold = Zone("TriggerThreshold");
        for (int i = 0; i <= 100; i++)
        {
            float v = i / 100f;
            Check.That(Pulls(v, 1 - v, GamePadDeadZone.None) == new GamePadTriggers(v, 1 - v), "none: as it is");
            var cut = Pulls(v, 1 - v, GamePadDeadZone.IndependentAxes);
            Check.Near(cut.Left, MathF.Max(0, (v - threshold) / (1 - threshold)), 1e-5f, "left");
            Check.Near(cut.Right, MathF.Max(0, (1 - v - threshold) / (1 - threshold)), 1e-5f, "right");
        }
        Check.That(new GamePadTriggers(-1, 7) is { Left: 0, Right: 1 }, "clamped");
        Compares(new GamePadTriggers(.5f, .25f), new GamePadTriggers(.5f, .25f), new GamePadTriggers(.5f, 0), new GamePadTriggers(0, .25f));
    }

    [Test]
    public static void ThePlatformAnswersWithoutAnyDevice()
    {
        Headless.Ready();
        for (var player = PlayerIndex.One; player <= PlayerIndex.Four; player++)
        {
            if (GamePad.GetState(player).IsConnected) continue;   // (a developer's own pad)
            Check.That(!GamePad.GetCapabilities(player).IsConnected && !GamePad.SetVibration(player, 1, 1) && !GamePad.GetGyroEXT(player, out _), "no pad");
            Check.That(GamePad.GetState(player, GamePadDeadZone.Circular) == default, "nothing held");
        }
        Mouse.GetState();
        Check.That(!Mouse.IsRelativeMouseModeEXT, "the pointer is free");
        Check.That(Keyboard.GetKeyNameEXT(Keys.A).Length > 0, "a key has a name");
    }

    [Test]
    public static void ThePadsDirectionsAreButtonsToo()
    {
        for (int i = 0; i < 16; i++)
        {
            var pad = new GamePadState(new GamePadThumbSticks(), new GamePadTriggers(), new GamePadButtons(Buttons.A), new GamePadDPad((ButtonState)(i & 1), (ButtonState)(i >> 1 & 1), (ButtonState)(i >> 2 & 1), (ButtonState)(i >> 3)));
            Check.That(pad.IsButtonDown(Buttons.A) && pad.IsButtonDown(Buttons.DPadUp) == ((i & 1) != 0) && pad.IsButtonDown(Buttons.DPadDown) == ((i & 2) != 0)
                && pad.IsButtonDown(Buttons.DPadLeft) == ((i & 4) != 0) && pad.IsButtonDown(Buttons.DPadRight) == ((i & 8) != 0), $"{i}: {pad.DPad}");
        }
    }
}
