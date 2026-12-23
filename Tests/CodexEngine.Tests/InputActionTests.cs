using System.Numerics;
using System.Text.Json.Nodes;
using CodexEngine.InputActions;

namespace CodexEngine.Tests;

/// <summary>Input actions without a device: frames are filled by hand or by a script.</summary>
static class InputActionTests
{
    const string Json = """
        {
          "maps": {
            "Play": {
              "actions": {
                "Jump": ["Space", "PadA"],
                "Save": ["LeftControl+S"],
                "Crouch": { "steady": true, "bindings": ["C"] },
                "Weapon": ["MouseWheelUp"],
                "Charge": [{ "control": "F", "gesture": "Hold", "time": 0.5 }],
                "Dodge": [{ "control": "Q", "gesture": "DoubleTap" }],
                "Wave": [{ "control": "G", "gesture": "Tap" }],
                "Move": { "kind": "Stick", "bindings": [
                  { "up": "W", "down": "S", "left": "A", "right": "D" },
                  { "control": "PadLeftStick", "deadZone": 0.2, "maxZone": 0.9 } ] },
                "Look": { "kind": "Stick", "bindings": [
                  { "control": "MouseMove", "scale": 0.1 },
                  { "control": "PadRightStick", "scale": 180, "invertY": true, "rate": true } ] },
                "Throttle": { "kind": "Axis", "bindings": [{ "plus": "W", "minus": "S" }] }
              }
            },
            // (over the game)
            "Menu": { "on": false, "covers": true, "order": 10, "actions": { "Accept": ["Enter", "Space"], "Back": ["Escape"] } }
          }
        }
        """;

    sealed class Desk
    {
        public readonly InputActionSet Set = InputActionSet.Parse(Json);
        public readonly InputFrame Frame = new();
        public readonly InputPlayer Player;
        public Desk() => Player = new(Set);
        public int this[string action] => Set.Id(action);
        public void Next(params (InputControl Control, float Value)[] held)
        {
            Frame.Begin();
            foreach (var (c, v) in held) Frame.Set(c, v);
            Player.Update(Frame, .1f);
        }
        public void Next(params InputControl[] held) => Next(Array.ConvertAll(held, c => (c, 1f)));
        public void Idle() => Next(Array.Empty<InputControl>());
    }

    [Test]
    public static void ButtonsGoDownAndUp()
    {
        var d = new Desk();
        int jump = d["Play/Jump"];
        d.Next(InputControl.Space);
        Check.That(d.Player.Pressed(jump) && d.Player.Held(jump), "pressed");
        d.Next(InputControl.Space);
        Check.That(!d.Player.Pressed(jump) && d.Player.Held(jump), "held");
        Check.Near(d.Player.HeldFor(jump), .1f, 1e-5f, "for a tenth of a second");
        d.Idle();
        Check.That(d.Player.Released(jump) && !d.Player.Held(jump), "released");
        Check.That(d.Player.Take(jump) && !d.Player.Take(jump), "a press is taken once, though it is over");
    }

    [Test]
    public static void GesturesAreTold()
    {
        var d = new Desk();
        int charge = d["Play/Charge"], dodge = d["Play/Dodge"], wave = d["Play/Wave"];
        for (int i = 0; i < 4; i++) { d.Next(InputControl.F); Check.That(!d.Player.Held(charge), "not yet"); }
        for (int i = 0; i < 3; i++) d.Next(InputControl.F);
        Check.That(d.Player.Held(charge), "held long enough");
        d.Next(InputControl.Q); Check.That(!d.Player.Pressed(dodge), "once is nothing");
        d.Idle(); d.Next(InputControl.Q); Check.That(d.Player.Pressed(dodge), "twice is");
        d.Next(InputControl.G); Check.That(!d.Player.Pressed(wave), "a tap is known at its end");
        d.Idle(); Check.That(d.Player.Pressed(wave) && d.Player.Take(wave), "there it is");
        d.Idle(); Check.That(!d.Player.Pressed(wave) && !d.Player.Held(wave), "for one frame");
        for (int i = 0; i < 5; i++) d.Next(InputControl.G);
        d.Idle(); Check.That(!d.Player.Pressed(wave), "a long one is no tap");
    }

    [Test]
    public static void SticksComeFromKeysAndPads()
    {
        var d = new Desk();
        int move = d["Play/Move"], look = d["Play/Look"], throttle = d["Play/Throttle"];
        d.Next(InputControl.W, InputControl.D);
        Check.Near(d.Player.Stick(move).Length(), 1, 1e-5f, "a corner is no faster");
        Check.Near(d.Player.Axis(throttle), 1, 1e-5f, "forward");
        d.Next((InputControl.PadLeftStickX, .15f));
        Check.That(d.Player.Stick(move) == Vector2.Zero, "within the dead zone");
        d.Next((InputControl.PadLeftStickX, .55f));
        Check.Near(d.Player.Stick(move).X, .5f, 1e-4f, "half way from it to the edge");
        d.Next((InputControl.MouseX, 20), (InputControl.MouseY, -10));
        Check.Near((d.Player.Stick(look) - new Vector2(2, -1)).Length(), 0, 1e-5f, "the mouse by its pixels");
        d.Next((InputControl.PadRightStickX, 1), (InputControl.PadRightStickY, 1));
        Check.Near((d.Player.Stick(look) - new Vector2(18, -18)).Length(), 0, 1e-3f, "the stick by the time");
        Check.That(d.Player.Device == InputDevice.Gamepad, "the gamepad was used last");
    }

