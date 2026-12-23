using CodexEngine.Audio;
using CodexEngine.Devices;
using CodexEngine.InputActions;

namespace PondSample.Client;

/// <summary>
/// The screen where the player changes keys and volumes: a list with one row lit. It has no picture of its own;
/// <see cref="Hud"/> draws <see cref="Rows"/>.
/// </summary>
sealed class KeysMenu
{
    public sealed class Row
    {
        public string Name, Value;
        internal InputAction Action;
        internal InputPart Part;
        internal AudioBus Bus;
    }

    readonly InputActionSet actions;
    readonly AudioMixer mixer;
    readonly string folder;
    readonly int up, down, change, reset, quieter, louder, back;
    readonly List<Row> rows = new();
    InputRebind rebind;
    int named = -1;

    public bool Open { get; private set; }
    public int Chosen { get; private set; }
    public IReadOnlyList<Row> Rows => rows;
    /// <summary>What the screen asks for or says, at its foot.</summary>
    public string Note { get; private set; } = Usual;
    const string Usual = "Enter: another key   Delete: all as they were   Left, Right: volume   Esc: back";

    /// <param name="folder">Where the player's files go.</param>
    public KeysMenu(InputActionSet actions, AudioMixer mixer, string folder)
    {
        this.actions = actions; this.mixer = mixer; this.folder = folder;
        up = actions.Id("Keys/Up"); down = actions.Id("Keys/Down"); change = actions.Id("Keys/Change"); reset = actions.Id("Keys/Reset");
        quieter = actions.Id("Keys/Quieter"); louder = actions.Id("Keys/Louder"); back = actions.Id("Keys/Back");
        foreach (var action in actions.FindMap("Play").Actions)
        {
            // (the way the mouse and the sticks go is not for a key)
            if (action.Name == "Look") continue;
            if (action.Bindings[0].IsParts)
                foreach (var part in new[] { InputPart.Up, InputPart.Down, InputPart.Left, InputPart.Right }) rows.Add(new() { Name = $"{action.Name}: {part.ToString().ToLowerInvariant()}", Action = action, Part = part });
            else rows.Add(new() { Name = action.Name, Action = action });
        }
        foreach (string bus in new[] { "Master", "World", "Effects" }) rows.Add(new() { Name = "Volume: " + bus.ToLowerInvariant(), Bus = mixer.Find(bus) });
    }

    public void Show(InputPlayer input)
    {
        Open = true;
        Note = Usual;
        input.Switch("Keys", true);
        mixer.FadeTo("Menu", .3f);
        Name();
    }

    /// <summary>While it waits for a key, the devices are its own: true then, and the player's input stands still.</summary>
    public bool Takes(InputFrame frame)
    {
        if (rebind == null) return false;
        rebind.Update(frame);
        if (rebind.IsOver)
        {
            if (rebind.State == RebindState.Done) Keep();
            rebind = null;
            Note = Usual;
            Name();
        }
        return true;
    }

    public void Update(InputPlayer input)
    {
        if (rebind != null) return;
        if (input.Pressed(back))
        {
            Open = false;
            input.Switch("Keys", false);
            mixer.FadeTo(null, .3f);
            return;
        }
        if (input.Pressed(up)) Chosen = (Chosen + rows.Count - 1) % rows.Count;
        if (input.Pressed(down)) Chosen = (Chosen + 1) % rows.Count;
        var row = rows[Chosen];
        if (input.Pressed(change) && row.Action != null)
        {
            // What had the key gets this one's in its place, so no action is ever left without.
            rebind = new InputRebind(actions, row.Action, 0, row.Part) { WhenUsed = RebindConflict.Swap };
            Note = $"Press the key for {row.Name}, or Esc";
        }
        if (input.Pressed(reset)) { actions.ResetAll(); Keep(); }
        int turn = (input.Pressed(louder) ? 1 : 0) - (input.Pressed(quieter) ? 1 : 0);
        if (turn != 0 && row.Bus != null)
        {
            row.Bus.UserVolume = Math.Clamp(MathF.Round(row.Bus.UserVolume * 10 + turn) / 10, 0, 1);
            Try(() => PlayerFiles.SaveVolumes(mixer, Path.Combine(folder, "sound.json")));
            named = -1;
        }
        Name();
    }

    void Keep() => Try(() => actions.SaveChanges(Path.Combine(folder, "keys.json")));

    void Try(Action write)
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Note = "Not kept: " + e.Message; }
    }

    /// <summary>The rows' texts, made again only when something in them changed.</summary>
    void Name()
    {
        if (named == actions.Revision) return;
        named = actions.Revision;
        var names = DeviceInput.Names();
        foreach (var row in rows)
            row.Value = row.Bus != null ? $"{row.Bus.UserVolume * 100:0} %"
                : row.Part == InputPart.Control ? names.Of(row.Action.Bindings[0]) : names.Of(row.Action.Bindings[0][row.Part]);
    }
}
