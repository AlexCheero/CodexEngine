using CodexEngine.Accessibility;
using Gum;
using Gum.DataTypes;
using Gum.Forms;
using Gum.Forms.Controls;
using Gum.Input;
using Gum.Managers;
using Gum.Wireframe;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using RenderingLibrary;
using RenderingLibrary.Graphics;
using GumKeyboard = Gum.Input.Keyboard;
using XnaKeyboard = Microsoft.Xna.Framework.Input.Keyboard;

namespace CodexEngine.Ui;

/// <summary>How a game's <see cref="UiHost"/> loads and scales its Gum project.</summary>
public sealed class UiOptions
{
    /// <summary>Absolute path of the Gum project file (<c>.gumx</c>); null runs Gum with no project (code-built UI only).</summary>
    public string Project;
    /// <summary>Canvas height the screens are authored at.</summary>
    public float DesignHeight = 1080;
    public float MinZoom = .6f, MaxZoom = 2.5f;
    /// <summary>Watch the project folder and reload what changed (dev builds, whose content root is the project folder).</summary>
    public bool HotReload;
}

/// <summary>
/// Owns Gum for the process: loads the project, scales the canvas to the backbuffer, updates input and draws, restoring the
/// device state it changes. One per process (Gum is a singleton). Screens are authored in the Gum tool; presenters look
/// their parts up by name through <see cref="UiScreen"/>.
/// </summary>
public sealed class UiHost : IDisposable
{
    readonly Game game;
    readonly UiOptions options;
    readonly List<UiScreen> shown = new();
    readonly DeafCursor cursor;
    readonly DeafKeyboard keyboard;
    int lastWidth = -1, lastHeight = -1;
    bool inputEnabled = true;

    /// <summary>The Gum service this host drives (one per process).</summary>
    public static global::Gum.GumService Service => global::Gum.GumService.Default;

    public UiHost(Game game, UiOptions options)
    {
        this.game = game;
        this.options = options;
        // A second Initialize throws: Gum is one per process, and so is the host.
        Service.Initialize(game, options.Project);
        // Project texture filter is applied by Initialize; the engine always wants linear (a zoom other than 1 scales).
        Renderer.TextureFilter = TextureFilter.Linear;
        cursor = new DeafCursor(game.Window);
        FormsUtilities.SetCursor(cursor);
        keyboard = new DeafKeyboard(game);
        FormsUtilities.SetKeyboard(keyboard);
        Service.UseKeyboardDefaults();
        Service.UseGamepadDefaults();
        if (options.HotReload && options.Project != null)
        {
            Service.EnableHotReload(Path.GetFullPath(options.Project));
            Service.HotReloadCompleted += Rebind;
        }
    }

    /// <summary>False: the UI reacts to no mouse, key or pad (an unfocused window, a capture run).</summary>
    public bool InputEnabled
    {
        get => inputEnabled;
        set
        {
            if (value == inputEnabled) return;
            inputEnabled = value;
            cursor.Deaf = keyboard.Deaf = !value;
            var pads = FrameworkElement.GamePadsForUiControl;
            pads.Clear();
            if (value) foreach (var pad in Service.Gamepads) pads.Add(pad);
            if (value && virtualPad != null) pads.Add(virtualPad);
            if (!value) cursor.ClearInputValues();
        }
    }

    /// <summary>Backbuffer pixels per canvas unit.</summary>
    public float Zoom { get; private set; } = 1;
    /// <summary>The pointer is over a UI element that takes clicks: the game should ignore this click.</summary>
    public bool PointerOverUi => inputEnabled && cursor.VisualOver != null;
    /// <summary>A screen shown with <c>modal: true</c> is up.</summary>
    public bool HasModal
    {
        get
        {
            for (int i = 0; i < shown.Count; i++) if (shown[i].Modal && shown[i].Root.Visible) return true;
            return false;
        }
    }
    /// <summary>A text box has the keys.</summary>
    public bool KeyboardCaptured => InteractiveGue.CurrentInputReceiver is TextBoxBase;
    /// <summary>After a hot reload, once every <see cref="UiScreen"/> has rebound itself.</summary>
    public event Action Reloaded;
    public IReadOnlyList<UiScreen> Shown => shown;

    /// <summary>Shows a screen of the project by name; modal screens take all input and focus their first control.</summary>
    public UiScreen Show(string screen, bool modal = false)
    {
        var root = Build(screen);
        var shownScreen = new UiScreen(this, screen, root, modal);
        Attach(shownScreen);
        shown.Add(shownScreen);
        return shownScreen;
    }

