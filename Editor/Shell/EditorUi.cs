using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Editor;

/// <summary>
/// The editor's panels, drawn and answered in one pass a frame (immediate mode): a panel is begun over a rectangle, its
/// rows are laid out from the top and scroll with the wheel, each call draws one control and returns what the mouse or the
/// keys did to it. Numbers are dragged sideways (Shift a tenth, Ctrl ten times), or clicked and typed.
/// </summary>
public sealed partial class EditorUi : IDisposable
{
    public static readonly Color Back = new(30, 32, 36), Bar = new(40, 43, 49), Well = new(20, 22, 25), Over = new(62, 67, 77), On = new(58, 104, 160),
        Ink = new(226, 226, 220), Dim = new(142, 146, 152), Amber = new(248, 180, 87), Red = new(226, 92, 82), Edge = new(12, 13, 15);

    readonly GraphicsDevice gpu;
    readonly SpriteBatch batch;
    readonly Texture2D pixel;
    readonly EditorFont font;
    static readonly RasterizerState Clipped = new() { CullMode = CullMode.None, ScissorTestEnable = true };

    MouseState mouse, lastMouse;
    KeyboardState keys, lastKeys;
    readonly Queue<char> typed = new();
    readonly Action<char> typing;
    string typedLine = "";
    bool textOn;

    // The panel being laid out, and each panel's scroll.
    Rectangle panel;
    string panelId;
    int x, y, top;
    readonly Dictionary<string, int> scrolls = new(), heights = new();
    readonly HashSet<string> folded = new(), unfolded = new();
    // Side by side: the cell of the row the next control takes.
    int rowCells, rowCell;

    // The control held by the mouse, and the one typed into (with its text so far).
    string held, focus, buffer = "";
    float heldFrom;
    int heldX;
    bool heldMoved, focusSeen, heldSeen;
    string tip;

    /// <summary>The height of a row (pixels).</summary>
    public int Row { get; }
    const int Pad = 6;

    public EditorUi(GraphicsDevice gpu, string fonts)
    {
        this.gpu = gpu;
        batch = new SpriteBatch(gpu);
        pixel = new Texture2D(gpu, 1, 1); pixel.SetData([Color.White]);
        font = new EditorFont(gpu, fonts, gpu.DisplayMode.Height >= 1600 ? 24 : 16);
        Row = font.Height + 5;
        typing = c => { lock (typed) typed.Enqueue(c); };
        TextInputEXT.TextInput += typing;
    }

    /// <summary>A letter's width.</summary>
    public int Letter => font.Advance;
    /// <summary>A control has the mouse (a number being dragged): the change is not finished.</summary>
    public bool Holding => held != null;
    /// <summary>A text is being typed: the keys are its.</summary>
    public bool Typing => focus != null;
    /// <summary>Typing goes to this box, as it stood when the frame began.</summary>
    public bool TypingIn(string id) => focus == id;
    /// <summary>What the control under the mouse wants to say.</summary>
    public string Tip => tip;
    bool Clicked => mouse.LeftButton == ButtonState.Pressed && lastMouse.LeftButton == ButtonState.Released;
    bool RightClicked => mouse.RightButton == ButtonState.Pressed && lastMouse.RightButton == ButtonState.Released;
    bool KeyPressed(Keys k) => keys.IsKeyDown(k) && !lastKeys.IsKeyDown(k);

    /// <summary>Starts a frame's controls with its input.</summary>
    public void Begin(MouseState mouse, MouseState lastMouse, KeyboardState keys, KeyboardState lastKeys)
    {
        this.mouse = mouse; this.lastMouse = lastMouse; this.keys = keys; this.lastKeys = lastKeys;
        tip = null;
        typedLine = "";
        lock (typed)
            while (typed.Count > 0) { char c = typed.Dequeue(); if (focus != null) typedLine += c; }
        // (a control that went away, its asset closed, lets go)
        if (held != null && !heldSeen) held = null;
        if (focus != null && !focusSeen) focus = null;
        heldSeen = focusSeen = false;
        if (textOn != (focus != null))
        {
            textOn = focus != null;
            if (textOn) TextInputEXT.StartTextInput(); else TextInputEXT.StopTextInput();
        }
    }