    /// <summary>Ctrl+S saves and does not walk back.</summary>
    [Test]
    public static void CombinationsTakeTheirKey()
    {
        var d = new Desk();
        d.Next(InputControl.LeftControl, InputControl.S);
        Check.That(d.Player.Held(d["Play/Save"]) && d.Player.Stick(d["Play/Move"]) == Vector2.Zero, "with Ctrl");
        d.Idle(); d.Next(InputControl.S);
        Check.That(!d.Player.Held(d["Play/Save"]) && d.Player.Stick(d["Play/Move"]).Y < 0, "without");
    }

    [Test]
    public static void MapsCoverOthers()
    {
        var d = new Desk();
        d.Player.Switch("Menu", true);
        d.Next(InputControl.Space);
        Check.That(!d.Player.Held(d["Play/Jump"]) && !d.Player.Held(d["Menu/Accept"]), "a menu that comes up with a key held waits for the next");
        d.Idle(); d.Next(InputControl.Space);
        Check.That(!d.Player.Held(d["Play/Jump"]) && d.Player.Pressed(d["Menu/Accept"]), "then has it");
        d.Player.Switch("Menu", false);
        d.Next(InputControl.Space, InputControl.W);
        Check.That(!d.Player.Held(d["Play/Jump"]), "the press that closed it does not jump");
        Check.That(d.Player.Stick(d["Play/Move"]).Y > 0, "but one walks on");
        d.Idle(); d.Next(InputControl.Space);
        Check.That(d.Player.Pressed(d["Play/Jump"]), "the next does");
    }

    [Test]
    public static void PlayersHaveTheirGamepads()
    {
        var set = InputActionSet.Parse(Json);
        InputPlayer a = new(set) { Pad = 0, KeyboardAndMouse = false }, b = new(set) { Pad = 1 };
        var frame = new InputFrame();
        frame.Begin(); frame.Set(InputControl.PadA, 1, 1); frame.Set(InputControl.Space, 0);
        a.Update(frame, .1f); b.Update(frame, .1f);
        int jump = set.Id("Play/Jump");
        Check.That(!a.Held(jump) && b.Held(jump) && frame.PadThatPressed(InputControl.PadA) == 1, "each their own");
        frame.Begin(); frame.Set(InputControl.Space, 1);
        a.Update(frame, .1f);
        Check.That(!a.Held(jump), "and one the keyboard");
    }

    /// <summary>Only what differs is saved, and it comes back.</summary>
    [Test]
    public static void ChangesAreSavedAlone()
    {
        var set = InputActionSet.Parse(Json);
        Check.That(set.SaveChanges().Count == 0, "nothing at first");
        var jump = set.Find("Play/Jump"); var move = set.Find("Play/Move");
        set.Bind(jump, 0, InputControl.J);
        set.Bind(move, 0, move.Bindings[0].Put(InputPart.Up, InputControl.Up));
        set.Bind(jump, 1, new InputBinding());
        var saved = set.SaveChanges();
        Check.That(saved.Count == 2 && saved["Play/Jump"].AsObject().Count == 2 && saved["Play/Move"].AsObject().Count == 1, saved.ToJsonString());
        var other = InputActionSet.Parse(Json);
        saved["Play/Gone"] = new JsonObject { ["0"] = "K" };
        saved["Play/Crouch"] = new JsonObject { ["0"] = "MouseWheelUp" };
        var left = other.LoadChanges((JsonObject)JsonNode.Parse(saved.ToJsonString()));
        Check.That(left.Count == 2, "what is not there any more, and what does not fit, is named");
        Check.That(other.Find("Play/Jump").Bindings[0].Control == InputControl.J && other.Find("Play/Jump").Bindings[1].IsEmpty && other.Find("Play/Move").Bindings.SequenceEqual(move.Bindings), "the rest is there");
        set.Bind(jump, 0, InputControl.Space); set.Bind(jump, 1, InputControl.PadA); set.Reset(move);
        Check.That(set.SaveChanges().Count == 0, "put back by hand is no change");
    }

    static void Tap(InputRebind rebind, InputFrame frame, params InputControl[] held)
    {
        frame.Begin(); rebind.Update(frame);
        frame.Begin(); foreach (var c in held) frame.Set(c, 1);
        rebind.Update(frame);
    }

