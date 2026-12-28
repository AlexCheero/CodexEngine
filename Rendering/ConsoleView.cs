using CodexEngine.Commands;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Rendering;

/// <summary>
/// A developer's console over the picture: ` (the key left of 1) or F10 drops it down over the top of the screen. While it is open it
/// has the keyboard and the mouse: Enter runs the line, Up/Down walk the history, Tab completes (again: the next match), PgUp/PgDn and the
/// wheel scroll, a double click on a line that offers a command (help's, <see cref="ConsoleCommands.Offer"/>) runs or begins it, Esc or `
/// closes it. Each frame <see cref="Update"/> with the keys and the mouse (true: they are the console's, not the game's) and
/// <see cref="Draw"/> over the HUD. The game shows its pointer while <see cref="Open"/> and reads its mouse through <see cref="ForGame"/>. <see cref="Readouts"/> are lines a command turns on, shown whether it is open or not. Closed with no readout on, a frame
/// costs and allocates nothing.
/// </summary>
public sealed class ConsoleView : IDisposable
{
    /// <summary>A line kept at the top of the screen while its switch is on, asked for again every 15 frames.</summary>
    /// <param name="Mark">Also marks the middle of the screen (what the line is about is there).</param>
    public sealed record Readout(Func<bool> Shown, Func<string> Text, Color Color, bool Mark = false)
    {
        internal string Now = "";
        internal int Wait;
    }

    public readonly ConsoleSession Session;
    public readonly List<Readout> Readouts = new();
    /// <summary>The key besides ` that opens and closes it.</summary>
    public Keys Key = Keys.F10;
    public Color Typed = new(238, 237, 218), Asked = new(248, 180, 87), Said = new(200, 206, 200), Back = new(8, 12, 16, 215);
    /// <summary>Behind the line under the pointer when it offers a command.</summary>
    public Color Pointed = new(248, 180, 87, 60);
    /// <summary>The rows a notch of the wheel scrolls.</summary>
    public int WheelRows = 3;
    /// <summary>The longest between the two presses of a double click (seconds).</summary>
    public float DoubleClick = .4f;
    public bool Open;

    readonly GraphicsDevice gpu;
    readonly GridFont font;
    readonly bool ownsFont;
    readonly SpriteBatch batch;
    readonly Texture2D pixel;
    readonly Queue<char> typed = new();
    readonly Action<char> onText;
    // The said lines wrapped to the width, made again when they or it change.
    readonly List<string> wrapped = new(), sources = new();   // (sources: the said line each row is of)
    int wrappedChanges = -1, wrappedWidth;
    // The panel as it was last drawn, which is what is pointed at: how many rows it has, the one after the last shown, their foot and height.
    int shownRows, shownEnd;
    float shownFoot, shownStep;
    // The mouse: as it was, the wheel's turn not yet a whole row, all of the wheel the console took from the game, a button still down
    // since it was the console's, the offering line under the pointer, and the one clicked last with its time.
    MouseState lastMouse;
    bool mouseKnown, heldOver;
    int turned, wheelTaken;
    string over, clicked;
    long clickedAt;

    /// <param name="font">The game's face (it stays the game's); null: the built-in one.</param>
    public ConsoleView(GraphicsDevice gpu, ConsoleSession session, GridFont font = null)
    {
        this.gpu = gpu;
        Session = session;
        ownsFont = font == null;
        this.font = font ?? new GridFont(gpu);
        batch = new SpriteBatch(gpu);
        pixel = new Texture2D(gpu, 1, 1); pixel.SetData([Color.White]);
        onText = c => { if (Open) lock (typed) typed.Enqueue(c); };
        TextInputEXT.TextInput += onText;
    }

    /// <summary>Lines run as if typed, for a run nobody types in, and the console left open to be seen: <see cref="ConsoleSession.RunScripted"/>.</summary>
    public void RunScripted(IEnumerable<string> lines, Action<string> echo)
    {
        Open = true;
        Session.RunScripted(lines, echo);
    }