    // ---------------------------------------------------------------- panels
    /// <param name="wheel">The mouse wheel scrolls it; false: the caller has another use for the wheel.</param>
    public void BeginPanel(string id, Rectangle at, Color? back = null, bool wheel = true)
    {
        panel = at; panelId = id; rowCells = 0;
        gpu.ScissorRectangle = Rectangle.Intersect(at, gpu.Viewport.Bounds);
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.PointClamp, DepthStencilState.None, Clipped);
        Fill(at, back ?? Back);
        int scroll = scrolls.GetValueOrDefault(id), most = Math.Max(0, heights.GetValueOrDefault(id) - at.Height);
        if (wheel && at.Contains(mouse.X, mouse.Y)) scroll -= (mouse.ScrollWheelValue - lastMouse.ScrollWheelValue) * Row * 3 / 120;
        scrolls[id] = scroll = Math.Clamp(scroll, 0, most);
        x = at.X + Pad; y = at.Y + Pad - scroll; top = y;
    }

    public void EndPanel()
    {
        int height = y - top + Pad * 2;
        heights[panelId] = height;
        if (height > panel.Height)
        {
            int bar = Math.Max(20, panel.Height * panel.Height / height);
            Fill(new Rectangle(panel.Right - 4, panel.Y + (panel.Height - bar) * scrolls[panelId] / Math.Max(1, height - panel.Height), 4, bar), Over);
        }
        batch.End();
    }

    /// <summary>The next <paramref name="cells"/> controls stand side by side in one row.</summary>
    public void Columns(int cells) { rowCells = cells; rowCell = 0; }

    Rectangle Next()
    {
        int width = panel.Width - Pad * 2 - 4;
        if (rowCells <= 0) { var r = new Rectangle(x, y, width, Row - 2); y += Row; return r; }
        int cell = width / rowCells;
        var at = new Rectangle(x + cell * rowCell, y, cell - 3, Row - 2);
        if (++rowCell >= rowCells) { rowCells = 0; y += Row; }
        return at;
    }

    bool IsOver(Rectangle r) => held == null && panel.Contains(mouse.X, mouse.Y) && r.Contains(mouse.X, mouse.Y);
    bool Visible(Rectangle r) => r.Intersects(panel);

    /// <summary>Scrolls the panel, from the next frame on, so that the next row is in sight.</summary>
    public void ScrollHere()
    {
        if (y >= panel.Y && y + Row <= panel.Bottom) return;
        scrolls[panelId] = Math.Max(0, y - top - panel.Height / 2);
    }

    /// <summary>The next row of a long list is out of sight: then it takes its place and is not to be laid out.</summary>
    public bool SkipRow()
    {
        if (rowCells > 0 || y + Row > panel.Y && y < panel.Bottom) return false;
        y += Row;
        return true;
    }

    /// <summary>
    /// Of the next <paramref name="count"/> rows of one control each, those in sight: the ones before them take their place at once. Lay out
    /// <c>First</c> to before <c>End</c>, then <see cref="RowsAfter"/> with what is left. A list of thousands costs what is seen of it.
    /// </summary>
    public (int First, int End) Rows(int count)
    {
        rowCells = 0;
        int first = Math.Clamp((panel.Y - y) / Row, 0, count), end = Math.Clamp((panel.Bottom - y + Row - 1) / Row, first, count);
        y += first * Row;
        return (first, end);
    }
    public void RowsAfter(int count) => y += count * Row;

    void Fill(Rectangle r, Color c) => batch.Draw(pixel, r, c);

    void Write(string s, int x, int y, Color c, int width)
    {
        int most = Math.Max(0, width / font.Advance);
        font.Draw(batch, s.Length > most ? s.AsSpan(0, most) : s, x, y, c);
    }

    // ---------------------------------------------------------------- controls
    public void Space(int pixels = 6) => y += pixels;

    public void Label(string text, Color? color = null)
    {
        var r = Next();
        if (Visible(r)) Write(text, r.X + 2, r.Y + 2, color ?? Dim, r.Width);
    }

    /// <summary>Text over as many rows as it takes, broken between words.</summary>
    public void Paragraph(string text, Color? color = null)
    {
        int most = Math.Max(8, (panel.Width - Pad * 2 - 4) / font.Advance);
        for (int at = 0; at < text.Length;)
        {
            int end = Math.Min(text.Length, at + most);
            if (end < text.Length && text.LastIndexOf(' ', end, end - at) is var space && space > at) end = space;
            Label(text[at..end], color);
            at = end;
            while (at < text.Length && text[at] == ' ') at++;
        }
    }

    /// <summary>A section's title; clicked, it folds. True: its rows show.</summary>
    /// <param name="closed">It is folded until clicked.</param>
    /// <param name="open">It is opened now, however it was.</param>
    public bool Section(string title, Color? ink = null, string help = null, bool closed = false, bool open = false)
    {
        string id = panelId + "#" + title;
        if (open && closed) folded.Add(id); else if (open) folded.Remove(id);
        return Section(title, ink, help, [], out _, closed);
    }

    /// <summary>A section with small buttons at its end, the first one last: each a sign and what it does. <paramref name="sign"/>: the one clicked, or 0.</summary>
    public bool Section(string title, Color? ink, string help, ReadOnlySpan<(char Sign, string Help)> signs, out char sign) => Section(title, ink, help, signs, out sign, closed: false);

    bool Section(string title, Color? ink, string help, ReadOnlySpan<(char Sign, string Help)> signs, out char sign, bool closed)
    {
        y += 4;
        var r = Next();
        string id = panelId + "#" + title;
        SeeRow(r);
        bool over = IsOver(r);
        int at = over && mouse.X < r.Right ? (r.Right - 1 - mouse.X) / Row : -1;
        if (at >= signs.Length) at = -1;
        if (over && help != null) tip = help;
        if (at >= 0) tip = signs[at].Help;
        sign = at >= 0 && Clicked ? signs[at].Sign : '\0';
        if (over && at < 0 && Clicked && !folded.Remove(id)) folded.Add(id);
        // (for one closed at first the set holds those that were opened)
        bool open = folded.Contains(id) == closed;
        if (Visible(r))
        {
            Fill(r, Bar);
            Write((open ? "- " : "+ ") + title, r.X + 4, r.Y + 2, ink ?? Ink, r.Width - Row * Math.Max(1, signs.Length));
            for (int i = 0; i < signs.Length; i++)
            {
                var one = new Rectangle(r.Right - Row * (i + 1), r.Y, Row, r.Height);
                if (i == at) Fill(one, Over);
                Write(signs[i].Sign.ToString(), one.X + (one.Width - font.Advance) / 2, one.Y + 2, i != at ? Dim : signs[i].Sign == 'x' ? Red : Ink, one.Width);
            }
        }
        return open;
    }

    /// <summary>A line that opens and closes what is under it (closed at first).</summary>
    public bool Fold(string id, string label)
    {
        var r = Next();
        if (IsOver(r) && Clicked && !unfolded.Remove(id)) unfolded.Add(id);
        bool open = unfolded.Contains(id);
        if (Visible(r)) Write((open ? "- " : "+ ") + label, r.X + 2, r.Y + 2, Dim, r.Width);
        return open;
    }

    /// <summary>The mouse is on the row laid out last (also while something is dragged): a section's title, a tree's line, an entry.</summary>
    public bool OnRow { get; private set; }
    /// <summary>How far down that row the mouse is, 0 at its top to 1.</summary>
    public float RowPart => Math.Clamp((mouse.Y - lastRow.Y) / (float)Math.Max(1, lastRow.Height), 0, 1);
    Rectangle lastRow;
    /// <summary>The left button is down, and where the mouse is: for what is dragged between rows.</summary>
    public bool MouseDown => mouse.LeftButton == ButtonState.Pressed;
    public int MouseY => mouse.Y;

    void SeeRow(Rectangle r)
    {
        lastRow = r;
        // (with the gap below it: what is let go between two rows is on one of them)
        OnRow = panel.Contains(mouse.X, mouse.Y) && new Rectangle(r.X, r.Y, r.Width, Row).Contains(mouse.X, mouse.Y);
    }

    /// <summary>Shows where something dragged would go at the row laid out last: a line above it (-1) or below it (1), or all of it (0).</summary>
    public void MarkRow(int where) =>
        Fill(where == 0 ? lastRow : new Rectangle(lastRow.X, where < 0 ? lastRow.Y - 2 : lastRow.Bottom, lastRow.Width, 2), where == 0 ? Amber * .4f : Amber);

    /// <summary>A line of a tree, with words at its <paramref name="end"/> and a <paramref name="bar"/> as <see cref="Entry"/> has. Pressed: the mouse went down on it; toggled: on its - or +.</summary>
    public (bool Pressed, bool Toggled) Branch(string text, int depth, bool hasChildren, bool open, bool selected, Color ink, bool target,
        string end = "", Color? endInk = null, Color? bar = null, string help = null)
    {
        var r = Next();
        int at = r.X + 4 + depth * font.Advance * 2;
        bool over = IsOver(r), overSign = hasChildren && over && mouse.X < at + font.Advance * 2;
        SeeRow(r);
        if (over && help != null) tip = help;
        if (Visible(r))
        {
            if (selected || over || target) Fill(r, target ? Amber * .5f : selected ? On : Over);
            if (bar is { } c) Fill(new Rectangle(r.X, r.Y, 4, Row), c);
            if (hasChildren) Write(open ? "-" : "+", at, r.Y + 2, Dim, r.Right - at);
            int tail = Math.Min(end.Length * font.Advance, r.Width / 2);
            Write(text, at + font.Advance * 2, r.Y + 2, ink, r.Right - at - font.Advance * 2 - (tail > 0 ? tail + font.Advance : 0));
            if (tail > 0) Write(end, r.Right - 2 - tail, r.Y + 2, selected ? Ink : endInk ?? Dim, tail);
        }
        return (over && !overSign && Clicked, overSign && Clicked);
    }

    public bool Button(string label, bool on = false, string help = null, Color? ink = null, bool enabled = true)
    {
        var r = Next();
        bool over = enabled && IsOver(r);
        if (over && help != null) tip = help;
        if (Visible(r))
        {
            Fill(r, on ? On : over ? Over : Bar);
            Write(label, r.X + Math.Max(4, (r.Width - label.Length * font.Advance) / 2), r.Y + 2, enabled ? ink ?? Ink : Dim * .7f, r.Width - 4);
        }
        return over && Clicked;
    }

    /// <summary>A row of a list. <paramref name="mark"/>: changed by hand (a bar at its left edge).</summary>
    public bool Item(string text, bool selected, bool mark = false, Color? dot = null, string help = null)
    {
        var r = Next();
        bool over = IsOver(r);
        if (over && help != null) tip = help;
        if (Visible(r))
        {
            if (selected || over) Fill(r, selected ? On : Over);
            if (mark) Fill(new Rectangle(r.X, r.Y, 3, r.Height), Amber);
            int at = r.X + 8;
            if (dot is { } c) { Fill(new Rectangle(at, r.Y + r.Height / 2 - 4, 8, 8), c); at += 14; }
            Write(text, at, r.Y + 2, mark ? Amber : Ink, r.Right - at);
        }
        return over && Clicked;
    }

    /// <summary>A row of a list with words at its end, and a <paramref name="bar"/> at its left edge that joins it to neighbours of the same colour.</summary>
    public bool Entry(string text, bool selected, Color ink, string end = "", Color? endInk = null, Color? bar = null, string help = null)
    {
        var r = Next();
        SeeRow(r);
        bool over = IsOver(r);
        if (over && help != null) tip = help;
        if (Visible(r))
        {
            if (selected || over) Fill(r, selected ? On : Over);
            if (bar is { } c) Fill(new Rectangle(r.X, r.Y, 4, Row), c);
            int tail = Math.Min(end.Length * font.Advance, r.Width / 2);
            Write(text, r.X + 8, r.Y + 2, ink, r.Width - 8 - (tail > 0 ? tail + font.Advance : 0));
            if (tail > 0) Write(end, r.Right - 2 - tail, r.Y + 2, selected ? Ink : endInk ?? Dim, tail);
        }
        return over && Clicked;
    }

    public bool Toggle(string label, bool value, string help = null, bool mark = false)
    {
        var r = Next();
        bool over = IsOver(r);
        if (over && help != null) tip = help;
        if (Visible(r))
        {
            if (over) Fill(r, Over);
            var box = new Rectangle(r.X + 4, r.Y + (r.Height - 14) / 2, 14, 14);
            Fill(box, Well);
            if (value) Fill(new Rectangle(box.X + 3, box.Y + 3, 8, 8), mark ? Amber : On);
            Write(label, box.Right + 6, r.Y + 2, mark ? Amber : Ink, r.Right - box.Right - 6);
        }
        return over && Clicked;
    }

    /// <summary>One line of text; true each time it changed. Escape leaves it, and empties it where it <paramref name="clears"/> (a search).</summary>
    public bool Text(string id, ref string value, string hint, bool clears = true)
    {
        var r = Next();
        bool over = IsOver(r), mine = focus == id;
        if (over && Clicked) { focus = id; mine = true; }
        else if (mine && Clicked) { focus = null; mine = false; }
        bool changed = false;
        if (mine)
        {
            focusSeen = true;
            foreach (char c in typedLine)
            {
                if (c == '\b') { if (value.Length > 0) { value = value[..^1]; changed = true; } }
                else if (c >= 32) { value += c; changed = true; }
            }
            if (KeyPressed(Keys.Escape)) { if (clears) { changed |= value.Length > 0; value = ""; } focus = null; }
            else if (KeyPressed(Keys.Enter)) focus = null;
        }
        if (Visible(r))
        {
            Fill(r, mine ? Edge : Well);
            bool empty = value.Length == 0 && !mine;
            Write(empty ? hint : value + (mine ? "_" : ""), r.X + 4, r.Y + 2, empty ? Dim : Ink, r.Width - 6);
        }
        return changed;
    }

    /// <summary>
    /// A number: dragged sideways by <paramref name="step"/> a pixel, or clicked and typed (Enter or a click elsewhere takes
    /// it, Escape leaves it as it was). True when it changed.
    /// </summary>
    public bool Number(string id, string label, ref float value, float step, float min, float max, string format = "0.000", Color? ink = null, string help = null) =>
        NumberIn(Next(), id, label, ref value, step, min, max, format, ink, help);

    /// <summary>The same anywhere within the panel.</summary>
    public bool NumberIn(Rectangle r, string id, string label, ref float value, float step, float min, float max, string format = "0.000", Color? ink = null, string help = null)
    {
        bool over = IsOver(r), mine = focus == id, changed = false;
        if (over && help != null) tip = help;
        if (mine)
        {
            focusSeen = true;
            foreach (char c in typedLine)
                if (c == '\b') { if (buffer.Length > 0) buffer = buffer[..^1]; }
                else if (char.IsAsciiDigit(c) || c is '.' or ',' or '-') buffer += c == ',' ? '.' : c;
            bool take = KeyPressed(Keys.Enter) || KeyPressed(Keys.Tab) || Clicked && !over;
            if (take && float.TryParse(buffer, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v))
            {
                v = Math.Clamp(v, min, max);
                changed = v != value; value = v;
            }
            if (take || KeyPressed(Keys.Escape)) { focus = null; mine = false; }
        }
        else if (over && Clicked) { held = id; heldFrom = value; heldX = mouse.X; heldMoved = false; }
        if (held == id)
        {
            heldSeen = true;
            int moved = mouse.X - heldX;
            if (Math.Abs(moved) > 2) heldMoved = true;
            if (mouse.LeftButton != ButtonState.Pressed)
            {
                held = null;
                if (!heldMoved) { focus = id; focusSeen = mine = true; buffer = value.ToString("0.####", CultureInfo.InvariantCulture); }
            }
            else if (heldMoved && moved != 0)
            {
                // (taken from where the number is now, so the pace can change half way)
                float pace = keys.IsKeyDown(Keys.LeftShift) ? .1f : keys.IsKeyDown(Keys.LeftControl) ? 10 : 1;
                float v = Math.Clamp(heldFrom + moved * step * pace, min, max);
                heldFrom = v; heldX = mouse.X;
                changed = v != value; value = v;
            }
        }
        if (Visible(r))
        {
            Fill(r, mine ? Edge : held == id ? On : over ? Over : Well);
            int at = r.X + 4;
            if (label.Length > 0) { Write(label, at, r.Y + 2, ink ?? Dim, r.Width - 6); at += (label.Length + 1) * font.Advance; }
            var shown = mine ? buffer + "_" : value.ToString(format, CultureInfo.InvariantCulture);
            Write(shown, Math.Max(at, r.Right - 4 - shown.Length * font.Advance), r.Y + 2, Ink, r.Right - at);
        }
        return changed;
    }

    /// <summary>A row of colours side by side; returns the share of its width clicked, or -1.</summary>
    public float Strip(ReadOnlySpan<Color> colors, string help = null)
    {
        var r = Next();
        bool over = IsOver(r);
        if (over && help != null) tip = help;
        if (Visible(r))
            for (int i = 0; i < colors.Length; i++)
            {
                int from = r.X + r.Width * i / colors.Length, to = r.X + r.Width * (i + 1) / colors.Length, half = r.Height / 2;
                // (over light and dark, so what is seen through shows)
                Fill(new Rectangle(from, r.Y, to - from, half), new Color(150, 150, 150));
                Fill(new Rectangle(from, r.Y + half, to - from, r.Height - half), Edge);
                Fill(new Rectangle(from, r.Y, to - from, r.Height), colors[i]);
            }
        return over && Clicked ? Math.Clamp((mouse.X - r.X) / (float)r.Width, 0, 1) : -1;
    }

    /// <summary>A graph of bars, the highest filling its <paramref name="rows"/>; returns the share of its width clicked, or -1.</summary>
    public float Graph(ReadOnlySpan<float> values, int rows, Color ink, string help = null)
    {
        var r = new Rectangle(x, y, panel.Width - Pad * 2 - 4, Row * rows - 2);
        rowCells = 0; y += Row * rows;
        bool over = IsOver(r);
        if (over && help != null) tip = help;
        float most = 1e-6f;
        foreach (float v in values) most = Math.Max(most, v);
        if (Visible(r))
        {
            Fill(r, Well);
            for (int i = 0; i < values.Length; i++)
            {
                int from = r.X + r.Width * i / values.Length, to = r.X + r.Width * (i + 1) / values.Length, high = (int)(r.Height * Math.Clamp(values[i] / most, 0, 1));
                Fill(new Rectangle(from, r.Bottom - high, Math.Max(1, to - from - 1), high), ink);
            }
        }
        return over && Clicked ? Math.Clamp((mouse.X - r.X) / (float)r.Width, 0, 1) : -1;
    }

    /// <summary>One of <see cref="Tiles"/>: a picture, or a word in its place, over a name.</summary>
    public readonly record struct Tile(Texture2D Picture, string Word, string Name, bool Selected, Color? Ink = null, string Help = null);

    readonly List<(Texture2D Picture, Rectangle At)> pictures = new();

    /// <summary>A field of pictures as many side by side as fit. Only those in sight are asked for. Returns the one clicked, or -1.</summary>
    public int Tiles(int count, int size, Func<int, Tile> tile)
    {
        rowCells = 0;
        const int gap = 8;
        int across = Math.Max(1, (panel.Width - Pad * 2 - 4) / (size + gap)), high = size + Row + gap, rows = (count + across - 1) / across, clicked = -1;
        int first = Math.Max(0, (panel.Y - y) / high), last = Math.Min(rows, (panel.Bottom - y) / high + 1);
        pictures.Clear();
        for (int i = first * across; i < Math.Min(count, last * across); i++)
        {
            var box = new Rectangle(x + i % across * (size + gap), y + i / across * high, size, size + Row);
            var t = tile(i);
            bool over = IsOver(box);
            if (over && t.Help != null) tip = t.Help;
            if (over && Clicked) clicked = i;
            Fill(new Rectangle(box.X - 2, box.Y - 2, size + 4, size + Row + 4), t.Selected ? On : over ? Over : Bar);
            Fill(new Rectangle(box.X, box.Y, size, size), Well);
            if (t.Picture != null) pictures.Add((t.Picture, Fitted(t.Picture, new Rectangle(box.X, box.Y, size, size))));
            else Write(t.Word, box.X + Math.Max(2, (size - t.Word.Length * font.Advance) / 2), box.Y + (size - font.Height) / 2, Dim, size - 2);
            Write(t.Name, box.X + 2, box.Y + size + 2, t.Ink ?? Ink, size - 2);
        }
        y += rows * high;
        DrawPictures();
        return clicked;
    }

    /// <summary>A picture as wide as the panel, or as high as this if that is less.</summary>
    public void Picture(Texture2D picture, int high)
    {
        rowCells = 0;
        var at = new Rectangle(x, y, panel.Width - Pad * 2 - 4, high);
        y += high + 4;
        if (!Visible(at)) return;
        pictures.Clear();
        pictures.Add((picture, Fitted(picture, at)));
        DrawPictures();
    }

    static Rectangle Fitted(Texture2D picture, Rectangle inside)
    {
        float scale = Math.Min((float)inside.Width / picture.Width, (float)inside.Height / picture.Height);
        int w = Math.Max(1, (int)(picture.Width * scale)), h = Math.Max(1, (int)(picture.Height * scale));
        return new(inside.X + (inside.Width - w) / 2, inside.Y + (inside.Height - h) / 2, w, h);
    }

    // As they are stored, whatever their alpha is for, and smooth: so apart from the letters.
    void DrawPictures()
    {
        if (pictures.Count == 0) return;
        batch.End();
        batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, Clipped);
        foreach (var (picture, at) in pictures) batch.Draw(picture, at, Color.White);
        batch.End();
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.PointClamp, DepthStencilState.None, Clipped);
        pictures.Clear();
    }

    // ---------------------------------------------------------------- a drawing of the caller's own
    /// <summary>What the mouse does to something that is dragged.</summary>
    public enum Grip : byte { None, Pressed, Held, Let }

    /// <summary>The next <paramref name="rows"/> rows, for a drawing of one's own.</summary>
    public Rectangle Space(int rows, bool whole)
    {
        rowCells = 0;
        var r = whole ? new Rectangle(panel.X, y, panel.Width - 4, Row * rows) : new Rectangle(x, y, panel.Width - Pad * 2 - 4, Row * rows - 2);
        y += Row * rows;
        return r;
    }

    public Point Mouse => new(mouse.X, mouse.Y);
    /// <summary>The mouse is on it, and holds nothing.</summary>
    public bool Under(Rectangle r) => IsOver(r);
    public bool Pressed(Rectangle r) => IsOver(r) && Clicked;
    public bool RightPressed(Rectangle r) => IsOver(r) && RightClicked;
    /// <summary>Says what is under the mouse.</summary>
    public void Tell(string what) => tip = what;
    public void Paint(Rectangle r, Color c) { if (Visible(r)) Fill(r, c); }
    public void Put(string text, int x, int y, Color c, int width = int.MaxValue) { if (y + Row > panel.Y && y < panel.Bottom) Write(text, x, y, c, width); }
    public void Outline(Rectangle r, Color c, int thick = 1)
    {
        Fill(new Rectangle(r.X, r.Y, r.Width, thick), c); Fill(new Rectangle(r.X, r.Bottom - thick, r.Width, thick), c);
        Fill(new Rectangle(r.X, r.Y + thick, thick, r.Height - thick * 2), c); Fill(new Rectangle(r.Right - thick, r.Y + thick, thick, r.Height - thick * 2), c);
    }

    /// <summary>
    /// Something that is dragged by the left button: Pressed in the frame it is taken, Held while it is, Let in the frame it is
    /// let go. <paramref name="by"/>: how far the mouse is from where it was taken.
    /// </summary>
    public Grip Grab(string id, Rectangle r, out Point by)
    {
        by = default;
        if (held == id)
        {
            heldSeen = true;
            by = new(mouse.X - heldX, mouse.Y - heldY);
            if (mouse.LeftButton == ButtonState.Pressed) return Grip.Held;
            held = null;
            return Grip.Let;
        }
        if (!IsOver(r) || !Clicked) return Grip.None;
        held = id; heldX = mouse.X; heldY = mouse.Y; heldSeen = true;
        return Grip.Pressed;
    }
    int heldY;

    /// <summary>A picture as it is, what it lets through included (outside a panel).</summary>
    public void Picture(Texture2D picture, Rectangle at)
    {
        gpu.ScissorRectangle = Rectangle.Intersect(at, gpu.Viewport.Bounds);
        batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, Clipped);
        batch.Draw(picture, at, Color.White);
        batch.End();
    }

    /// <summary>A right click on the next <paramref name="rows"/> rows (asked before they are laid out): the shell's "back to fitted".</summary>
    public bool RightClickNext(int rows = 1) => RightClicked && held == null && panel.Contains(mouse.X, mouse.Y)
        && new Rectangle(x, y, panel.Width - Pad * 2, Row * rows).Contains(mouse.X, mouse.Y);

    /// <summary>Words in the 3D view (window pixels; outside a panel).</summary>
    public void Words(IReadOnlyList<(string Text, int X, int Y, Color Color)> words, Rectangle inside)
    {
        gpu.ScissorRectangle = Rectangle.Intersect(inside, gpu.Viewport.Bounds);
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.PointClamp, DepthStencilState.None, Clipped);
        foreach (var (text, wx, wy, color) in words) font.Draw(batch, text, wx, wy, color);
        batch.End();
    }

    public void Dispose()
    {
        TextInputEXT.TextInput -= typing;
        batch.Dispose(); pixel.Dispose(); font.Dispose();
    }
}