    public void Hide(UiScreen screen)
    {
        if (!shown.Remove(screen)) return;
        Detach(screen);
    }

    GraphicalUiElement Build(string screen)
    {
        var project = ObjectFinder.Self.GumProjectSave
            ?? throw new InvalidOperationException($"UI: no Gum project is loaded, so there is no screen '{screen}'");
        ScreenSave save = null;
        foreach (var s in project.Screens) if (s.Name == screen) { save = s; break; }
        if (save == null) throw new ArgumentException($"UI: the project has no screen '{screen}'");
        var root = save.ToGraphicalUiElement();
        if (Mirrored) UiMirror.Apply(root);
        return root;
    }

    /// <summary>Screens are built turned round, for a language read from right to left (<see cref="UiMirror"/>). For those shown from here on: call <see cref="Rebuild"/> for the ones that are.</summary>
    public bool Mirrored { get; set; }

    /// <summary>Builds every shown screen again, as a hot reload does; each raises <see cref="UiScreen.Rebound"/>.</summary>
    public void Rebuild() => Rebind();

    void Attach(UiScreen screen)
    {
        if (screen.Modal) Service.ModalRoot.Children.Add(screen.Root);
        else screen.Root.AddToRoot();
        Contrast(screen.Root);
        screen.Root.UpdateLayout();
        if (screen.Modal) FocusFirst(screen.Root);
    }

    static void Detach(UiScreen screen)
    {
        if (screen.Modal) screen.Root.Parent = null;
        else screen.Root.RemoveFromRoot();
        screen.Root.RemoveFromManagers();
    }

    static bool FocusFirst(GraphicalUiElement element)
    {
        if (element is InteractiveGue interactive && interactive.FormsControlAsObject is FrameworkElement control && control.IsEnabled && control.IsVisible &&
            control is not Gum.Forms.Controls.Label && control is not StackPanel && control is not ScrollViewer && control is not Panel)
        {
            control.IsFocused = true;
            return true;
        }
        if (element.Children == null) return false;
        foreach (var child in element.Children)
            if (child is GraphicalUiElement gue && FocusFirst(gue)) return true;
        return false;
    }

    /// <summary>After a hot reload: every shown screen built again by name, then each told to fetch its references.</summary>
    void Rebind()
    {
        for (int i = 0; i < shown.Count; i++)
        {
            var screen = shown[i];
            Detach(screen);
            screen.Replace(Build(screen.Name));
            Attach(screen);
        }
        Renderer.TextureFilter = TextureFilter.Linear;
        for (int i = 0; i < shown.Count; i++) shown[i].RaiseRebound();
        Reloaded?.Invoke();
    }

    /// <summary>Once a frame, after the game read its own input. Rescales when the backbuffer size changed.</summary>
    public void Update(GameTime time)
    {
        var pp = game.GraphicsDevice.PresentationParameters;
        if (pp.BackBufferWidth != lastWidth || pp.BackBufferHeight != lastHeight) Rescale(pp.BackBufferWidth, pp.BackBufferHeight);
        if (virtualPad != null)
        {
            for (int i = 0; i < padButtons.Length; i++) virtualPad.SetButtonState(padButtons[i], Array.IndexOf(padDown, padButtons[i]) >= 0);
            virtualPad.SetConnected(true);
            virtualPad.Activity(time.TotalGameTime.TotalSeconds);
        }
        Service.Update(time);
        if (accessibility?.Narration == true) Narrate(); else told = null;
    }

    // ---- Accessibility
    AccessibilitySettings accessibility;
    float scale = 1;
    object told;

    /// <summary>
    /// Follows a player's settings from here on: the interface is drawn <see cref="AccessibilitySettings.TextScale"/> times as large (its
    /// canvas is that much smaller, so screens have to be laid out by their edges); elements with a state category
    /// <c>HighContrast</c> take its state <c>On</c> or <c>Off</c>; and the focused control is told through <see cref="Narrated"/>.
    /// </summary>
    public void Follow(AccessibilitySettings settings)
    {
        if (accessibility != null) accessibility.Changed -= Adapt;
        accessibility = settings;
        if (settings != null) settings.Changed += Adapt;
        Adapt();
    }

    void Adapt()
    {
        scale = accessibility?.TextScale ?? 1;
        lastWidth = lastHeight = -1;
        for (int i = 0; i < shown.Count; i++) Contrast(shown[i].Root);
    }