    /// <summary>One frame's keys and mouse, open or not: true when they are the console's (the game ignores them then).</summary>
    /// <param name="mouse">As the device tells it; null: the console takes no mouse.</param>
    public bool Update(KeyboardState keys, KeyboardState last, MouseState? mouse = null)
    {
        bool taken = UpdateKeys(keys, last, out bool toggled);
        if (mouse is { } now) UpdateMouse(now, taken, toggled);
        return taken;
    }

    /// <summary>The mouse as the game may see it, asked after <see cref="Update"/>: what the console did not take. Its place is always told;
    /// while the console is open no button is down (nor one pressed there, until it is let go) and the wheel stands still.</summary>
    public MouseState ForGame(MouseState mouse)
    {
        int wheel = mouse.ScrollWheelValue - wheelTaken;
        return heldOver
            ? new MouseState(mouse.X, mouse.Y, wheel, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released)
            : new MouseState(mouse.X, mouse.Y, wheel, mouse.LeftButton, mouse.MiddleButton, mouse.RightButton, mouse.XButton1, mouse.XButton2);
    }

    void UpdateMouse(MouseState now, bool taken, bool toggled)
    {
        var was = mouseKnown ? lastMouse : now;
        lastMouse = now; mouseKnown = true;
        over = null;
        if (taken) heldOver = true;
        else if (now.LeftButton == ButtonState.Released && now.RightButton == ButtonState.Released && now.MiddleButton == ButtonState.Released &&
            now.XButton1 == ButtonState.Released && now.XButton2 == ButtonState.Released) heldOver = false;
        if (!taken) return;
        int wheel = now.ScrollWheelValue - was.ScrollWheelValue;
        wheelTaken += wheel;
        // (the frame it opens in, the mouse may still tell how far it went, not where it is)
        if (toggled) { turned = 0; clicked = null; return; }
        string said = Offering(now.X, now.Y);
        over = said;
        if (now.LeftButton == ButtonState.Pressed && was.LeftButton == ButtonState.Released)
        {
            long at = System.Diagnostics.Stopwatch.GetTimestamp();
            if (said != null && ReferenceEquals(said, clicked) && System.Diagnostics.Stopwatch.GetElapsedTime(clickedAt, at).TotalSeconds <= DoubleClick)
            {
                Session.Pick(said);
                clicked = null;
            }
            else { clicked = said; clickedAt = at; }
        }
        // A notch is 120; a finer wheel's turn adds up.
        turned += wheel * WheelRows;
        int rows = turned / 120;
        turned -= rows * 120;
        if (rows != 0) Scroll(rows);
    }

    /// <summary>The said line drawn at a point of the screen when it offers something (null: none does).</summary>
    string Offering(int x, int y)
    {
        if (shownStep <= 0 || x < 0 || y >= shownFoot) return null;
        int row = shownEnd - 1 - (int)((shownFoot - y) / shownStep);
        if (row < Math.Max(0, shownEnd - shownRows) || row >= sources.Count) return null;
        return Session.Commands.Offered(sources[row]) != null ? sources[row] : null;
    }

    void Scroll(int rows)
    {
        if (shownRows == 0) { Session.ScrollBy(rows); return; }
        Wrap(wrappedWidth);
        Session.ScrollBy(rows, Math.Max(0, wrapped.Count - shownRows));
    }

    bool UpdateKeys(KeyboardState keys, KeyboardState last, out bool toggled)
    {
        toggled = false;
        bool Pressed(Keys k) => keys.IsKeyDown(k) && !last.IsKeyDown(k);
        if (Pressed(Keys.OemTilde) || Pressed(Key) || Open && Pressed(Keys.Escape))
        {
            Open = !Open; toggled = true;
            if (Open) TextInputEXT.StartTextInput(); else TextInputEXT.StopTextInput();
            lock (typed) typed.Clear();
            return true;
        }
        if (!Open) return false;
        lock (typed)
            while (typed.Count > 0)
            {
                char c = typed.Dequeue();
                if (c == '\b') Session.Backspace();
                // Printable ASCII only (the font has no more); the console key's own characters are not typed.
                else if (c >= 32 && c < 127 && c != '`' && c != '~') Session.Type(c);
            }
        if (Pressed(Keys.Enter)) Session.Submit();
        if (Pressed(Keys.Up)) Session.Recall(-1);
        if (Pressed(Keys.Down)) Session.Recall(1);
        if (Pressed(Keys.PageUp)) Scroll(8);
        if (Pressed(Keys.PageDown)) Scroll(-8);
        if (Pressed(Keys.Tab)) Session.Complete();
        return true;
    }

