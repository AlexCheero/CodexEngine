namespace CodexEngine.InputActions;

public enum InputDevice : byte { None, Keyboard, Mouse, Gamepad }

/// <summary>
/// Everything a player can press, turn or push, by the name a bindings file has it under. A key is where it is on a US
/// keyboard, whatever the layout prints on it (<see cref="InputNames"/> says that), and has its Windows key code as its number.
/// </summary>
public enum InputControl : ushort
{
    None = 0,
    // the keyboard
    Back = 8, Tab = 9, Enter = 13, CapsLock = 20, Escape = 27, Space = 32, PageUp = 33, PageDown = 34, End = 35, Home = 36, Left = 37, Up = 38,
    Right = 39, Down = 40, Select = 41, Print = 42, Execute = 43, PrintScreen = 44, Insert = 45, Delete = 46, Help = 47, D0 = 48, D1 = 49, D2 = 50,
    D3 = 51, D4 = 52, D5 = 53, D6 = 54, D7 = 55, D8 = 56, D9 = 57, A = 65, B = 66, C = 67, D = 68, E = 69, F = 70, G = 71, H = 72, I = 73, J = 74,
    K = 75, L = 76, M = 77, N = 78, O = 79, P = 80, Q = 81, R = 82, S = 83, T = 84, U = 85, V = 86, W = 87, X = 88, Y = 89, Z = 90, LeftWindows = 91,
    RightWindows = 92, Apps = 93, Sleep = 95, NumPad0 = 96, NumPad1 = 97, NumPad2 = 98, NumPad3 = 99, NumPad4 = 100, NumPad5 = 101, NumPad6 = 102,
    NumPad7 = 103, NumPad8 = 104, NumPad9 = 105, Multiply = 106, Add = 107, Separator = 108, Subtract = 109, Decimal = 110, Divide = 111, F1 = 112,
    F2 = 113, F3 = 114, F4 = 115, F5 = 116, F6 = 117, F7 = 118, F8 = 119, F9 = 120, F10 = 121, F11 = 122, F12 = 123, F13 = 124, F14 = 125, F15 = 126,
    F16 = 127, F17 = 128, F18 = 129, F19 = 130, F20 = 131, F21 = 132, F22 = 133, F23 = 134, F24 = 135, NumLock = 144, Scroll = 145, LeftShift = 160,
    RightShift = 161, LeftControl = 162, RightControl = 163, LeftAlt = 164, RightAlt = 165, BrowserBack = 166, BrowserForward = 167,
    BrowserRefresh = 168, BrowserStop = 169, BrowserSearch = 170, BrowserFavorites = 171, BrowserHome = 172, VolumeMute = 173, VolumeDown = 174,
    VolumeUp = 175, MediaNextTrack = 176, MediaPreviousTrack = 177, MediaStop = 178, MediaPlayPause = 179, LaunchMail = 180, SelectMedia = 181,
    LaunchApplication1 = 182, LaunchApplication2 = 183, OemSemicolon = 186, OemPlus = 187, OemComma = 188, OemMinus = 189, OemPeriod = 190,
    OemQuestion = 191, OemTilde = 192, OemOpenBrackets = 219, OemPipe = 220, OemCloseBrackets = 221, OemQuotes = 222, Oem8 = 223, OemBackslash = 226,
    ProcessKey = 229, Attn = 246, Crsel = 247, Exsel = 248, EraseEof = 249, Play = 250, Zoom = 251, Pa1 = 253, OemClear = 254, ChatPadGreen = 202,
    ChatPadOrange = 203, Pause = 19, ImeConvert = 28, ImeNoConvert = 29, Kana = 21, Kanji = 25, OemAuto = 243, OemCopy = 242, OemEnlW = 244,

    // the mouse: its buttons, a wheel's click as a button that is down for one frame, and how far it went
    MouseLeft = 256, MouseRight, MouseMiddle, MouseX1, MouseX2, MouseWheelUp, MouseWheelDown,
    /// <summary>Notches this frame, away from the player above 0.</summary>
    MouseWheel = 272,
    /// <summary>Pixels this frame, right and up above 0.</summary>
    MouseX, MouseY,
    /// <summary>Both of them, for a <see cref="InputKind.Stick"/>.</summary>
    MouseMove = 288,

    // a gamepad, its buttons by where they are: A is the lowest of the four, whatever the maker prints on it
    PadA = 512, PadB, PadX, PadY, PadLeftShoulder, PadRightShoulder, PadBack, PadStart, PadGuide, PadLeftStickClick, PadRightStickClick,
    PadUp, PadDown, PadLeft, PadRight, PadMisc, PadPaddle1, PadPaddle2, PadPaddle3, PadPaddle4, PadTouchpad,
    /// <summary>0 to 1.</summary>
    PadLeftTrigger = 544, PadRightTrigger,
    /// <summary>-1 to 1, right and up above 0.</summary>
    PadLeftStickX, PadLeftStickY, PadRightStickX, PadRightStickY,
    /// <summary>Two ways at once, for a <see cref="InputKind.Stick"/>.</summary>
    PadLeftStick = 560, PadRightStick, PadCross
}

public static class InputControls
{
    public static InputDevice Device(this InputControl control) => (ushort)control switch { 0 => InputDevice.None, < 256 => InputDevice.Keyboard, < 512 => InputDevice.Mouse, _ => InputDevice.Gamepad };
    /// <summary>It gives two numbers.</summary>
    public static bool IsStick(this InputControl control) => control is InputControl.MouseMove or InputControl.PadLeftStick or InputControl.PadRightStick or InputControl.PadCross;
    /// <summary>It is down for one frame only, so it cannot be held.</summary>
    public static bool IsPulse(this InputControl control) => control is InputControl.MouseWheelUp or InputControl.MouseWheelDown;
    public static bool IsButton(this InputControl control) => (ushort)control is > 0 and < 272 or >= 512 and < 544;
    public static bool IsModifier(this InputControl control) => control is InputControl.LeftShift or InputControl.RightShift or InputControl.LeftControl
        or InputControl.RightControl or InputControl.LeftAlt or InputControl.RightAlt;
    /// <summary>What is moved by a hair and stays where it is let go of counts for nothing up to here; a trigger or a stick is a button past it.</summary>
    internal const float ButtonAt = .5f;
}
