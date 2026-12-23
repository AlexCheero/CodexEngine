using CodexECS;
using CodexEngine.Devices;
using CodexEngine.InputActions;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PondSample.Client;

/// <summary>
/// What is written over the picture, without an interface library: the engine's <see cref="GridFont"/> and a
/// <see cref="SpriteBatch"/>. The texts are made when what they say changes, so a frame allocates nothing.
/// </summary>
sealed class Hud : IDisposable
{
    readonly GraphicsDevice gpu;
    readonly PondSession session;
    readonly InputActionSet actions;
    readonly KeysMenu menu;
    readonly GridFont font;
    readonly SpriteBatch batch;
    readonly Texture2D pixel;
    readonly EcsFilter doors, balls;
    readonly char[] count = new char[16];

    string help = "", open = "", close = "", said;
    float saidFor;
    int named = -1, door;
    InputDevice device;

    public Hud(GraphicsDevice gpu, PondSession session, InputActionSet actions, KeysMenu menu)
    {
        this.gpu = gpu; this.session = session; this.actions = actions; this.menu = menu;
        font = new GridFont(gpu);
        batch = new SpriteBatch(gpu);
        pixel = new Texture2D(gpu, 1, 1); pixel.SetData([Color.White]);
        doors = session.World.Filter().With<Door>().With<WorldTransform>().Build(gateSystem: false);
        balls = session.World.Filter().With<Thrown>().Build(gateSystem: false);
    }

    /// <summary>A line in the middle for a few seconds.</summary>
    public void Say(string line) { said = line; saidFor = 3; }

    public void Update(float seconds, InputDevice used)
    {
        saidFor -= seconds;
        door = session.Walker is not 0 and var walker ? UseSystem.InReach(session.World, doors, walker) : 0;
        if (named == actions.Revision && device == used) return;
        named = actions.Revision; device = used;
        var names = DeviceInput.Names();
        string Key(string action)
        {
            foreach (ref readonly var b in actions.Find("Play/" + action).Bindings) if (b.Device == InputDevice.Gamepad == (used == InputDevice.Gamepad)) return names.Of(in b);
            return "-";
        }
        help = $"{Key("Move")}: walk   {Key("Jump")}: jump   {Key("Throw")}: throw   {Key("Save")}: save   {Key("Load")}: load   {Key("Keys")}: keys   F10: console";
        open = $"{Key("Use")}: open"; close = $"{Key("Use")}: close";
    }

    public void Draw()
    {
        float width = gpu.Viewport.Width, height = gpu.Viewport.Height, ui = Math.Clamp(height / 720, .75f, 3), line = 16 * ui, edge = 14 * ui;
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
        if (menu.Open) Keys(width, height, ui);
        else
        {
            Box(width / 2 - ui, height / 2 - ui, 2 * ui, 2 * ui, new Color(255, 255, 255, 170));
            font.Draw(batch, help, edge, height - edge - line, line, new Color(235, 235, 225, 190));
            if (door != 0) Middle(session.World.Get<Door>(door).Open ? close : open, width, height * .56f, line * 1.2f, Color.White);
            int thrown = 0;
            foreach (int _ in balls) thrown++;
            thrown.TryFormat(count, out int digits);
            font.Draw(batch, "balls ", edge, edge, line, new Color(235, 235, 225, 190));
            font.Draw(batch, count.AsSpan(0, digits), edge + font.Width(6, line), edge, line, Color.White);
        }
        if (saidFor > 0 && said != null) Middle(said, width, height * .3f, line * 1.4f, new Color(255, 240, 200) * Math.Min(1, saidFor));
        batch.End();
    }

    void Keys(float width, float height, float ui)
    {
        float line = 18 * ui, step = 26 * ui, wide = 560 * ui, left = (width - wide) / 2, top = (height - step * (menu.Rows.Count + 3)) / 2;
        Box(0, 0, width, height, new Color(6, 10, 14, 170));
        for (int i = 0; i < menu.Rows.Count; i++)
        {
            var row = menu.Rows[i];
            float y = top + step * i;
            if (i == menu.Chosen) Box(left - 10 * ui, y - 4 * ui, wide + 20 * ui, step, new Color(248, 180, 87, 70));
            font.Draw(batch, row.Name, left, y, line, Color.White);
            font.Draw(batch, row.Value, left + wide - font.Width(row.Value, line), y, line, new Color(248, 200, 130));
        }
        Middle(menu.Note, width, top + step * (menu.Rows.Count + 1), line * .85f, new Color(220, 220, 215));
    }

    void Middle(string text, float width, float y, float height, Color color) => font.Draw(batch, text, (width - font.Width(text, height)) / 2, y, height, color);
    void Box(float x, float y, float w, float h, Color color) => batch.Draw(pixel, new Rectangle((int)x, (int)y, (int)MathF.Ceiling(w), (int)MathF.Ceiling(h)), color);

    public void Dispose() { font.Dispose(); batch.Dispose(); pixel.Dispose(); }
}