    void Contrast(GraphicalUiElement root) { if (accessibility != null) root.ApplyStateRecursive("HighContrast", accessibility.HighContrast ? "On" : "Off"); }

    /// <summary>With <see cref="AccessibilitySettings.Narration"/>: the text of a control that took the focus, and what kind it is (Button, CheckBox...), for a game's voice or screen reader.</summary>
    public event Action<string, string> Narrated;

    void Narrate()
    {
        var focused = InteractiveGue.CurrentInputReceiver as FrameworkElement;
        if (ReferenceEquals(focused, told)) return;
        told = focused;
        if (focused?.Visual == null || Narrated == null) return;
        var words = new System.Text.StringBuilder();
        Read(focused.Visual, words);
        Narrated(words.Length > 0 ? words.ToString() : focused.Visual.Name ?? "", focused.GetType().Name);
    }

    static void Read(GraphicalUiElement element, System.Text.StringBuilder words)
    {
        if (!element.Visible) return;
        if (element is Gum.GueDeriving.TextRuntime { Text: { Length: > 0 } text }) words.Append(words.Length > 0 ? " " : "").Append(text);
        if (element.Children == null) return;
        for (int i = 0; i < element.Children.Count; i++) if (element.Children[i] is GraphicalUiElement child) Read(child, words);
    }

    // ---- Synthetic input, for previews and checks: it stands in for the devices until StopSimulating. A host whose
    // InputEnabled is false ignores it as it ignores the devices.
    Gum.Input.GamePad virtualPad;
    GamepadButton[] padDown = [];
    static readonly GamepadButton[] padButtons = Enum.GetValues<GamepadButton>();

    /// <summary>The pointer at a backbuffer pixel, the left button down or up.</summary>
    public void SimulateMouse(int x, int y, bool leftDown) =>
        cursor.Synthetic = new MouseState(x, y, 0, leftDown ? ButtonState.Pressed : ButtonState.Released, ButtonState.Released,
            ButtonState.Released, ButtonState.Released, ButtonState.Released);

    /// <summary>These keys held, every other key up.</summary>
    public void SimulateKeys(params Keys[] down) => keyboard.Synthetic = new KeyboardState(down);

    /// <summary>A virtual gamepad, added beside the real ones, with these buttons held.</summary>
    public void SimulatePad(params GamepadButton[] down)
    {
        if (virtualPad == null)
        {
            virtualPad = new Gum.Input.GamePad();
            if (inputEnabled) FrameworkElement.GamePadsForUiControl.Add(virtualPad);
        }
        padDown = down;
    }

    public void StopSimulating() { cursor.Synthetic = null; keyboard.Synthetic = null; padDown = []; }

    /// <summary>The name of the control with keyboard and gamepad focus, and of the element under the pointer (for traces).</summary>
    public string FocusedName => (InteractiveGue.CurrentInputReceiver as FrameworkElement)?.Visual?.Name;
    public string HoveredName => cursor.VisualOver?.Name;

    void Rescale(int width, int height)
    {
        lastWidth = width; lastHeight = height;
        Zoom = Math.Clamp(height / options.DesignHeight, options.MinZoom, options.MaxZoom) * scale;
        SystemManagers.Default.Renderer.Camera.Zoom = Zoom;
        Service.CanvasWidth = width / Zoom;
        Service.CanvasHeight = height / Zoom;
        Service.Root.UpdateLayout();
        for (int i = 0; i < shown.Count; i++) if (shown[i].Modal) shown[i].Root.UpdateLayout();
    }

    /// <summary>Draws the UI to the current render target and puts back the device state Gum changes.</summary>
    public void Draw() => DrawService(game.GraphicsDevice);

    internal static void DrawService(GraphicsDevice device)
    {
        var blend = device.BlendState;
        var depth = device.DepthStencilState;
        var raster = device.RasterizerState;
        var sampler = device.SamplerStates[0];
        var scissor = device.ScissorRectangle;
        Service.Draw();
        device.BlendState = blend;
        device.DepthStencilState = depth;
        device.RasterizerState = raster;
        device.SamplerStates[0] = sampler;
        device.ScissorRectangle = scissor;
    }

    /// <summary>Canvas units to backbuffer pixels.</summary>
    public Rectangle ToPixels(float left, float top, float width, float height) =>
        new((int)MathF.Round(left * Zoom), (int)MathF.Round(top * Zoom), (int)MathF.Round(width * Zoom), (int)MathF.Round(height * Zoom));

