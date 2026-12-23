using System.Text;

namespace CodexEngine.InputActions;

/// <summary>Whose signs a gamepad has on its buttons.</summary>
public enum PadSigns : byte { Xbox, PlayStation, Nintendo }

/// <summary>
/// What to call controls on screen. Builds texts: for a menu or a hint that changes, not for every frame. The words are English;
/// <see cref="Word"/> puts them into another language.
/// </summary>
public sealed class InputNames
{
    /// <summary>What the player's layout prints on a key, empty for no answer; the devices' side fills it in. Without it the US names stand.</summary>
    public Func<InputControl, string> KeyName { get; set; }
    /// <summary>Translates one name ("Space", "Mouse wheel up"); null leaves it.</summary>
    public Func<string, string> Word { get; set; }
    public PadSigns Signs { get; set; }

    public string Of(InputControl control)
    {
        string name = control.Device() == InputDevice.Keyboard && IsPrinted(control) ? KeyName?.Invoke(control) : null;
        if (string.IsNullOrWhiteSpace(name)) name = English(control);
        return Word?.Invoke(name) ?? name;
    }

    /// <summary>A whole binding: "Ctrl + S", "W A S D", "Hold E".</summary>
    public string Of(in InputBinding b)
    {
        if (b.IsEmpty) return "";
        var text = new StringBuilder();
        if (b.Gesture == InputGesture.Hold) text.Append(Word?.Invoke("Hold") ?? "Hold").Append(' ');
        else if (b.Gesture == InputGesture.DoubleTap) text.Append("2 × ");
        if (b.With != 0) text.Append(Of(b.With)).Append(" + ");
        if (b.WithToo != 0) text.Append(Of(b.WithToo)).Append(" + ");
        if (!b.IsParts) return text.Append(Of(b.Control)).ToString();
        int start = text.Length;
        ReadOnlySpan<InputControl> parts = [b.Up, b.Left, b.Down, b.Right];
        foreach (var part in parts) if (part != 0) { if (text.Length > start) text.Append(' '); text.Append(Of(part)); }
        return text.ToString();
    }

    /// <summary>An action's first binding on a kind of device (the keyboard and mouse are one), or an empty text: "Press E to open".</summary>
    public string Of(InputAction action, InputDevice device)
    {
        bool pad = device == InputDevice.Gamepad;
        foreach (ref readonly var b in action.Bindings) if (!b.IsEmpty && b.Device == InputDevice.Gamepad == pad) return Of(in b);
        return "";
    }

    // The keys whose sign depends on the layout: letters, digits of the top row, and the marks around them.
    static bool IsPrinted(InputControl c) => c is >= InputControl.D0 and <= InputControl.Z or >= InputControl.OemSemicolon and <= InputControl.OemBackslash;

    string English(InputControl c)
    {
        if (c is >= InputControl.D0 and <= InputControl.D9) return ((char)('0' + (c - InputControl.D0))).ToString();
        if (c is >= InputControl.NumPad0 and <= InputControl.NumPad9) return "Num " + (c - InputControl.NumPad0);
        bool sony = Signs == PadSigns.PlayStation, nintendo = Signs == PadSigns.Nintendo;
        return c switch
        {
            InputControl.None => "",
            InputControl.Back => "Backspace", InputControl.CapsLock => "Caps Lock", InputControl.Escape => "Esc", InputControl.PageUp => "Page Up", InputControl.PageDown => "Page Down",
            InputControl.PrintScreen => "Print Screen", InputControl.NumLock => "Num Lock", InputControl.Scroll => "Scroll Lock",
            InputControl.LeftShift => "Shift", InputControl.RightShift => "Right Shift", InputControl.LeftControl => "Ctrl", InputControl.RightControl => "Right Ctrl",
            InputControl.LeftAlt => "Alt", InputControl.RightAlt => "Right Alt", InputControl.LeftWindows => "Win", InputControl.RightWindows => "Right Win",
            InputControl.Multiply => "Num *", InputControl.Add => "Num +", InputControl.Subtract => "Num -", InputControl.Decimal => "Num .", InputControl.Divide => "Num /",
            InputControl.OemSemicolon => ";", InputControl.OemPlus => "=", InputControl.OemComma => ",", InputControl.OemMinus => "-", InputControl.OemPeriod => ".",
            InputControl.OemQuestion => "/", InputControl.OemTilde => "`", InputControl.OemOpenBrackets => "[", InputControl.OemPipe => "\\", InputControl.OemCloseBrackets => "]",
            InputControl.OemQuotes => "'", InputControl.OemBackslash => "\\",
            InputControl.MouseLeft => "Left mouse", InputControl.MouseRight => "Right mouse", InputControl.MouseMiddle => "Middle mouse", InputControl.MouseX1 => "Mouse 4",
            InputControl.MouseX2 => "Mouse 5", InputControl.MouseWheelUp => "Mouse wheel up", InputControl.MouseWheelDown => "Mouse wheel down", InputControl.MouseWheel => "Mouse wheel",
            InputControl.MouseX or InputControl.MouseY or InputControl.MouseMove => "Mouse",
            InputControl.PadA => sony ? "Cross" : nintendo ? "B" : "A", InputControl.PadB => sony ? "Circle" : nintendo ? "A" : "B",
            InputControl.PadX => sony ? "Square" : nintendo ? "Y" : "X", InputControl.PadY => sony ? "Triangle" : nintendo ? "X" : "Y",
            InputControl.PadLeftShoulder => sony ? "L1" : nintendo ? "L" : "LB", InputControl.PadRightShoulder => sony ? "R1" : nintendo ? "R" : "RB",
            InputControl.PadLeftTrigger => sony ? "L2" : nintendo ? "ZL" : "LT", InputControl.PadRightTrigger => sony ? "R2" : nintendo ? "ZR" : "RT",
            InputControl.PadBack => sony ? "Create" : nintendo ? "-" : "View", InputControl.PadStart => sony ? "Options" : nintendo ? "+" : "Menu", InputControl.PadGuide => "Home",
            InputControl.PadLeftStickClick => sony ? "L3" : "Left stick press", InputControl.PadRightStickClick => sony ? "R3" : "Right stick press",
            InputControl.PadUp => "D-pad up", InputControl.PadDown => "D-pad down", InputControl.PadLeft => "D-pad left", InputControl.PadRight => "D-pad right", InputControl.PadCross => "D-pad",
            InputControl.PadLeftStick or InputControl.PadLeftStickX or InputControl.PadLeftStickY => "Left stick",
            InputControl.PadRightStick or InputControl.PadRightStickX or InputControl.PadRightStickY => "Right stick",
            InputControl.PadTouchpad => "Touchpad", InputControl.PadMisc => "Share",
            InputControl.PadPaddle1 => "Paddle 1", InputControl.PadPaddle2 => "Paddle 2", InputControl.PadPaddle3 => "Paddle 3", InputControl.PadPaddle4 => "Paddle 4",
            _ => c.ToString()
        };
    }
}