    void Rect(float x, float y, float w, float h, Color c) => batch.Draw(pixel, new Rectangle((int)x, (int)y, (int)w, (int)h), c);

    /// <summary>The panel (when open) and the readouts (when on).</summary>
    /// <param name="time">Seconds, for the caret's blink.</param>
    public void Draw(float time)
    {
        bool any = Open;
        for (int i = 0; i < Readouts.Count; i++) any |= Readouts[i].Shown();
        if (!any) return;
        int w = gpu.Viewport.Width, h = gpu.Viewport.Height;
        float ui = Math.Clamp(h / 900f, .7f, 2f);
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
        float top = Open ? h * .45f + 8 * ui : 10 * ui;
        for (int i = 0; i < Readouts.Count; i++)
        {
            var r = Readouts[i];
            if (!r.Shown()) continue;
            if (r.Wait-- <= 0) { r.Now = r.Text() ?? ""; r.Wait = 15; }
            float size = 17 * ui, tw = font.Width(r.Now, size);
            Rect(w / 2f - tw / 2 - 8 * ui, top - 4 * ui, tw + 16 * ui, size + 8 * ui, new Color(0, 0, 0, 160));
            font.Draw(batch, r.Now, w / 2f - tw / 2, top, size, r.Color);
            if (r.Mark)
            {
                float arm = 7 * ui, thick = Math.Max(1, 1.5f * ui);
                var mark = new Color((int)r.Color.R, r.Color.G, r.Color.B, 220);
                Rect(w / 2f - arm, h / 2f - thick / 2, arm * 2, thick, mark);
                Rect(w / 2f - thick / 2, h / 2f - arm, thick, arm * 2, mark);
            }
            top += size + 12 * ui;
        }
        if (Open)
        {
            float height = h * .45f, size = 16 * ui, step = size * 1.2f, pad = 12 * ui;
            Rect(0, 0, w, height, Back);
            Rect(0, height - 2, w, 2, Asked);
            float inputY = height - pad - size;
            float x = font.Draw(batch, "> ", pad, inputY, size, Typed);
            x = font.Draw(batch, Session.Line, x, inputY, size, Typed);
            if (time % 1 < .55f) font.Draw(batch, '_', x, inputY, size, Typed);
            int rows = Math.Max(1, (int)((inputY - pad - 4) / step));
            Wrap(Math.Max(20, (int)((w - 2 * pad) / font.Width(1, size))));
            // The newest lines at the bottom, shifted up by the scroll.
            int end = Math.Max(0, wrapped.Count - Math.Min(Session.Scroll, Math.Max(0, wrapped.Count - rows)));
            shownRows = rows; shownEnd = end; shownFoot = inputY - 4; shownStep = step;
            for (int i = Math.Max(0, end - rows); i < end; i++)
            {
                float y = shownFoot - (end - i) * step;
                if (over != null && ReferenceEquals(sources[i], over)) Rect(0, y, w, step, Pointed);
                font.Draw(batch, wrapped[i], pad, y, size, wrapped[i].StartsWith("> ", StringComparison.Ordinal) ? Asked : Said);
            }
            if (Session.Scroll > 0)
            {
                Span<char> note = stackalloc char[32];
                note.TryWrite($"[scrolled {Session.Scroll}]", out int n);
                font.Draw(batch, note[..n], w - pad - font.Width(n, size), pad, size, new Color(150, 160, 160));
            }
        }
        batch.End();
    }

    void Wrap(int width)
    {
        if (wrappedChanges == Session.Changes && wrappedWidth == width) return;
        wrappedChanges = Session.Changes; wrappedWidth = width;
        wrapped.Clear(); sources.Clear();
        foreach (var l in Session.Output)
        {
            ConsoleText.Wrap(l, width, wrapped);
            while (sources.Count < wrapped.Count) sources.Add(l);
        }
    }

    public void Dispose()
    {
        TextInputEXT.TextInput -= onText;
        batch.Dispose(); pixel.Dispose();
        if (ownsFont) font.Dispose();
    }
}