    public void Dispose()
    {
        if (options.HotReload) Service.HotReloadCompleted -= Rebind;
        Follow(null);
        Service.Uninitialize();
    }

    /// <summary>
    /// Gum's cursor, made to see no buttons and no wheel while the UI's input is off. A button already held when the input
    /// comes on reads as up until it is let go: the press belonged to the game (a click that opened a menu), so it is not a
    /// push, and its release no click, on the UI that just came up.
    /// </summary>
    sealed class DeafCursor : Cursor
    {
        bool deaf;
        bool heldLeft, heldRight, heldMiddle;
        public MouseState? Synthetic;
        int x, y;
        public DeafCursor(GameWindow window) : base(window) { }

        public bool Deaf
        {
            get => deaf;
            set
            {
                if (value == deaf) return;
                deaf = value;
                if (deaf) return;
                var now = Synthetic ?? base.GetMouseState();
                heldLeft = now.LeftButton == ButtonState.Pressed;
                heldRight = now.RightButton == ButtonState.Pressed;
                heldMiddle = now.MiddleButton == ButtonState.Pressed;
            }
        }

        protected override MouseState GetMouseState()
        {
            if (deaf) return new MouseState(x, y, 0, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
            var state = Synthetic ?? base.GetMouseState();
            x = state.X; y = state.Y;
            if (!(heldLeft | heldRight | heldMiddle)) return state;
            heldLeft &= state.LeftButton == ButtonState.Pressed;
            heldRight &= state.RightButton == ButtonState.Pressed;
            heldMiddle &= state.MiddleButton == ButtonState.Pressed;
            return new MouseState(state.X, state.Y, state.ScrollWheelValue,
                heldLeft ? ButtonState.Released : state.LeftButton, heldMiddle ? ButtonState.Released : state.MiddleButton,
                heldRight ? ButtonState.Released : state.RightButton, state.XButton1, state.XButton2);
        }
    }

    /// <summary>Gum's keyboard, made to see no keys and no typed text while the UI's input is off.</summary>
    sealed class DeafKeyboard : GumKeyboard
    {
        public bool Deaf { get => processor.Deaf; set => processor.Deaf = value; }
        public KeyboardState? Synthetic { get => processor.Synthetic; set => processor.Synthetic = value; }
        readonly DeafKeys processor = new();
        public DeafKeyboard(Game game) : base(game) { KeyboardStateProcessor = processor; }
        protected override string GetTypedText()
        {
            var text = base.GetTypedText();
            return Deaf ? string.Empty : text;
        }
    }

    /// <summary>
    /// The keys Gum sees: none while deaf; once the input comes on, a key already held then (the one that opened the screen:
    /// Enter on a menu line, Esc) is neither down nor pushed until it is let go, or it would press the focused button at once.
    /// </summary>
    public sealed class DeafKeys : KeyboardStateProcessor
    {
        bool deaf;
        public KeyboardState? Synthetic;
        /// <summary>Per key: 0 live, 1 held since the input came on, 2 let go this frame.</summary>
        readonly byte[] stale = new byte[256];
        bool anyStale;

        public bool Deaf
        {
            get => deaf;
            set
            {
                if (value == deaf) return;
                deaf = value;
                anyStale = false;
                Array.Clear(stale);
                if (deaf) return;
                var now = Read();
                for (int k = 0; k < stale.Length; k++)
                    if (now.IsKeyDown((Keys)k)) { stale[k] = 1; anyStale = true; }
            }
        }

        KeyboardState Read() => Synthetic ?? XnaKeyboard.GetState();

        protected override KeyboardState GetKeyboardState() => deaf ? default : Read();

        public override void Update()
        {
            base.Update();
            if (!anyStale) return;
            // (a stale key stays masked the frame it reads up, so its release is not reported either; free the frame after)
            anyStale = false;
            for (int k = 0; k < stale.Length; k++)
            {
                if (stale[k] == 2) stale[k] = 0;
                else if (stale[k] == 1 && !base.IsKeyDown((Keys)k)) stale[k] = 2;
                anyStale |= stale[k] != 0;
            }
        }

        bool Stale(Keys key) => anyStale && (uint)key < (uint)stale.Length && stale[(int)key] != 0;
        public override bool IsKeyDown(Keys key) => !Stale(key) && base.IsKeyDown(key);
        public override bool KeyPushed(Keys key) => !Stale(key) && base.KeyPushed(key);
        public override bool KeyReleased(Keys key) => !Stale(key) && base.KeyReleased(key);
    }
}