    [Test]
    public static void RebindingListens()
    {
        var set = InputActionSet.Parse(Json);
        var frame = new InputFrame();
        var jump = set.Find("Play/Jump"); var crouch = set.Find("Play/Crouch");
        var r = new InputRebind(set, jump, 0);
        frame.Begin(); frame.Set(InputControl.Enter, 1); r.Update(frame);
        Check.That(r.State == RebindState.Settling, "the press that asked is not the answer");
        Tap(r, frame, InputControl.Escape);
        Check.That(r.State == RebindState.Cancelled && jump.Bindings[0].Control == InputControl.Space, "Escape gives up");

        r = new InputRebind(set, jump, 0);
        Tap(r, frame, InputControl.C);
        Check.That(r.State == RebindState.Conflict && r.Conflicts.Count == 1 && r.Conflicts[0].Action == crouch, "C is taken");
        r.Resolve(RebindConflict.Swap);
        Check.That(r.State == RebindState.Done && jump.Bindings[0].Control == InputControl.C && crouch.Bindings[0].Control == InputControl.Space, "they change places");

        r = new InputRebind(set, crouch, 0);
        Tap(r, frame, InputControl.MouseWheelDown);
        Check.That(r.State == RebindState.Listening && r.Refused == InputControl.MouseWheelDown, "a wheel cannot be held");
        Tap(r, frame, InputControl.PadB);
        Check.That(r.State == RebindState.Listening, "a gamepad is not listened to for a key");
        Tap(r, frame, InputControl.Space);
        Check.That(r.State == RebindState.Done, "its own control is no conflict; Menu's is, but the menu covers it");

        var save = set.Find("Play/Save");
        r = new InputRebind(set, save, 0) { Combinations = true };
        Tap(r, frame, InputControl.LeftShift);
        frame.Begin(); frame.Set(InputControl.LeftShift, 1); frame.Set(InputControl.K, 1); r.Update(frame);
        Check.That(r.State == RebindState.Done && save.Bindings[0] == new InputBinding { Control = InputControl.K, With = InputControl.LeftShift }, "Shift+K");

        r = new InputRebind(set, set.Find("Play/Move"), 0, InputPart.Up) { WhenUsed = RebindConflict.Share };
        Tap(r, frame, InputControl.Up);
        Check.That(r.State == RebindState.Done && set.Find("Play/Move").Bindings[0].Up == InputControl.Up && set.Find("Play/Move").Bindings[0].Left == InputControl.A, "one part of four");
    }

    [Test]
    public static void TracksPlayAgain()
    {
        var script = new InputTrack().Press(InputControl.Space, 2, 5).Hold(InputControl.PadLeftStickX, .7f, 0, 3, 1);
        InputFrame from = new(), to = new();
        var record = new InputTrack();
        while (!script.Ended) { script.Play(from); record.Record(from); }
        Check.That(record.Length == script.Length, "as long");
        using var file = new MemoryStream();
        record.Save(file); file.Position = 0;
        var again = InputTrack.Load(file);
        script.Rewind();
        while (!script.Ended)
        {
            script.Play(from); again.Play(to);
            Check.That(from.Read(InputControl.Space) == to.Read(InputControl.Space) && from.Read(InputControl.PadLeftStickX, 1) == to.Read(InputControl.PadLeftStickX, 1), "the same");
        }
    }

    [Test]
    public static void NamesAreReadable()
    {
        var names = new InputNames { KeyName = c => c == InputControl.W ? "Z" : "", Signs = PadSigns.PlayStation };
        Check.That(names.Of(InputControl.W) == "Z" && names.Of(InputControl.A) == "A" && names.Of(InputControl.PadA) == "Cross" && names.Of(InputControl.LeftControl) == "Ctrl", "as they are printed");
        var set = InputActionSet.Parse(Json);
        Check.That(names.Of(set.Find("Play/Save"), InputDevice.Keyboard) == "Ctrl + S" && names.Of(set.Find("Play/Move").Bindings[0]) == "Z A S D", names.Of(set.Find("Play/Move").Bindings[0]));
    }

    [Test]
    public static void UpdatesAllocateNothing()
    {
        var d = new Desk();
        void Work()
        {
            for (int i = 0; i < 100; i++)
            {
                d.Frame.Begin();
                d.Frame.Set(InputControl.W, i & 1); d.Frame.Set(InputControl.LeftControl, 1); d.Frame.Set(InputControl.S, 1);
                d.Player.Update(d.Frame, .01f);
            }
        }
        Work();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Work();
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "nothing");
    }

    [Test]
    public static void WrongFilesAreNamed()
    {
        foreach (string bad in new[]
        {
            """{ "maps": { "A": { "actions": { "B": ["Spase"] } } } }""", """{ "maps": { "A": { "actions": { "B": ["PadLeftStick"] } } } }""",
            """{ "maps": { "A": { "actions": { "B": [{ "control": "A", "speed": 1 }] } } } }""", """{ "maps": { "A": { "actions": { "B": { "steady": true, "bindings": ["MouseWheelUp"] } } } } }"""
        })
        {
            string said = null;
            try { InputActionSet.Parse(bad); } catch (FormatException e) { said = e.Message; }
            Check.That(said != null && said.Contains("A/B"), bad);
        }
    }
}
